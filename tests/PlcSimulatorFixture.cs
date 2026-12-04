namespace OpcPlc.Tests;

using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using NUnit.Framework;
using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Configuration;
using OpcPlc;
using OpcPlc.Helpers;
using OpcPlc.Logging;
using OpcPlc.PluginNodes.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Timers;

/// <summary>
/// A test fixture that starts a static singleton instance of the OPC PLC simulator.
/// </summary>
public class PlcSimulatorFixture
{
    /// <summary>
    /// Port on which to run the simulator. Using a non-standard port so that
    /// developers can simultaneously run the simulator process.
    /// </summary>
    private const int Port = 50001;

    private readonly string[] _args;

    private readonly OpcPlcServer _opcPlcServer;

    /// <summary>
    /// The writer in which output is immediately displayed in the NUnit console.
    /// </summary>
    private TextWriter _log;

    /// <summary>
    /// The mocked current time.
    /// </summary>
    private DateTime _now = DateTime.UtcNow;

    /// <summary>
    /// Registry of mocked timers.
    /// </summary>
    private readonly ConcurrentBag<(OpcPlc.ITimer timer, ElapsedEventHandler handler)> _timers
        = new();

    /// <summary>
    /// Registry of mocked fast timers.
    /// </summary>
    private readonly ConcurrentBag<(OpcPlc.ITimer timer, FastTimerElapsedEventHandler handler)> _fastTimers
        = new();

    private Task _serverTask;

    private readonly CancellationTokenSource _serverCancellationTokenSource = new();

    private ApplicationConfiguration _config;

    private ConfiguredEndpoint _serverEndpoint;

    public ApplicationConfiguration ClientConfiguration => _config;

    public string EndpointUrl => _serverEndpoint?.EndpointUrl?.ToString();

    public IReadOnlyCollection<IPluginNodes> PluginNodes => _opcPlcServer.PluginNodes;

    public PlcServer PlcServer => _opcPlcServer.PlcServer;

    /// <summary>
    /// Called before each read of the mocked time.
    /// </summary>
    public Action ClockRead { get; set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="PlcSimulatorFixture"/> class.
    /// </summary>
    /// <param name="args">Command-line arguments to be passed to the simulator.</param>
    public PlcSimulatorFixture(string[] args)
    {
        _args = args ?? Array.Empty<string>();
        _opcPlcServer = new OpcPlcServer();
    }

    /// <summary>
    /// Configure and run the simulator in a background thread, run once for the entire assembly.
    /// The simulator is instrumented with mock time services.
    /// </summary>
    public async Task StartAsync()
    {
        Reset();

        _opcPlcServer.LoggerFactory = LoggingProvider.CreateDefaultLoggerFactory(LogLevel.Information);
        _opcPlcServer.Logger = new TestLogger<PlcSimulatorFixture>(TestContext.Progress, new SyslogFormatter(new SyslogFormatterOptions()));

        _log = TestContext.Progress;

        var mock = new Mock<TimeService>();
        mock.Setup(f => f.NewTimer(It.IsAny<ElapsedEventHandler>(), It.IsAny<uint>()))
            .Returns((ElapsedEventHandler handler, uint intervalInMilliseconds) => {
                var mockTimer = new Mock<OpcPlc.ITimer>();
                mockTimer.SetupAllProperties();
                var timer = mockTimer.Object;
                timer.Interval = intervalInMilliseconds;
                timer.AutoReset = true;
                timer.Enabled = true;
                _timers.Add((timer, handler));
                return timer;
            });

        mock.Setup(f => f.NewFastTimer(It.IsAny<FastTimerElapsedEventHandler>(), It.IsAny<uint>()))
            .Returns((FastTimerElapsedEventHandler handler, uint intervalInMilliseconds) => {
                var mockTimer = new Mock<OpcPlc.ITimer>();
                mockTimer.SetupAllProperties();
                var timer = mockTimer.Object;
                timer.Interval = intervalInMilliseconds;
                timer.AutoReset = true;
                timer.Enabled = true;
                _fastTimers.Add((timer, handler));
                return timer;
            });

        _opcPlcServer.TimeService = mock.Object;

        mock.Setup(f => f.Now())
            .Returns(() => ReadClock());

        mock.Setup(f => f.UtcNow())
            .Returns(() => ReadClock());

        // The simulator program command line.
        // Passed args override the following defaults.
        _serverTask = Task.Run(async () => await _opcPlcServer.StartAsync(
            new[]
            {
                "--autoaccept",
                $"--portnum={Port}",
                "--fn=25",
                "--fr=1",
                "--ft=uint",
            }.Concat(_args).ToArray(),
            _serverCancellationTokenSource.Token)
            .ConfigureAwait(false));

        string endpointUrl = await WaitForServerUpAsync().ConfigureAwait(false);
        await _log.WriteAsync($"Found server at: {endpointUrl}").ConfigureAwait(false);

        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            // On Mac platforms (in particular in Azure DevOps builds),
            // the URL containing the machine hostname is sometimes not accessible.
            // Use the Loopback IP address as a workaround.
            // In contrast, on Windows Azure DevOps builds, this results in issues.
            endpointUrl = $"opc.tcp://{IPAddress.Loopback}:{Port}";
            await _log.WriteAsync($"Connecting to server URL: {endpointUrl}").ConfigureAwait(false);
        }

        _config = await GetConfigurationAsync().ConfigureAwait(false);
        _serverEndpoint = await GetServerEndpointAsync(endpointUrl).ConfigureAwait(false);
    }

    public Task StopAsync()
    {
        // shutdown simulator
        _serverCancellationTokenSource.Cancel();
        return _serverTask;
    }

    /// <summary>
    /// Create a OPC-UA Session.
    /// </summary>
    /// <param name="sessionName">The name to assign to the session.</param>
    /// <returns>The created session.</returns>
    public Task<Session> CreateSessionAsync(string sessionName)
    {
        return CreateSessionAsync(sessionName, new UserIdentity(new AnonymousIdentityToken()), useSecurity: false);
    }

    /// <summary>
    /// Create a OPC-UA Session with the specified user identity.
    /// </summary>
    /// <param name="sessionName">The name to assign to the session.</param>
    /// <param name="userIdentity">The user identity used to activate the session.</param>
    /// <param name="useSecurity">Whether to connect to the most secure endpoint (SignAndEncrypt) instead of the unsecure one.</param>
    /// <returns>The created session.</returns>
    public async Task<Session> CreateSessionAsync(string sessionName, IUserIdentity userIdentity, bool useSecurity)
    {
        await _log.WriteLineAsync("Create a session with OPC UA server ...").ConfigureAwait(false);

        ConfiguredEndpoint endpoint = useSecurity
            ? await GetServerEndpointAsync(EndpointUrl, useSecurity: true).ConfigureAwait(false)
            : _serverEndpoint;

        // When unit test certificate expires,
        // remove the pki folder from \tests\bin\<CONFIG>\<ARCH>
        var sessionFactory = new DefaultSessionFactory(null);
        var session = await sessionFactory.CreateAsync(
            _config,
            reverseConnectManager: null,
            endpoint,
            updateBeforeConnect: false,
            checkDomain: false,
            sessionName,
            sessionTimeout: 60000,
            userIdentity,
            preferredLocales: null,
            CancellationToken.None).ConfigureAwait(false);
        return (Session)session;
    }

    /// <summary>
    /// Calls the GetEndpoints service without a session, like a client discovering the server.
    /// </summary>
    public async Task<EndpointDescriptionCollection> GetEndpointsAsync(CancellationToken cancellationToken)
    {
        using var client = await DiscoveryClient.CreateAsync(
            _config,
            new Uri(EndpointUrl),
            DiagnosticsMasks.None,
            cancellationToken).ConfigureAwait(false);

        return await client.GetEndpointsAsync(profileUris: null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Cause a subset of the mocked timers to fire a number of times,
    /// and the current mocked time to advance accordingly.
    /// </summary>
    /// <param name="periodInMilliseconds">Defines the timers to fire: only timers with this interval are fired.</param>
    /// <param name="numberOfTimes">Number of times the timer should be fired.</param>
    public void FireTimersWithPeriod(uint periodInMilliseconds, int numberOfTimes)
    {
        var matchedHandlers = GetTimerHandlersForPeriod(periodInMilliseconds);
        matchedHandlers.Should().NotBeEmpty("expected Timer(s) to be setup with interval {0} ms", periodInMilliseconds);

        for (var i = 0; i < numberOfTimes; i++)
        {
            _now += TimeSpan.FromMilliseconds(periodInMilliseconds);
            foreach (var handler in matchedHandlers)
            {
                handler();
            }
        }
    }

    /// <summary>
    /// Advance the mocked time by one period and queue the matching timer handlers on the thread pool,
    /// like <see cref="System.Timers.Timer"/> does, so a handler that blocks cannot block the caller.
    /// </summary>
    /// <param name="periodInMilliseconds">Defines the timers to fire: only timers with this interval are fired.</param>
    public void QueueTimersWithPeriod(uint periodInMilliseconds)
    {
        var matchedHandlers = GetTimerHandlersForPeriod(periodInMilliseconds);
        matchedHandlers.Should().NotBeEmpty("expected Timer(s) to be setup with interval {0} ms", periodInMilliseconds);

        _now += TimeSpan.FromMilliseconds(periodInMilliseconds);
        foreach (var handler in matchedHandlers)
        {
            ThreadPool.QueueUserWorkItem(_ => handler());
        }
    }

    public List<Action> GetTimerHandlersForPeriod(uint periodInMilliseconds)
    {
        var matchedTimers = _timers.Where(t
                => t.timer.Enabled && CloseTo(t.timer.Interval, periodInMilliseconds))
            .Select(t => (Action)(() => t.handler(null, null)))
            .ToList();

        var matchedFastTimers = _fastTimers.Where(t
                => t.timer.Enabled && CloseTo(t.timer.Interval, periodInMilliseconds))
            .Select(t => (Action)(() => t.handler(null, null)))
            .ToList();

        var matchedHandlers = matchedTimers.Union(matchedFastTimers).ToList();
        return matchedHandlers;
    }

    private void Reset()
    {
        _opcPlcServer.Ready = false;

        if (_opcPlcServer.PlcSimulationInstance is not null)
        {
            _opcPlcServer.PlcSimulationInstance.AddAlarmSimulation = false;
            _opcPlcServer.PlcSimulationInstance.DeterministicAlarmSimulationFile = null;
        }
    }

    private static bool CloseTo(double a, double b) => Math.Abs(a - b) <= Math.Abs(a * .00001);

    private DateTime ReadClock()
    {
        ClockRead?.Invoke();
        return _now;
    }

    private async Task<ApplicationConfiguration> GetConfigurationAsync()
    {
        await _log.WriteLineAsync("Create Application Configuration").ConfigureAwait(false);

        var loggerFactory = LoggerFactory.Create(_ => { });
        var telemetryContext = new OpcTelemetryContext(loggerFactory, "OpcPlc", OpcTelemetryContext.ResolveOpcPlcVersion());

        var application = new ApplicationInstance(telemetryContext) {
            ApplicationName = nameof(PlcSimulatorFixture),
            ApplicationType = ApplicationType.Client,
            ConfigSectionName = nameof(PlcSimulatorFixture) // Defines name of *.Config.xml file read
        };

        // load the application configuration.
        var config = await application.LoadApplicationConfigurationAsync(silent: false).ConfigureAwait(false);

        // check the application certificate.
        bool haveAppCertificate = await application.CheckApplicationInstanceCertificatesAsync(silent: false).ConfigureAwait(false);
        if (!haveAppCertificate)
        {
            throw new Exception("Application instance certificate invalid!");
        }

        var applicationUris = X509Utils.GetApplicationUrisFromCertificate(config.SecurityConfiguration.ApplicationCertificate.Certificate);
        config.ApplicationUri = applicationUris.Count > 0 ? applicationUris[0] : null;

        // Auto-accept server certificate
        config.CertificateValidator.CertificateValidation += CertificateValidator_AutoAccept;

        return config;
    }

    private static void CertificateValidator_AutoAccept(CertificateValidator validator, CertificateValidationEventArgs e)
    {
        e.Accept = true;
    }

    /// <summary>
    /// Get the configuration information for a given endpoint URL.
    /// In some environments, this can fail for a while when a simulator has been recreated after
    /// a simulator has been shut down, for unclear reasons.
    /// Therefore, the method retries for up to 10 seconds in case of failure.
    /// </summary>
    /// <param name="endpointUrl"></param>
    /// <exception cref="Exception"></exception>
    private async Task<ConfiguredEndpoint> GetServerEndpointAsync(string endpointUrl, bool useSecurity = false)
    {
        var sw = Stopwatch.StartNew();

        while (true)
        {
            try
            {
                var endpoint = await CoreClientUtils.SelectEndpointAsync(
                    _config,
                    endpointUrl,
                    useSecurity,
                    discoverTimeout: 15000,
                    telemetry: null,
                    CancellationToken.None).ConfigureAwait(false);

                var endpointConfiguration = EndpointConfiguration.Create(_config);
                return new ConfiguredEndpoint(collection: null, endpoint, endpointConfiguration);
            }
            catch (ServiceResultException) when (sw.Elapsed < TimeSpan.FromSeconds(10))
            {
                await _log.WriteLineAsync("Retrying to access endpoint...").ConfigureAwait(false);
                await Task.Delay(100).ConfigureAwait(false);
            }
        }
    }

    private async Task<string> WaitForServerUpAsync()
    {
        while (true)
        {
            if (_serverTask.IsFaulted)
            {
                throw _serverTask.Exception!;
            }

            if (_serverTask.IsCompleted)
            {
                throw new Exception("The OPC PLC server failed to start.");
            }

            if (!_opcPlcServer.Ready)
            {
                await _log.WriteLineAsync("Waiting for server to start ...").ConfigureAwait(false);
                await Task.Delay(1000).ConfigureAwait(false);
                continue;
            }

            return _opcPlcServer.PlcServer.GetEndpoints()[0].EndpointUrl;
        }
    }
}
