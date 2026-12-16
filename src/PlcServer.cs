namespace OpcPlc;

using global::AlarmCondition;
using Microsoft.Extensions.Logging;
using Opc.Ua;
using Opc.Ua.Server;
using OpcPlc.Certs;
using OpcPlc.CompanionSpecs.DI;
using OpcPlc.CompanionSpecs.IA;
using OpcPlc.CompanionSpecs.Pumps;
using OpcPlc.Configuration;
using OpcPlc.DeterministicAlarms;
using OpcPlc.PluginNodes.Models;
using OpcPlc.Reference;
using SimpleEvents;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using static Opc.Ua.Server.RequestType;

public partial class PlcServer : ReverseConnectServer
{
    private const uint PlcShutdownWaitSeconds = 10;
    private const int PeriodicLoggingTimerSeconds = 60;

    public PlcNodeManager PlcNodeManager { get; set; }

    public AlarmConditionServerNodeManager AlarmNodeManager { get; set; }

    public SimpleEventsNodeManager SimpleEventsNodeManager { get; set; }

    public ReferenceNodeManager SimulationNodeManager { get; set; }

    public DeterministicAlarmsNodeManager DeterministicAlarmsNodeManager { get; set; }

    public readonly OpcPlcConfiguration Config;
    public readonly PlcSimulation PlcSimulation;
    public readonly TimeService TimeService;
    private readonly ITelemetryContext _telemetryContext;
    private readonly ImmutableList<IPluginNodes> _pluginNodes;
    private readonly ILogger _logger;
    private readonly Timer _periodicLoggingTimer;
    private CancellationTokenSource _chaosCts;
    private Task _chaosMode;
    private PlcPendingCertificateKeyStore _pendingCertificateKeys;
    private readonly Lock _deferredListenersLock = new();
    private readonly List<DeferredListener> _deferredListeners = [];
    private bool _openListenersImmediately;

    private bool _autoDisablePublishMetrics;
    private uint _countCreateSession;
    private uint _countCreateSubscription;
    private uint _countCreateMonitoredItems;
    private uint _countRead;
    private uint _countWrite;
    private uint _countPublish;

    // Store previous values for LogPeriodicInfo
    private uint _lastLoggedSessions;
    private uint _lastLoggedSubscriptions;
    private int _lastLoggedMonitoredItems;
    private uint _lastLoggedTotalSessions;
    private uint _lastLoggedTotalSubscriptions;
    private long _lastLoggedWorkingSet;
    private int _lastLoggedThreadCount;
    private int _lastLoggedAvailWorkerThreads;
    private uint _lastLoggedCountCreateSession;
    private uint _lastLoggedCountCreateSubscription;
    private uint _lastLoggedCountCreateMonitoredItems;
    private uint _lastLoggedCountRead;
    private uint _lastLoggedCountWrite;
    private uint _lastLoggedCountPublish;
    private bool _lastLoggedPublishMetricsEnabled;

    public PlcServer(OpcPlcConfiguration config, PlcSimulation plcSimulation, TimeService timeService, ImmutableList<IPluginNodes> pluginNodes, ILogger logger, ITelemetryContext telemetryContext)
        : base(telemetryContext)
    {
        Config = config;
        PlcSimulation = plcSimulation;
        TimeService = timeService;
        _telemetryContext = telemetryContext ?? throw new ArgumentNullException(nameof(telemetryContext));
        _pluginNodes = pluginNodes;
        _logger = logger;

        _periodicLoggingTimer = new Timer(
            (state) => {
                try
                {
                    LogPeriodicInfoIfChanged();

                    _countCreateSession = 0;
                    _countCreateSubscription = 0;
                    _countCreateMonitoredItems = 0;
                    _countRead = 0;
                    _countWrite = 0;
                    _countPublish = 0;
                }
                catch
                {
                    // Ignore error during logging.
                }
            },
            state: null, dueTime: TimeSpan.FromSeconds(PeriodicLoggingTimerSeconds), period: TimeSpan.FromSeconds(PeriodicLoggingTimerSeconds));

        MetricsHelper.IsEnabled = Config.OtlpEndpointUri is not null;
    }

    protected override async ValueTask OnNodeManagerStartedAsync(
        IServerInternal server, CancellationToken cancellationToken = default)
    {
        await base.OnNodeManagerStartedAsync(server, cancellationToken).ConfigureAwait(false);
        foreach (var plugin in _pluginNodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            plugin.OnAddressSpaceReady();
        }
    }

    /// <summary>
    /// Queues the OPC UA transport listeners instead of opening them while the server initializes.
    /// The SDK opens listeners before the address space exists, so early clients would otherwise be
    /// rejected with BadServerHalted. The listeners are opened from <see cref="OnServerStartedAsync"/>.
    /// </summary>
    public override ValueTask CreateServiceHostEndpointAsync(
        Uri endpointUri,
        List<EndpointDescription> endpoints,
        EndpointConfiguration endpointConfiguration,
        ITransportListener listener,
        ICertificateValidatorEx certificateValidator,
        CancellationToken ct = default)
    {
        lock (_deferredListenersLock)
        {
            if (!_openListenersImmediately)
            {
                _deferredListeners.Add(new DeferredListener(
                    endpointUri, endpoints, endpointConfiguration, listener, certificateValidator));
                return ValueTask.CompletedTask;
            }
        }

        return base.CreateServiceHostEndpointAsync(
            endpointUri, endpoints, endpointConfiguration, listener, certificateValidator, ct);
    }

    protected override async ValueTask OnServerStartedAsync(CancellationToken cancellationToken = default)
    {
        await base.OnServerStartedAsync(cancellationToken).ConfigureAwait(false);
        await OpenDeferredListenersAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Describes the PLC's own namespaces with the PLC version and commit date. They are built in code or from
    /// NodeSets without metadata, so the SDK otherwise publishes them with an empty version.
    /// </summary>
    protected override async ValueTask PublishNamespaceMetadataAsync(
        IServerInternal server, CancellationToken cancellationToken = default)
    {
        await base.PublishNamespaceMetadataAsync(server, cancellationToken).ConfigureAwait(false);

        IConfigurationNodeManager configuration = server.ConfigurationNodeManager;
        if (configuration is null)
        {
            return;
        }

        string version = ThisAssembly.AssemblyInformationalVersion.Split('+')[0];
        var publicationDate = DateTimeUtc.From(ThisAssembly.GitCommitDate);
        string[] namespaceUris = server.NamespaceUris.ToArray();
        for (int ii = 1; ii < namespaceUris.Length; ii++)
        {
            // ns=1 is the server's application namespace; the others share the PLC namespace root.
            if (ii != 1 && !namespaceUris[ii].StartsWith(Namespaces.OpcPlcApplications, StringComparison.Ordinal))
            {
                continue;
            }

            NamespaceMetadataState metadata = await configuration
                .GetNamespaceMetadataStateAsync(namespaceUris[ii], cancellationToken).ConfigureAwait(false);
            if (metadata?.NamespaceVersion is not null && string.IsNullOrEmpty(metadata.NamespaceVersion.Value))
            {
                metadata.NamespaceVersion.Value = version;
            }

            if (metadata?.NamespacePublicationDate is not null && metadata.NamespacePublicationDate.Value.IsNull)
            {
                metadata.NamespacePublicationDate.Value = publicationDate;
            }
        }
    }

    private async ValueTask OpenDeferredListenersAsync(CancellationToken cancellationToken)
    {
        DeferredListener[] pending;
        lock (_deferredListenersLock)
        {
            pending = [.. _deferredListeners];
            _deferredListeners.Clear();
            _openListenersImmediately = true;
        }

        for (int i = 0; i < pending.Length; i++)
        {
            DeferredListener deferred = pending[i];
            try
            {
                await base.CreateServiceHostEndpointAsync(
                    deferred.EndpointUri,
                    deferred.Endpoints,
                    deferred.EndpointConfiguration,
                    deferred.Listener,
                    deferred.CertificateValidator,
                    cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // The failed listener was not registered with the server, so release it and the rest.
                await DisposeListenersAsync(pending[i..]).ConfigureAwait(false);
                throw;
            }

            LogOpcUaListenerOpened(deferred.EndpointUri);
        }
    }

    private async ValueTask DisposeDeferredListenersAsync()
    {
        DeferredListener[] pending;
        lock (_deferredListenersLock)
        {
            pending = [.. _deferredListeners];
            _deferredListeners.Clear();
            _openListenersImmediately = false;
        }

        await DisposeListenersAsync(pending).ConfigureAwait(false);
    }

    private static async ValueTask DisposeListenersAsync(IEnumerable<DeferredListener> listeners)
    {
        foreach (DeferredListener deferred in listeners)
        {
            try
            {
                await deferred.Listener.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // Ignore errors while releasing listeners that were never opened.
            }
        }
    }

    private sealed record DeferredListener(
        Uri EndpointUri,
        List<EndpointDescription> Endpoints,
        EndpointConfiguration EndpointConfiguration,
        ITransportListener Listener,
        ICertificateValidatorEx CertificateValidator);

    /// <inheritdoc/>
    /// <remarks>
    /// Both the synchronous and asynchronous dispose paths of <see cref="StandardServer"/> run this method;
    /// <c>Dispose(bool)</c> is not called by <c>DisposeAsync</c>.
    /// </remarks>
    protected override async ValueTask DisposeAsyncCore()
    {
        _periodicLoggingTimer.Dispose();
        await DisposeDeferredListenersAsync().ConfigureAwait(false);
        await base.DisposeAsyncCore().ConfigureAwait(false);
        _pendingCertificateKeys?.Dispose();
    }

    /// <summary>
    /// Enable publish requests metrics only if the following apply:
    /// 1) Metrics are enabled by specifying OtlpEndpointUri,
    /// 2) OtlpPublishMetrics is "enable",
    /// 3) OtlpPublishMetrics is not "disable",
    /// 4) When OtlpPublishMetrics is "auto": sessions <= 40 and monitored items <= 500.
    /// </summary>
    private bool PublishMetricsEnabled =>
        MetricsHelper.IsEnabled &&
        (
         (Config.OtlpPublishMetrics == "enable" && Config.OtlpPublishMetrics != "disable") ||
         (Config.OtlpPublishMetrics == "auto" && !_autoDisablePublishMetrics)
        );

    /// <summary>
    /// Logs periodic server information only if any of the monitored values have changed since the last log.
    /// </summary>
    private void LogPeriodicInfoIfChanged()
    {
        var curProc = Process.GetCurrentProcess();

        ThreadPool.GetAvailableThreads(out int availWorkerThreads, out _);

        uint sessionCount = 0;
        uint currentSubscriptionCount = 0;
        uint cumulatedSessionCount = 0;
        uint cumulatedSubscriptionCount = 0;
        ServerInternal.UpdateServerDiagnostics(diagnostics =>
        {
            sessionCount = diagnostics.CurrentSessionCount;
            currentSubscriptionCount = diagnostics.CurrentSubscriptionCount;
            cumulatedSessionCount = diagnostics.CumulatedSessionCount;
            cumulatedSubscriptionCount = diagnostics.CumulatedSubscriptionCount;
        });
        IList<ISubscription> subscriptions = ServerInternal.SubscriptionManager.GetSubscriptions();
        int monitoredItemsCount = subscriptions.Sum(s => s.MonitoredItemCount);

        _autoDisablePublishMetrics = sessionCount > 40 || monitoredItemsCount > 500;

        long workingSet = curProc.WorkingSet64 / 1024 / 1024;
        int threadCount = curProc.Threads.Count;
        bool publishMetricsEnabled = PublishMetricsEnabled;

        // Only log if any value has changed
        if (sessionCount != _lastLoggedSessions ||
            currentSubscriptionCount != _lastLoggedSubscriptions ||
            monitoredItemsCount != _lastLoggedMonitoredItems ||
            cumulatedSessionCount != _lastLoggedTotalSessions ||
            cumulatedSubscriptionCount != _lastLoggedTotalSubscriptions ||
            workingSet != _lastLoggedWorkingSet ||
            threadCount != _lastLoggedThreadCount ||
            availWorkerThreads != _lastLoggedAvailWorkerThreads ||
            _countCreateSession != _lastLoggedCountCreateSession ||
            _countCreateSubscription != _lastLoggedCountCreateSubscription ||
            _countCreateMonitoredItems != _lastLoggedCountCreateMonitoredItems ||
            _countRead != _lastLoggedCountRead ||
            _countWrite != _lastLoggedCountWrite ||
            _countPublish != _lastLoggedCountPublish ||
            publishMetricsEnabled != _lastLoggedPublishMetricsEnabled)
        {
            LogPeriodicInfo(
                sessionCount,
                currentSubscriptionCount,
                monitoredItemsCount,
                cumulatedSessionCount,
                cumulatedSubscriptionCount,
                workingSet,
                threadCount,
                availWorkerThreads,
                PeriodicLoggingTimerSeconds,
                _countCreateSession,
                _countCreateSubscription,
                _countCreateMonitoredItems,
                _countRead,
                _countWrite,
                _countPublish,
                publishMetricsEnabled);

            // Update last logged values
            _lastLoggedSessions = sessionCount;
            _lastLoggedSubscriptions = currentSubscriptionCount;
            _lastLoggedMonitoredItems = monitoredItemsCount;
            _lastLoggedTotalSessions = cumulatedSessionCount;
            _lastLoggedTotalSubscriptions = cumulatedSubscriptionCount;
            _lastLoggedWorkingSet = workingSet;
            _lastLoggedThreadCount = threadCount;
            _lastLoggedAvailWorkerThreads = availWorkerThreads;
            _lastLoggedCountCreateSession = _countCreateSession;
            _lastLoggedCountCreateSubscription = _countCreateSubscription;
            _lastLoggedCountCreateMonitoredItems = _countCreateMonitoredItems;
            _lastLoggedCountRead = _countRead;
            _lastLoggedCountWrite = _countWrite;
            _lastLoggedCountPublish = _countPublish;
            _lastLoggedPublishMetricsEnabled = publishMetricsEnabled;
        }
    }

    public override async ValueTask<CreateSessionResponse> CreateSessionAsync(
        SecureChannelContext secureChannelContext,
        RequestHeader requestHeader,
        ApplicationDescription clientDescription,
        string serverUri,
        string endpointUrl,
        string sessionName,
        ByteString clientNonce,
        ByteString clientCertificate,
        double requestedSessionTimeout,
        uint maxResponseMessageSize,
        RequestLifetime requestLifetime)
    {
        _countCreateSession++;

        try
        {
            var response = await base.CreateSessionAsync(
                secureChannelContext,
                requestHeader,
                clientDescription,
                serverUri,
                endpointUrl,
                sessionName,
                clientNonce,
                clientCertificate,
                requestedSessionTimeout,
                maxResponseMessageSize,
                requestLifetime).ConfigureAwait(false);

            MetricsHelper.AddSessionCount(response.SessionId.ToString());

            LogSuccessWithSessionId(nameof(CreateSession), response.SessionId);

            return response;
        }
        catch (ServiceResultException ex) when (ex.StatusCode == StatusCodes.BadServerHalted)
        {
            // Handle when a client attempts to reconnect while the server is still starting up or halting.
            LogCreateSessionWhileHalted();

            return new CreateSessionResponse
            {
                ResponseHeader = new ResponseHeader { ServiceResult = StatusCodes.BadServerHalted },
                SessionId = NodeId.Null,
                AuthenticationToken = NodeId.Null,
                RevisedSessionTimeout = 0,
                ServerNonce = ByteString.Empty,
                ServerCertificate = ByteString.Empty,
                ServerEndpoints = [],
                ServerSignature = new SignatureData(),
                MaxRequestMessageSize = 0
            };
        }
        catch (Exception ex)
        {
            MetricsHelper.RecordTotalErrors(nameof(CreateSession));

            LogError(nameof(CreateSession), ex);
            throw;
        }
    }

    public override async ValueTask<CreateSubscriptionResponse> CreateSubscriptionAsync(
        SecureChannelContext secureChannelContext,
        RequestHeader requestHeader,
        double requestedPublishingInterval,
        uint requestedLifetimeCount,
        uint requestedMaxKeepAliveCount,
        uint maxNotificationsPerPublish,
        bool publishingEnabled,
        byte priority,
        RequestLifetime requestLifetime)
    {
        _countCreateSubscription++;

        try
        {
            var response = await base.CreateSubscriptionAsync(
                secureChannelContext,
                requestHeader,
                requestedPublishingInterval,
                requestedLifetimeCount,
                requestedMaxKeepAliveCount,
                maxNotificationsPerPublish,
                publishingEnabled,
                priority,
                requestLifetime).ConfigureAwait(false);

            NodeId sessionId = GetSessionId(requestHeader.AuthenticationToken);
            MetricsHelper.AddSubscriptionCount(sessionId.ToString(), response.SubscriptionId.ToString());

            LogSuccessWithSessionIdAndSubscriptionId(
                nameof(CreateSubscription),
                sessionId,
                response.SubscriptionId);

            return response;
        }
        catch (Exception ex)
        {
            MetricsHelper.RecordTotalErrors(nameof(CreateSubscription));

            LogError(nameof(CreateSubscription), ex);
            throw;
        }
    }

    public override async ValueTask<CreateMonitoredItemsResponse> CreateMonitoredItemsAsync(
        SecureChannelContext secureChannelContext,
        RequestHeader requestHeader,
        uint subscriptionId,
        TimestampsToReturn timestampsToReturn,
        ArrayOf<MonitoredItemCreateRequest> itemsToCreate,
        RequestLifetime requestLifetime)
    {
        _countCreateMonitoredItems += (uint)itemsToCreate.Count;

        try
        {
            var response = await base.CreateMonitoredItemsAsync(
                secureChannelContext,
                requestHeader,
                subscriptionId,
                timestampsToReturn,
                itemsToCreate,
                requestLifetime).ConfigureAwait(false);

            MetricsHelper.AddMonitoredItemCount(itemsToCreate.Count);

            // Only log items with good status codes.
            var successfulItems = itemsToCreate.ToArray()
                .Zip(response.Results.ToArray(), (request, result) => new { Request = request, Result = result })
                .Where(item => StatusCode.IsGood(item.Result.StatusCode))
                .Select(item => item.Request.ItemToMonitor.NodeId)
                .ToList();

            if (successfulItems.Any())
            {
                LogCreatedMonitoredItems(
                    GetSessionName(requestHeader.AuthenticationToken),
                    string.Join(", ", successfulItems));
            }

            if (_logger.IsEnabled(LogLevel.Debug))
            {
                LogSuccessWithSessionIdAndSubscriptionIdAndCount(
                    nameof(CreateMonitoredItems),
                    GetSessionId(requestHeader.AuthenticationToken),
                    subscriptionId,
                    itemsToCreate.Count);
            }

            return response;
        }
        catch (Exception ex)
        {
            MetricsHelper.RecordTotalErrors(nameof(CreateMonitoredItems));

            LogError(nameof(CreateSubscription), ex);
            throw;
        }
    }

    public override async ValueTask<PublishResponse> PublishAsync(
        SecureChannelContext secureChannelContext,
        RequestHeader requestHeader,
        ArrayOf<SubscriptionAcknowledgement> subscriptionAcknowledgements,
        RequestLifetime requestLifetime)
    {
        _countPublish++;

        try
        {
            var response = await base.PublishAsync(
                secureChannelContext,
                requestHeader,
                subscriptionAcknowledgements,
                requestLifetime).ConfigureAwait(false);

            if (PublishMetricsEnabled)
            {
                AddPublishMetrics(response.NotificationMessage);
            }

            if (_logger.IsEnabled(LogLevel.Debug))
            {
                LogSuccessWithSessionIdAndSubscriptionId(
                    nameof(Publish),
                    GetSessionId(requestHeader.AuthenticationToken),
                    response.SubscriptionId);
            }

            return response;
        }
        catch (ServiceResultException ex) when (ex.StatusCode == StatusCodes.BadNoSubscription)
        {
            MetricsHelper.RecordTotalErrors(nameof(Publish));

            LogErrorWithStatusCode(
                nameof(Publish),
                nameof(StatusCodes.BadNoSubscription),
                ex);

            return new PublishResponse { ResponseHeader = new ResponseHeader { ServiceResult = StatusCodes.BadNoSubscription } };
        }
        catch (ServiceResultException ex) when (ex.StatusCode == StatusCodes.BadSessionIdInvalid)
        {
            MetricsHelper.RecordTotalErrors(nameof(Publish));

            LogErrorWithStatusCode(
                nameof(Publish),
                nameof(StatusCodes.BadSessionIdInvalid),
                ex);

            return new PublishResponse { ResponseHeader = new ResponseHeader { ServiceResult = StatusCodes.BadSessionIdInvalid } };
        }
        catch (ServiceResultException ex) when (ex.StatusCode == StatusCodes.BadSecureChannelIdInvalid)
        {
            MetricsHelper.RecordTotalErrors(nameof(Publish));

            LogErrorWithStatusCode(
                nameof(Publish),
                nameof(StatusCodes.BadSecureChannelIdInvalid),
                ex);

            return new PublishResponse { ResponseHeader = new ResponseHeader { ServiceResult = StatusCodes.BadSecureChannelIdInvalid } };
        }
        catch (ServiceResultException ex) when (ex.StatusCode == StatusCodes.BadSessionClosed)
        {
            MetricsHelper.RecordTotalErrors(nameof(Publish));

            LogErrorWithStatusCode(
                nameof(Publish),
                nameof(StatusCodes.BadSessionClosed),
                ex);

            return new PublishResponse { ResponseHeader = new ResponseHeader { ServiceResult = StatusCodes.BadSessionClosed } };
        }
        catch (ServiceResultException ex) when (ex.StatusCode == StatusCodes.BadTimeout)
        {
            MetricsHelper.RecordTotalErrors(nameof(Publish));

            LogErrorWithStatusCode(
                nameof(Publish),
                nameof(StatusCodes.BadTimeout),
                ex);

            return new PublishResponse { ResponseHeader = new ResponseHeader { ServiceResult = StatusCodes.BadTimeout } };
        }
        catch (OperationCanceledException)
        {
            // Parked Publish requests are cancelled when the client cancels them or closes its session.
            LogCancelled(nameof(Publish));
            throw;
        }
        catch (Exception ex)
        {
            MetricsHelper.RecordTotalErrors(nameof(Publish));

            LogError(nameof(Publish), ex);
            throw;
        }
    }

    public override async ValueTask<ReadResponse> ReadAsync(
        SecureChannelContext secureChannelContext,
        RequestHeader requestHeader,
        double maxAge,
        TimestampsToReturn timestampsToReturn,
        ArrayOf<ReadValueId> nodesToRead,
        RequestLifetime requestLifetime)
    {
        _countRead++;

        try
        {
            var response = await base.ReadAsync(
                secureChannelContext,
                requestHeader,
                maxAge,
                timestampsToReturn,
                nodesToRead,
                requestLifetime).ConfigureAwait(false);

            LogSuccess(nameof(Read));

            return response;
        }
        catch (Exception ex)
        {
            MetricsHelper.RecordTotalErrors(nameof(Read));

            LogError(nameof(Read), ex);
            throw;
        }
    }

    public override async ValueTask<WriteResponse> WriteAsync(
        SecureChannelContext secureChannelContext,
        RequestHeader requestHeader,
        ArrayOf<WriteValue> nodesToWrite,
        RequestLifetime requestLifetime)
    {
        _countWrite++;

        try
        {
            var response = await base.WriteAsync(
                secureChannelContext,
                requestHeader,
                nodesToWrite,
                requestLifetime).ConfigureAwait(false);

            LogSuccess(nameof(Write));

            return response;
        }
        catch (Exception ex)
        {
            MetricsHelper.RecordTotalErrors(nameof(Write));

            LogError(nameof(Write), ex);
            throw;
        }
    }

    protected override IMainNodeManagerFactory CreateMainNodeManagerFactory(
        IServerInternal server, ApplicationConfiguration configuration)
    {
        string storeType = configuration.SecurityConfiguration.ApplicationCertificates[0].StoreType;
        if (storeType is not (CertificateStoreType.Directory or FlatDirectoryCertificateStore.StoreTypeName or
            KubernetesSecretCertificateStore.StoreTypeName))
        {
            return base.CreateMainNodeManagerFactory(server, configuration);
        }

        _pendingCertificateKeys = new PlcPendingCertificateKeyStore(
            (ICertificateStoreResolver)configuration.CertificateManager);
        return new MainNodeManagerFactory(configuration, server, coordinator: null,
            pendingKeyStore: _pendingCertificateKeys);
    }

    /// <summary>
    /// Creates the node managers for the server.
    /// </summary>
    /// <remarks>
    /// This method allows the sub-class create any additional node managers which it uses. The SDK
    /// always creates a CoreNodesManager which handles the built-in nodes defined by the specification.
    /// Any additional NodeManagers are expected to handle application specific nodes.
    /// </remarks>
    protected override ValueTask<IMasterNodeManager> CreateMasterNodeManagerAsync(
        IServerInternal server, ApplicationConfiguration configuration, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var factories = new List<IAsyncNodeManagerFactory>();

        // IMPORTANT: Namespace indices are assigned in the order node managers are added here.
        // Do NOT reorder these registrations without understanding the impact on the namespace indices.
        // ns=0 / ns=1: Built-in OPC UA + server.

        // ns=2: DI node manager.
        factories.Add(new NodeManagerFactory([Namespaces.DI],
            (s, c) => new DiNodeManager(s, c)));

        // ns=3: OpcPlcApplications namespace owned by PlcNodeManager. PlcNodeManager hosts this
        // namespace and registers the plugin nodes; the plugins (e.g. FastUInt1).
        factories.Add(new NodeManagerFactory(
            [Namespaces.OpcPlcApplications, Namespaces.OpcPlcBoiler, Namespaces.OpcPlcBoilerInstance],
            (s, c) => PlcNodeManager = new PlcNodeManager(
                s, Config, c, TimeService, PlcSimulation, _pluginNodes, _logger)));

        if (PlcSimulation.AddSimpleEventsSimulation)
        {
            factories.Add(new NodeManagerFactory([Namespaces.OpcPlcSimpleEvents],
                (s, c) => SimpleEventsNodeManager = new SimpleEventsNodeManager(s, c, _logger)));
        }

        if (PlcSimulation.AddAlarmSimulation)
        {
            factories.Add(new NodeManagerFactory([Namespaces.OpcPlcAlarmsInstance],
                (s, c) => AlarmNodeManager = new AlarmConditionServerNodeManager(s, c, _logger, s.Telemetry)));
        }

        if (PlcSimulation.AddReferenceTestSimulation)
        {
            factories.Add(new NodeManagerFactory([Namespaces.OpcPlcReferenceTest],
                (s, c) => SimulationNodeManager = new ReferenceNodeManager(s, c, _logger, s.Telemetry)));
        }

        if (PlcSimulation.DeterministicAlarmSimulationFile != null)
        {
            var scriptFileName = PlcSimulation.DeterministicAlarmSimulationFile;
            if (string.IsNullOrWhiteSpace(scriptFileName))
            {
                string errorMessage = "The script file for deterministic testing is not set (deterministicalarms)";
                LogErrorMessage(errorMessage);
                throw new ArgumentNullException(errorMessage);
            }
            if (!File.Exists(scriptFileName))
            {
                string errorMessage = $"The script file ({scriptFileName}) for deterministic testing does not exist";
                LogErrorMessage(errorMessage);
                throw new InvalidOperationException(errorMessage);
            }

            factories.Add(new NodeManagerFactory([Namespaces.OpcPlcDeterministicAlarmsInstance],
                (s, c) => DeterministicAlarmsNodeManager =
                    new DeterministicAlarmsNodeManager(s, c, TimeService, scriptFileName, _logger)));
        }

        // IA node manager, depends on DI and includes Stacklight types.
        var stacklightEnabled = _pluginNodes.OfType<PluginNodes.StacklightPluginNodes>().FirstOrDefault()?.IsEnabled == true;
        if (stacklightEnabled)
        {
            factories.Add(new NodeManagerFactory([Namespaces.IA],
                (s, c) => new IaNodeManager(s, c)));
        }

        // Pumps node manager, depends on DI and Machinery and includes Pump types.
        var pumpsEnabled = _pluginNodes.OfType<PluginNodes.PumpPluginNodes>().FirstOrDefault()?.IsEnabled == true;
        if (pumpsEnabled)
        {
            // Machinery is a required model of the Pumps companion spec, so load it first.
            factories.Add(new NodeManagerFactory([Namespaces.Machinery],
                (s, c) => new CompanionSpecs.Machinery.MachineryNodeManager(s, c)));
            factories.Add(new NodeManagerFactory([Namespaces.Pumps],
                (s, c) => new PumpNodeManager(s, c)));
        }

        // WoT-Con node manager for Web of Things connectivity and asset management.
        if (PlcSimulation.AddWotConSimulation)
        {
            factories.Add(new NodeManagerFactory([Namespaces.WotCon],
                (s, c) => new CompanionSpecs.WotCon.WotConNodeManager(s, c, TimeService, _logger)));
        }

        if (PlcSimulation.AddAggregationSimulation)
        {
            factories.Add(new NodeManagerFactory(Aggregation.AggregationSimulationNodeManager.SimulationNamespaces,
                (s, c) => new Aggregation.AggregationSimulationNodeManager(s, c, TimeService)));
        }

        MasterNodeManager masterNodeManager = PlcSimulation.AddAggregationSimulation
            ? new Aggregation.AggregationMasterNodeManager(server, configuration, factories.ToArrayOf())
            : new MasterNodeManager(server, configuration, dynamicNamespaceUri: null,
                initialFactories: factories.ToArrayOf());
        return ValueTask.FromResult<IMasterNodeManager>(masterNodeManager);
    }

    private sealed class NodeManagerFactory(
        ArrayOf<string> namespaceUris,
        Func<IServerInternal, ApplicationConfiguration, IAsyncNodeManager> create) : IAsyncNodeManagerFactory
    {
        public ArrayOf<string> NamespacesUris { get; } = namespaceUris;

        public ValueTask<IAsyncNodeManager> CreateAsync(
            IServerInternal server, ApplicationConfiguration configuration,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(create(server, configuration));
        }
    }

    /// <summary>
    /// Loads the non-configurable properties for the application.
    /// </summary>
    /// <remarks>
    /// These properties are exposed by the server but cannot be changed by administrators.
    /// </remarks>
    protected override ServerProperties LoadServerProperties()
    {
        var fileVersion = FileVersionInfo.GetVersionInfo(Assembly.GetExecutingAssembly().Location);

        string opcPlcBuildNumber = fileVersion.ProductVersion[(fileVersion.ProductVersion.IndexOf('+') + 1)..];
        string opcUaSdkVersion = Utils.GetAssemblySoftwareVersion();
        string opcUaSdkBuildNumber = opcUaSdkVersion[(opcUaSdkVersion.IndexOf('+') + 1)..];

        var properties = new ServerProperties {
            ManufacturerName = "Microsoft",
            ProductName = "IoT Edge OPC UA PLC",
            ProductUri = "https://github.com/Azure-Samples/iot-edge-opc-plc",
            SoftwareVersion = $"{fileVersion.ProductMajorPart}.{fileVersion.ProductMinorPart}.{fileVersion.ProductBuildPart} (OPC UA SDK {Utils.GetAssemblyBuildNumber()})",
            BuildNumber = $"{opcPlcBuildNumber} (OPC UA SDK {opcUaSdkBuildNumber} from {Utils.GetAssemblyTimestamp():yyyy-MM-ddTHH:mm:ssZ})",
            BuildDate = File.GetLastWriteTimeUtc(Assembly.GetExecutingAssembly().Location),
        };

        return properties;
    }

    /// <summary>
    /// Creates the resource manager for the server.
    /// </summary>
    protected override ResourceManager CreateResourceManager(IServerInternal server, ApplicationConfiguration configuration)
    {
        var resourceManager = new ResourceManager(configuration);

        FieldInfo[] fields = typeof(StatusCodes).GetFields(BindingFlags.Public | BindingFlags.Static);

        foreach (FieldInfo field in fields)
        {
            uint? id = field.GetValue(typeof(StatusCodes)) as uint?;

            if (id != null)
            {
                resourceManager.Add(id.Value, locale: string.Empty, field.Name); // Empty locale name: Invariant.
            }
        }

        return resourceManager;
    }

    protected override void OnServerStarted(IServerInternal server)
    {
        // start the simulation
        base.OnServerStarted(server);

        RegisterUserIdentityValidators(server);

        // The standard OPC UA NodeSet defaults the TrustList file node's Writable / UserWritable
        // properties to false. The SDK's ConfigurationNodeManager does not flip them, so GDS push
        // orchestrators that probe these properties (e.g. the Azure IoT Operations OPC UA broker /
        // connector) refuse to attempt the trust list update with "The server does not grant write
        // access to the TrustList node." Authorization on the actual Open/Write/CloseAndUpdate
        // methods is enforced separately by HasApplicationSecureAdminAccess, so it is safe to
        // advertise the node as writable.
        EnableTrustListWritable(server);

        if (Config.RunInChaosMode)
        {
            LogStartChaos();
            Chaos = true;
        }
    }

    /// <summary>
    /// Marks the TrustList file nodes of all certificate groups (DefaultApplicationGroup,
    /// DefaultHttpsGroup, DefaultUserTokenGroup) as Writable / UserWritable so that GDS push
    /// clients are willing to perform a TrustList update against this server. The trust list
    /// holds both trusted and issuer certificates, so this also enables issuer pushes. The
    /// actual authorization is enforced by the SDK on Open / Write / CloseAndUpdate
    /// (SecurityAdmin role over a SignAndEncrypt channel).
    /// </summary>
    private void EnableTrustListWritable(IServerInternal server)
    {
        var trustListNodeIds = new[]
        {
            Opc.Ua.ObjectIds.ServerConfiguration_CertificateGroups_DefaultApplicationGroup_TrustList,
            Opc.Ua.ObjectIds.ServerConfiguration_CertificateGroups_DefaultHttpsGroup_TrustList,
            Opc.Ua.ObjectIds.ServerConfiguration_CertificateGroups_DefaultUserTokenGroup_TrustList,
        };

        foreach (NodeId trustListNodeId in trustListNodeIds)
        {
            try
            {
                if (TryEnableWritableOnTrustList(server, trustListNodeId))
                {
                    LogTrustListWritableEnabled(trustListNodeId);
                }
                else
                {
                    LogTrustListNodeNotFound(trustListNodeId);
                }
            }
            catch (Exception ex)
            {
                LogTrustListWritableError(trustListNodeId, ex);
            }
        }
    }

    private static bool TryEnableWritableOnTrustList(IServerInternal server, NodeId trustListNodeId)
    {
        foreach (IAsyncNodeManager nodeManager in server.NodeManager.AsyncNodeManagers)
        {
            if (nodeManager is AsyncCustomNodeManager customNodeManager &&
                customNodeManager.FindPredefinedNode<TrustListState>(trustListNodeId) is TrustListState trustList)
            {
                if (trustList.Writable != null)
                {
                    trustList.Writable.Value = true;
                }

                if (trustList.UserWritable != null)
                {
                    trustList.UserWritable.Value = true;
                }

                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Cleans up before the server shuts down.
    /// </summary>
    /// <remarks>
    /// This method is called before any shutdown processing occurs.
    /// </remarks>
    protected override async ValueTask OnServerStoppingAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            // check for connected clients
            IList<ISession> currentSessions = ServerInternal.SessionManager.GetSessions();

            if (currentSessions.Count > 0)
            {
                // Provide some time for the connected clients to detect the shutdown state.
                var shutdownReason = new LocalizedText(string.Empty, "Application closed."); // Invariant.

                for (uint secondsUntilShutdown = PlcShutdownWaitSeconds; secondsUntilShutdown > 0; secondsUntilShutdown--)
                {
                    ServerInternal.UpdateServerStatus(status => {
                        status.Value.State = ServerState.Shutdown;
                        status.Value.ShutdownReason = shutdownReason;
                        status.Value.SecondsTillShutdown = secondsUntilShutdown;
                    });

                    await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // ignore cancellation during shutdown procedure
        }
        catch
        {
            // ignore error during shutdown procedure
        }

        await base.OnServerStoppingAsync(cancellationToken).ConfigureAwait(false);
        await DisposeDeferredListenersAsync().ConfigureAwait(false);

        if (Config.RunInChaosMode)
        {
            await StopChaosAsync().ConfigureAwait(false);
            LogChaosModeStopped();
        }
    }

    /// <summary>
    /// Run in chaos mode and randomly delete sessions, subscriptions
    /// inject errors and so on.
    /// </summary>
    /// <remarks>
    /// Setting <c>false</c> blocks until the chaos loop ends; the server itself stops it asynchronously.
    /// </remarks>
    public bool Chaos
    {
        get
        {
            return _chaosMode != null;
        }
        set
        {
            if (value)
            {
                if (_chaosMode == null)
                {
                    _chaosCts = new CancellationTokenSource();
                    _chaosMode = ChaosAsync(_chaosCts.Token);
                }
            }
            else
            {
                StopChaosAsync().GetAwaiter().GetResult();
            }
        }
    }

    private async Task StopChaosAsync()
    {
        Task chaosMode = _chaosMode;
        if (chaosMode == null)
        {
            return;
        }

        _chaosCts.Cancel();
        await chaosMode.ConfigureAwait(false);
        _chaosCts.Dispose();
        _chaosMode = null;
        _chaosCts = null;
    }

    /// <summary>
    /// Inject errors responding to incoming requests. The error
    /// rate is the probability of injection, e.g. 3 means 1 out
    /// of 3 requests will be injected with a random error.
    /// </summary>
    public int InjectErrorResponseRate { get; set; }

    private NodeId[] Sessions => CurrentInstance.SessionManager
        .GetSessions()
        .Select(s => s.Id)
        .ToArray();

    /// <summary>
    /// Close all sessions
    /// </summary>
    /// <param name="deleteSubscriptions"></param>
    public async Task CloseSessionsAsync(bool deleteSubscriptions, CancellationToken ct)
    {
        if (deleteSubscriptions)
        {
            LogClosingAllSessionsAndSubscriptions();
        }
        else
        {
            LogClosingAllSessions();
        }
        foreach (var session in Sessions)
        {
            await CurrentInstance.CloseSessionAsync(null, session, deleteSubscriptions, ct).ConfigureAwait(false);
        }
    }

    private uint[] Subscriptions => CurrentInstance.SubscriptionManager
        .GetSubscriptions()
        .Select(s => s.Id)
        .ToArray();

    /// <summary>
    /// Close all subscriptions. Notify expiration (timeout) of the
    /// subscription before closing (status message) if notifyExpiration
    /// is set to true.
    /// </summary>
    /// <param name="notifyExpiration"></param>
    public async Task CloseSubscriptionsAsync(bool notifyExpiration, CancellationToken ct)
    {
        if (notifyExpiration)
        {
            LogNotifyingExpirationAndClosingAllSubscriptions();
        }
        else
        {
            LogClosingAllSubscriptions();
        }
        foreach (var subscription in Subscriptions)
        {
            await CloseSubscriptionAsync(subscription, notifyExpiration, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Close subscription. Notify expiration (timeout) of the
    /// subscription before closing (status message) if notifyExpiration
    /// is set to true.
    /// </summary>
    /// <param name="subscriptionId"></param>
    /// <param name="notifyExpiration"></param>
    public async Task CloseSubscriptionAsync(uint subscriptionId, bool notifyExpiration, CancellationToken ct)
    {
        if (notifyExpiration)
        {
            NotifySubscriptionExpiration(subscriptionId);
        }

        await CurrentInstance.DeleteSubscriptionAsync(subscriptionId, ct).ConfigureAwait(false);
    }

    private void NotifySubscriptionExpiration(uint subscriptionId)
    {
        try
        {
            var subscription = CurrentInstance.SubscriptionManager
                .GetSubscriptions()
                .FirstOrDefault(s => s.Id == subscriptionId);
            if (subscription != null)
            {
                var expireMethod = typeof(SubscriptionManager).GetMethod("SubscriptionExpired", BindingFlags.NonPublic | BindingFlags.Instance);
                expireMethod?.Invoke(CurrentInstance.SubscriptionManager, new object[] { subscription });
            }
        }
        catch
        {
            // Nothing to do
        }
    }

    /// <summary>
    /// Chaos monkey mode
    /// </summary>
    /// <param name="ct"></param>
    /// <returns></returns>
#pragma warning disable CA5394 // Do not use insecure randomness
    private async Task ChaosAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(10, 60)), ct).ConfigureAwait(false);
                LogChaosMonkeyTime();
                LogSubscriptionsAndSessions(Subscriptions.Length, Sessions.Length);
                switch (Random.Shared.Next(0, 16))
                {
                    case 0:
                        await CloseSessionsAsync(true, ct).ConfigureAwait(false);
                        break;
                    case 1:
                        await CloseSessionsAsync(false, ct).ConfigureAwait(false);
                        break;
                    case 2:
                        await CloseSubscriptionsAsync(true, ct).ConfigureAwait(false);
                        break;
                    case 3:
                        await CloseSubscriptionsAsync(false, ct).ConfigureAwait(false);
                        break;
                    case > 3 and < 8:
                        var sessions = Sessions;
                        if (sessions.Length == 0)
                        {
                            break;
                        }

                        var session = sessions[Random.Shared.Next(0, sessions.Length)];
                        var delete = Random.Shared.Next() % 2 == 0;
                        LogClosingSession(session, delete);
                        await CurrentInstance.CloseSessionAsync(null, session, delete, ct).ConfigureAwait(false);
                        break;
                    case > 10 and < 13:
                        if (InjectErrorResponseRate != 0)
                        {
                            break;
                        }
                        InjectErrorResponseRate = Random.Shared.Next(1, 20);
                        var duration = TimeSpan.FromSeconds(Random.Shared.Next(10, 150));
                        LogInjectingRandomErrors(InjectErrorResponseRate, duration.TotalMilliseconds);
                        _ = Task.Run(async () => {
                            try
                            {
                                await Task.Delay(duration, ct).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException) { }
                            InjectErrorResponseRate = 0;
                        }, ct);
                        break;
                    default:
                        var subscriptions = Subscriptions;
                        if (subscriptions.Length == 0)
                        {
                            break;
                        }

                        var subscription = subscriptions[Random.Shared.Next(0, subscriptions.Length)];
                        var notify = Random.Shared.Next() % 2 == 0;
                        await CloseSubscriptionAsync(subscription, notify, ct).ConfigureAwait(false);
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Nothing to do
        }
    }

    /// <summary>
    /// Errors to inject, tilt the scale towards the most common errors.
    /// </summary>
    private static readonly StatusCode[] BadStatusCodes =
    {
        StatusCodes.BadCertificateInvalid,
        StatusCodes.BadAlreadyExists,
        StatusCodes.BadNoSubscription,
        StatusCodes.BadSecureChannelClosed,
        StatusCodes.BadSessionClosed,
        StatusCodes.BadSessionIdInvalid,
        StatusCodes.BadSessionIdInvalid,
        StatusCodes.BadSessionIdInvalid,
        StatusCodes.BadSessionIdInvalid,
        StatusCodes.BadSessionIdInvalid,
        StatusCodes.BadSessionIdInvalid,
        StatusCodes.BadSessionIdInvalid,
        StatusCodes.BadSessionIdInvalid,
        StatusCodes.BadConnectionClosed,
        StatusCodes.BadServerHalted,
        StatusCodes.BadNotConnected,
        StatusCodes.BadNoCommunication,
        StatusCodes.BadRequestInterrupted,
        StatusCodes.BadRequestInterrupted,
        StatusCodes.BadRequestInterrupted,
    };

    protected override ValueTask OnRequestValidatedAsync(OperationContext context)
    {
        if (InjectErrorResponseRate != 0)
        {
            var dice = Random.Shared.Next(0, BadStatusCodes.Length * InjectErrorResponseRate);
            if (dice < BadStatusCodes.Length)
            {
                var error = BadStatusCodes[dice];
                LogInjectingError(error);
                throw new ServiceResultException(error);
            }
        }
        return ValueTask.CompletedTask;
    }
#pragma warning restore CA5394 // Do not use insecure randomness

    private void AddPublishMetrics(NotificationMessage notificationMessage)
    {
        int events = 0;
        int dataChanges = 0;
        int diagnostics = 0;

        foreach (var notification in notificationMessage.NotificationData)
        {
            if (notification.TryGetValue(out DataChangeNotification changeNotification))
            {
                dataChanges += changeNotification.MonitoredItems.Count;
                diagnostics += changeNotification.DiagnosticInfos.Count;
            }
            else if (notification.TryGetValue(out EventNotificationList eventNotification))
            {
                events += eventNotification.Events.Count;
            }
            else
            {
                LogUnknownNotification(notification.TypeId.ToString());
            }
        }

        MetricsHelper.AddPublishedCount(dataChanges, events);
    }

    private NodeId GetSessionId(NodeId authenticationToken) => ServerInternal.SessionManager.GetSession(authenticationToken).Id;

    private string GetSessionName(NodeId authenticationToken) => ServerInternal.SessionManager
        .GetSession(authenticationToken).ReadDiagnostics(diagnostics => diagnostics.SessionName);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "\n\t# Open/total sessions: {Sessions} | {TotalSessions}\n" +
                  "\t# Open/total subscriptions: {Subscriptions} | {TotalSubscriptions}\n" +
                  "\t# Monitored items: {MonitoredItems:N0}\n" +
                  "\t# Working set: {WorkingSet:N0} MB\n" +
                  "\t# Used/available worker threads: {ThreadCount:N0} | {AvailWorkerThreads:N0}\n" +
                  "\t# Stats for the last {PeriodicLoggingTimerSeconds} s\n" +
                  "\t# Sessions created: {CountCreateSession}\n" +
                  "\t# Subscriptions created: {CountCreateSubscription}\n" +
                  "\t# Monitored items created: {CountCreateMonitoredItems}\n" +
                  "\t# Read requests: {CountRead}\n" +
                  "\t# Write requests: {CountWrite}\n" +
                  "\t# Publish requests: {CountPublish}\n" +
                  "\t# Publish metrics enabled: {PublishMetricsEnabled:N0}")]
    partial void LogPeriodicInfo(
        uint sessions,
        uint subscriptions,
        int monitoredItems,
        uint totalSessions,
        uint totalSubscriptions,
        long workingSet,
        int threadCount,
        int availWorkerThreads,
        int periodicLoggingTimerSeconds,
        uint countCreateSession,
        uint countCreateSubscription,
        uint countCreateMonitoredItems,
        uint countRead,
        uint countWrite,
        uint countPublish,
        bool publishMetricsEnabled);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Function} completed successfully")]
    partial void LogSuccess(string function);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Function} completed successfully with sessionId: {SessionId}")]
    partial void LogSuccessWithSessionId(string function, NodeId sessionId);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Function} completed successfully with sessionId: {SessionId} and subscriptionId: {SubscriptionId}")]
    partial void LogSuccessWithSessionIdAndSubscriptionId(string function, NodeId sessionId, uint subscriptionId);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Function} completed successfully with sessionId: {SessionId}, subscriptionId: {SubscriptionId} and count: {Count}")]
    partial void LogSuccessWithSessionIdAndSubscriptionIdAndCount(string function, NodeId sessionId, uint subscriptionId, int count);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "{Function} error")]
    partial void LogError(string function, Exception exception);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Function} cancelled")]
    partial void LogCancelled(string function);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Function} error: {StatusCode}")]
    partial void LogErrorWithStatusCode(string function, string statusCode, Exception exception);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "{message}")]
    partial void LogErrorMessage(string message);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Unknown notification type: {NotificationType}")]
    partial void LogUnknownNotification(string notificationType);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "OPC UA listener opened on {EndpointUri} after the server entered the Running state")]
    partial void LogOpcUaListenerOpened(Uri endpointUri);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Starting chaos mode...")]
    partial void LogStartChaos();

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "TrustList node {NodeId} Writable / UserWritable set to true to allow GDS push trust list updates")]
    partial void LogTrustListWritableEnabled(NodeId nodeId);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "TrustList node {NodeId} not found while enabling Writable / UserWritable for GDS push trust list updates")]
    partial void LogTrustListNodeNotFound(NodeId nodeId);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Failed to enable Writable / UserWritable on TrustList node {NodeId} for GDS push trust list updates")]
    partial void LogTrustListWritableError(NodeId nodeId, Exception exception);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "=================== CHAOS MONKEY TIME ===================")]
    partial void LogChaosMonkeyTime();

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "--------> Injecting error: {StatusCode}")]
    partial void LogInjectingError(StatusCode statusCode);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "{Subscriptions} subscriptions in {Sessions} sessions!")]
    partial void LogSubscriptionsAndSessions(int subscriptions, int sessions);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "!!!!! Closing all sessions and associated subscriptions !!!!!!")]
    partial void LogClosingAllSessionsAndSubscriptions();

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "!!!!! Closing all sessions !!!!!")]
    partial void LogClosingAllSessions();

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "!!!!! Notifying expiration and closing all subscriptions !!!!!")]
    partial void LogNotifyingExpirationAndClosingAllSubscriptions();

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "!!!!! Closing all subscriptions !!!!!")]
    partial void LogClosingAllSubscriptions();

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "!!!!! Closing session {Session} (delete subscriptions: {Delete}) !!!!!")]
    partial void LogClosingSession(NodeId session, bool delete);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "!!!!! Injecting random errors every {Rate} responses for {Duration:N0} ms !!!!!")]
    partial void LogInjectingRandomErrors(int rate, double duration);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "!!!!! Closing subscription {Subscription} (notify: {Notify}) !!!!!")]
    partial void LogClosingSubscription(uint subscription, bool notify);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Session {SessionName} subscribed to {NodeIds}")]
    partial void LogCreatedMonitoredItems(string sessionName, string nodeIds);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Chaos mode stopped!")]
    partial void LogChaosModeStopped();

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "CreateSession attempted while server halted (client reconnect during startup/shutdown)")]
    partial void LogCreateSessionWhileHalted();
}
