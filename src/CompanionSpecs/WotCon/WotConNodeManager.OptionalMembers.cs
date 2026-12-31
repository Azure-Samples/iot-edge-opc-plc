// Copyright (c) OPC Foundation and contributors. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace OpcPlc.CompanionSpecs.WotCon;

using Microsoft.Extensions.Logging;
using Opc.Ua;
using Opc.Ua.Server;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Materializes the optional members of <c>WoTAssetConnectionManagementType</c> (i=1) on
/// the standard instance <c>WoTAssetConnectionManagement</c> (i=31) per OPC 10100-1
/// §6.3.1 / §6.3.4 / §6.3.5 / §6.3.6 / §6.3.7. The NodeSet importer drops them because they
/// carry modelling rule <c>Optional</c> (i=80), so clients calling them today hit
/// <c>Bad_NodeIdUnknown</c> instead of a meaningful reply.
/// <para>
/// <c>SupportedWoTBindings</c> advertises the mock bindings registry (see
/// <see cref="WotConBindings"/>) and <see cref="ValidateThingDescriptionBindings"/> is
/// consulted at upload time to reject TDs whose form hrefs use a protocol outside it.
/// <c>DiscoverAssets</c>, <c>CreateAssetForEndpoint</c>, and <c>ConnectionTest</c> are
/// implemented (mock); <c>Configuration/License</c> surfaces the simulator's SPDX
/// identifier.
/// </para>
/// </summary>
public partial class WotConNodeManager
{
    // Type-side NodeIds from the bundled NodeSet (Opc.Ua.WotCon.NodeSet2.xml),
    // bound to the model-compiler-generated constants in Opc.Ua.WotCon.{Methods,Objects,
    // ObjectTypes,Variables} so a future NodeSet regeneration that renames any of these
    // fails the compile rather than mismatching silently at runtime.
    private const uint SupportedWoTBindingsTypeVariableId = RuntimeModelIds.WotCon.Variables.WoTAssetConnectionManagementType_SupportedWoTBindings;
    private const uint DiscoverAssetsTypeMethodId = RuntimeModelIds.WotCon.Methods.WoTAssetConnectionManagementType_DiscoverAssets;
    private const uint DiscoverAssetsOutputArgumentsId = RuntimeModelIds.WotCon.Variables.WoTAssetConnectionManagementType_DiscoverAssets_OutputArguments;
    private const uint CreateAssetForEndpointTypeMethodId = RuntimeModelIds.WotCon.Methods.WoTAssetConnectionManagementType_CreateAssetForEndpoint;
    private const uint CreateAssetForEndpointInputArgumentsId = RuntimeModelIds.WotCon.Variables.WoTAssetConnectionManagementType_CreateAssetForEndpoint_InputArguments;
    private const uint CreateAssetForEndpointOutputArgumentsId = RuntimeModelIds.WotCon.Variables.WoTAssetConnectionManagementType_CreateAssetForEndpoint_OutputArguments;
    private const uint ConnectionTestTypeMethodId = RuntimeModelIds.WotCon.Methods.WoTAssetConnectionManagementType_ConnectionTest;
    private const uint ConnectionTestInputArgumentsId = RuntimeModelIds.WotCon.Variables.WoTAssetConnectionManagementType_ConnectionTest_InputArguments;
    private const uint ConnectionTestOutputArgumentsId = RuntimeModelIds.WotCon.Variables.WoTAssetConnectionManagementType_ConnectionTest_OutputArguments;
    private const uint ConfigurationTypeObjectId = RuntimeModelIds.WotCon.Objects.WoTAssetConnectionManagementType_Configuration;
    private const uint WoTAssetConfigurationTypeId = RuntimeModelIds.WotCon.ObjectTypes.WoTAssetConfigurationType;

    // OPC UA Part 5 §12.20: UriString (subtype of String) — backing DataType for
    // WoTBindingType in the WoT-Con NodeSet (DataType="i=23751" on i=40). Lives in
    // the standard namespace, so use the SDK's own constant.
    private const uint UriStringDataTypeId = Opc.Ua.DataTypes.UriString;

    // SPDX short identifier for the OPC PLC simulator's license (LICENSE in repo root).
    // Surfaced verbatim via Configuration/License per OPC 10100-1 §6.3.7.
    internal const string ServerLicenseSpdx = "MIT";

    // ConnectionTest (§6.3.6) Status output values.
    internal const string ConnectionTestSimulated = "Simulated";
    internal const string ConnectionTestUnreachable = "Unreachable";
    internal const string ConnectionTestUnsupportedProtocol = "UnsupportedProtocol";
    internal const string ConnectionTestInvalidEndpoint = "InvalidEndpoint";

    /// <summary>
    /// Maps the type-side method NodeIds of the optional management members (i=41 / i=49 /
    /// i=75) to the runtime-allocated instance method NodeIds we materialize on i=31. The
    /// <see cref="CallAsync"/> override consults this dict to remap incoming type-method calls
    /// onto the instance method, mirroring the workaround already used for CreateAsset /
    /// DeleteAsset.
    /// </summary>
    private readonly Dictionary<NodeId, NodeId> _optionalMethodRemap = new();

    /// <summary>
    /// Materializes the optional members of <c>WoTAssetConnectionManagementType</c> on the
    /// standard instance <c>WoTAssetConnectionManagement</c> (i=31): one Property
    /// (<c>SupportedWoTBindings</c>), one Object (<c>Configuration</c>), and three Methods
    /// (<c>DiscoverAssets</c>, <c>CreateAssetForEndpoint</c>, <c>ConnectionTest</c>). All
    /// three methods are wired with real handlers; the <c>Configuration</c> object exposes
    /// the simulator's SPDX <c>License</c>.
    /// </summary>
    private void SetupOptionalManagementMembers(ISystemContext context, ushort nsIdx, BaseObjectState managementObject)
    {
        try
        {
            MaterializeSupportedWoTBindings(context, nsIdx, managementObject);
            MaterializeConfigurationObject(context, nsIdx, managementObject);

            MaterializeOptionalMethod(
                context,
                nsIdx,
                managementObject,
                typeMethodId: DiscoverAssetsTypeMethodId,
                browseName: RuntimeModelIds.WotCon.BrowseNames.DiscoverAssets,
                inputArgs: null,
                outputArgs: new[] { MakeArgArray("AssetEndpoints", DataTypes.String) },
                handler: OnDiscoverAssets);

            MaterializeOptionalMethod(
                context,
                nsIdx,
                managementObject,
                typeMethodId: CreateAssetForEndpointTypeMethodId,
                browseName: RuntimeModelIds.WotCon.BrowseNames.CreateAssetForEndpoint,
                inputArgs: new[]
                {
                    MakeArg("AssetName", DataTypes.String),
                    MakeArg("AssetEndpoint", DataTypes.String),
                },
                outputArgs: new[] { MakeArg("AssetId", DataTypes.NodeId) },
                handler: null,
                asyncHandler: OnCreateAssetForEndpointAsync);

            MaterializeOptionalMethod(
                context,
                nsIdx,
                managementObject,
                typeMethodId: ConnectionTestTypeMethodId,
                browseName: RuntimeModelIds.WotCon.BrowseNames.ConnectionTest,
                inputArgs: new[] { MakeArg("AssetEndpoint", DataTypes.String) },
                outputArgs: new[]
                {
                    MakeArg("Success", DataTypes.Boolean),
                    MakeArg("Status", DataTypes.String),
                },
                handler: OnConnectionTest);

            _logger?.LogInformation("[WotCon] Materialized {Count} optional management members on i={Mgmt}",
                2 + _optionalMethodRemap.Count, WotAssetConnectionManagementObjectId);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "[WotCon] Failed to set up optional management members");
        }
    }

    private void MaterializeSupportedWoTBindings(ISystemContext context, ushort nsIdx, BaseObjectState managementObject)
    {
        var prop = PropertyState<ArrayOf<string>>.With<VariantBuilder>(managementObject);
        prop.NodeId = new NodeId(Guid.NewGuid(), NamespaceIndex);
        prop.BrowseName = new QualifiedName(RuntimeModelIds.WotCon.BrowseNames.SupportedWoTBindings, NamespaceIndex);
        prop.DisplayName = new LocalizedText(RuntimeModelIds.WotCon.BrowseNames.SupportedWoTBindings);
        prop.ReferenceTypeId = ReferenceTypeIds.HasProperty;
        prop.TypeDefinitionId = VariableTypeIds.PropertyType;
        prop.DataType = new NodeId(UriStringDataTypeId, 0);
        prop.ValueRank = ValueRanks.OneDimension;
        prop.ArrayDimensions = [0];
        prop.AccessLevel = AccessLevels.CurrentRead;
        prop.UserAccessLevel = AccessLevels.CurrentRead;
        prop.Value = ((string[])WotConBindings.SupportedBindings.Clone()).ToArrayOf();
        prop.StatusCode = StatusCodes.Good;
        prop.Timestamp = _timeService.UtcNow();

        managementObject.AddChild(prop);
        AddPredefinedNodeSynchronously(prop);
        _logger?.LogDebug("[WotCon] Materialized SupportedWoTBindings property NodeId={NodeId} (type-side i={TypeId}) with {Count} binding(s)",
            prop.NodeId, SupportedWoTBindingsTypeVariableId, WotConBindings.SupportedBindings.Length);
    }

    private void MaterializeConfigurationObject(ISystemContext context, ushort nsIdx, BaseObjectState managementObject)
    {
        var configObject = new BaseObjectState(managementObject)
        {
            NodeId = new NodeId(Guid.NewGuid(), NamespaceIndex),
            BrowseName = new QualifiedName(RuntimeModelIds.WotCon.BrowseNames.Configuration, NamespaceIndex),
            DisplayName = new LocalizedText(RuntimeModelIds.WotCon.BrowseNames.Configuration),
            ReferenceTypeId = ReferenceTypeIds.HasComponent,
            TypeDefinitionId = new NodeId(WoTAssetConfigurationTypeId, nsIdx),
        };

        // OPC 10100-1 §6.3.7 Table 16: WoTAssetConfigurationType exposes a License
        // Property (i=109, String, modelling rule Optional). The OPC PLC simulator ships
        // under the MIT license (see LICENSE in the repo root); surface that as an SPDX
        // identifier so clients can interpret it programmatically without parsing prose.
        // The <WoTConfigurationParameterName> placeholder (i=108, modelling rule
        // OptionalPlaceholder) is deliberately omitted — no configuration parameters are
        // defined yet.
        var license = PropertyState<string>.With<VariantBuilder>(configObject);
        license.NodeId = new NodeId(Guid.NewGuid(), NamespaceIndex);
        license.BrowseName = new QualifiedName(RuntimeModelIds.WotCon.BrowseNames.License, NamespaceIndex);
        license.DisplayName = new LocalizedText(RuntimeModelIds.WotCon.BrowseNames.License);
        license.ReferenceTypeId = ReferenceTypeIds.HasProperty;
        license.TypeDefinitionId = VariableTypeIds.PropertyType;
        license.DataType = DataTypeIds.String;
        license.ValueRank = ValueRanks.Scalar;
        license.AccessLevel = AccessLevels.CurrentRead;
        license.UserAccessLevel = AccessLevels.CurrentRead;
        license.Value = ServerLicenseSpdx;
        license.StatusCode = StatusCodes.Good;
        license.Timestamp = _timeService.UtcNow();

        configObject.AddChild(license);
        managementObject.AddChild(configObject);
        AddPredefinedNodeSynchronously(configObject);
    }

    /// <summary>
    /// Materializes an optional method on i=31 as a fresh <see cref="MethodState"/> with its
    /// own NodeId and rehydrated <c>InputArguments</c> / <c>OutputArguments</c> properties,
    /// then registers <paramref name="handler"/> on both the new instance and the type-side
    /// method (i=<paramref name="typeMethodId"/>) and records the type-to-instance remap so
    /// the <see cref="CallAsync"/> override can route either invocation form.
    /// </summary>
    private void MaterializeOptionalMethod(
        ISystemContext context,
        ushort nsIdx,
        BaseObjectState managementObject,
        uint typeMethodId,
        string browseName,
        Argument[] inputArgs,
        Argument[] outputArgs,
        GenericMethodCalledEventHandler handler,
        GenericMethodCalledEventHandler2Async asyncHandler = null)
    {
        var typeMethodNodeId = new NodeId(typeMethodId, nsIdx);
        var method = new MethodState(managementObject)
        {
            NodeId = new NodeId(Guid.NewGuid(), NamespaceIndex),
            BrowseName = new QualifiedName(browseName, NamespaceIndex),
            DisplayName = new LocalizedText(browseName),
            SymbolicName = browseName,
            ReferenceTypeId = ReferenceTypeIds.HasComponent,
            MethodDeclarationId = typeMethodNodeId,
            Executable = true,
            UserExecutable = true,
            OnCallMethod = handler,
            OnCallMethod2Async = asyncHandler,
        };

        if (inputArgs != null)
        {
            method.InputArguments = CreateArgumentProperty(method, BrowseNames.InputArguments, inputArgs);
        }

        if (outputArgs != null)
        {
            method.OutputArguments = CreateArgumentProperty(method, BrowseNames.OutputArguments, outputArgs);
        }

        managementObject.AddChild(method);
        AddPredefinedNodeSynchronously(method);

        // Belt-and-braces: under normal operation the Call override remaps the type-method
        // NodeId to the instance method above before dispatch, so this second wire is
        // redundant. It's kept as a backstop for any path that resolves the type method
        // directly (e.g. a client that bypasses the remap, or a future SDK change in the
        // Call pipeline) so the same handler still fires.
        var typeMethodNode = FindPredefinedNode<MethodState>(typeMethodNodeId);
        if (typeMethodNode != null)
        {
            typeMethodNode.OnCallMethod = handler;
            typeMethodNode.OnCallMethod2Async = asyncHandler;
        }

        _optionalMethodRemap[typeMethodNodeId] = method.NodeId;
    }

    private Argument MakeArgArray(string name, uint dataTypeId) => new()
    {
        Name = name,
        DataType = new NodeId(dataTypeId, 0),
        ValueRank = ValueRanks.OneDimension,
        ArrayDimensions = new[] { 0u },
    };

    private ServiceResult OnDiscoverAssets(
        ISystemContext context,
        MethodState method,
        ArrayOf<Variant> inputArguments,
        List<Variant> outputArguments)
    {
        // OPC 10100-1 §6.3.4: return the list of asset endpoints currently known to the
        // server. We populate that from each managed asset's AssetEndpoint Property
        // (§6.3.8 / IWoTAssetType.AssetEndpoint), which in turn is derived from the TD's
        // top-level `base` URI on upload. Assets whose TD omits `base` simply don't
        // contribute. De-dup is case-sensitive Ordinal — the spec doesn't define
        // endpoint syntax (§6.3.8 calls it "vendor-specific"), and URIs are
        // case-sensitive in their path / query components. Output is sorted so two
        // calls against the same population return identical arrays regardless of
        // dictionary insertion order (ConcurrentDictionary doesn't preserve it).
        var endpoints = new HashSet<string>(StringComparer.Ordinal);
        foreach (var asset in _assets.Values)
        {
            if (!string.IsNullOrEmpty(asset.AssetEndpoint))
            {
                endpoints.Add(asset.AssetEndpoint);
            }
        }

        var result = endpoints.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        outputArguments[0] = Variant.From(result.ToArrayOf());

        _logger?.LogDebug("[WotCon] DiscoverAssets returning {Count} endpoint(s)", result.Length);
        return ServiceResult.Good;
    }

    /// <summary>
    /// OPC 10100-1 §6.3.5: create an asset for an endpoint in a single call. The endpoint's
    /// URI scheme selects the mock binding (see <see cref="WotConBindings"/>), and the
    /// binding's sample Thing Description is materialized with <c>base</c> = endpoint and
    /// <c>title</c> = AssetName. The asset therefore immediately exposes simulated
    /// variables, lists its endpoint via <c>DiscoverAssets</c>, and its TD can be read back
    /// through <c>WoTFile.Open(Read)</c> (§6.3.1.1 onboarding flow). A later TD upload
    /// replaces the sample.
    /// <list type="bullet">
    /// <item><description>Endpoint without a URI scheme: <c>Bad_InvalidArgument</c>.</description></item>
    /// <item><description>Scheme no binding serves: <c>Bad_NotSupported</c>.</description></item>
    /// <item><description>Unreachable binding: <c>Bad_NotFound</c>.</description></item>
    /// <item><description>Duplicate AssetName: <c>Bad_BrowseNameDuplicated</c> (§6.3.2).</description></item>
    /// </list>
    /// </summary>
    private async ValueTask<ServiceResult> OnCreateAssetForEndpointAsync(
        ISystemContext context,
        MethodState method,
        NodeId objectId,
        ArrayOf<Variant> inputArguments,
        List<Variant> outputArguments,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (inputArguments.Count < 2)
        {
            _logger?.LogWarning("[WotCon] CreateAssetForEndpoint called with insufficient arguments");
            return new ServiceResult(StatusCodes.BadArgumentsMissing);
        }

        string assetName = inputArguments[0].GetString();
        string endpoint = inputArguments[1].GetString();
        if (string.IsNullOrWhiteSpace(assetName))
        {
            // Mirrors §6.3.2's Bad_BrowseNameInvalid for an invalid AssetName; the
            // AssetName flows into the asset's BrowseName the same way as in CreateAsset.
            return ServiceResult.Create(StatusCodes.BadBrowseNameInvalid, "{0}", "AssetName cannot be empty");
        }

        if (string.IsNullOrWhiteSpace(endpoint) || !WotConBindings.TryGetScheme(endpoint, out var scheme))
        {
            // §6.3.5 doesn't define a status for this. Bad_InvalidArgument is the closest
            // match — the method's whole point is the endpoint, so an empty or scheme-less
            // one is a malformed request, not a missing optional argument.
            return ServiceResult.Create(StatusCodes.BadInvalidArgument, "{0}",
                $"AssetEndpoint '{endpoint}' must be an absolute URI.");
        }

        var binding = WotConBindings.FindByScheme(scheme);
        if (binding == null)
        {
            return ServiceResult.Create(StatusCodes.BadNotSupported, "{0}",
                $"URI scheme '{scheme}' of '{endpoint}' is not served by any supported WoT binding. " +
                $"Supported schemes: {WotConBindings.SupportedSchemesDisplay}.");
        }

        if (!binding.Reachable)
        {
            return ServiceResult.Create(StatusCodes.BadNotFound, "{0}",
                $"The asset at '{endpoint}' was not found on the network.");
        }

        string json = binding.RenderSampleThingDescription(assetName, endpoint);
        var parsed = ThingDescriptionParser.Parse(json, _logger);
        var validation = ValidateThingDescriptionBindings(parsed);
        if (ServiceResult.IsBad(validation))
        {
            return validation;
        }

        // Create, sample-TD apply and rollback run under one _mutationGate hold so no other
        // mutation can observe the asset before its sample TD is materialized.
        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Volatile.Read(ref _stopping) != 0)
            {
                return StatusCodes.BadServerHalted;
            }
            cancellationToken = CancellationToken.None;

            var (result, asset) = await CreateAssetInternalAsync(context, assetName, cancellationToken)
                .ConfigureAwait(false);
            if (ServiceResult.IsBad(result))
            {
                return result;
            }

            var fileNode = FindPredefinedNode<FileState>(asset.FileNodeId);
            var (applyResult, _) = fileNode == null
                ? (ServiceResult.Create(StatusCodes.BadInternalError, "{0}", "Asset WoTFile node not found."), false)
                : await ApplyThingDescriptionAsync(
                    asset, fileNode, json, parsed, Encoding.UTF8.GetByteCount(json), cancellationToken)
                    .ConfigureAwait(false);
            if (ServiceResult.IsBad(applyResult))
            {
                _logger?.LogWarning(
                    "[WotCon] CreateAssetForEndpoint '{AssetName}': sample TD for binding '{Binding}' failed ({Status}); rolling back",
                    assetName, binding.Name, applyResult.StatusCode);
                await DeleteAssetInternalAsync(asset.AssetId, cancellationToken).ConfigureAwait(false);
                return applyResult;
            }

            _logger?.LogInformation(
                "[WotCon] CreateAssetForEndpoint '{AssetName}' endpoint={Endpoint}: materialized '{Binding}' sample TD",
                assetName, endpoint, binding.Name);
            outputArguments[0] = asset.AssetId;
            return ServiceResult.Good;
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    /// <summary>
    /// OPC 10100-1 §6.3.6: probe whether an <c>AssetEndpoint</c> is reachable. The simulator
    /// never opens a southbound connection, so reachability is decided by the endpoint's URI
    /// scheme alone, consistently with <c>CreateAssetForEndpoint</c>; whether an asset is
    /// registered for the endpoint does not matter. The method itself returns <c>Good</c>
    /// because the outcome travels on the output arguments; the spec defines no failure
    /// StatusCodes for it.
    /// <list type="bullet">
    /// <item><description>Scheme of a reachable mock binding: <c>(true, "Simulated")</c>.</description></item>
    /// <item><description>Scheme of the unreachable simulator binding: <c>(false, "Unreachable")</c>.</description></item>
    /// <item><description>Scheme no binding serves: <c>(false, "UnsupportedProtocol")</c>.</description></item>
    /// <item><description>Endpoint without a URI scheme: <c>(false, "InvalidEndpoint")</c>.</description></item>
    /// </list>
    /// </summary>
    private ServiceResult OnConnectionTest(
        ISystemContext context,
        MethodState method,
        ArrayOf<Variant> inputArguments,
        List<Variant> outputArguments)
    {
        if (inputArguments.Count < 1)
        {
            _logger?.LogWarning("[WotCon] ConnectionTest called with insufficient arguments");
            return new ServiceResult(StatusCodes.BadArgumentsMissing);
        }

        string endpoint = inputArguments[0].GetString();
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return ServiceResult.Create(StatusCodes.BadInvalidArgument, "{0}", "AssetEndpoint cannot be empty");
        }

        var binding = WotConBindings.TryGetScheme(endpoint, out var scheme)
            ? WotConBindings.FindByScheme(scheme)
            : null;
        string status = scheme == null
            ? ConnectionTestInvalidEndpoint
            : binding == null
                ? ConnectionTestUnsupportedProtocol
                : binding.Reachable
                    ? ConnectionTestSimulated
                    : ConnectionTestUnreachable;
        bool success = string.Equals(status, ConnectionTestSimulated, StringComparison.Ordinal);

        outputArguments[0] = success;
        outputArguments[1] = status;
        _logger?.LogDebug("[WotCon] ConnectionTest endpoint='{Endpoint}' success={Success} status={Status}",
            endpoint, success, status);
        return ServiceResult.Good;
    }

    /// <summary>
    /// Validates the protocol bindings a TD uses (OPC 10100-1 §6.3.1 / §6.3.10.2). Per W3C
    /// WoT TD 1.1 every property, action and event carries a non-empty <c>forms</c> array
    /// and every form an <c>href</c>; the protocol is the URI scheme of each href resolved
    /// against the TD <c>base</c>. A relative reference inherits the base scheme
    /// (RFC 3986 §5.2), so resolution reduces to scheme inheritance. The <c>base</c> itself
    /// is the asset endpoint and is checked the same way. <c>@context</c> only adds
    /// vocabulary and is not consulted.
    /// <list type="bullet">
    /// <item><description>Missing or empty <c>forms</c> (also Thing-level <c>forms</c> when
    /// present), a form without <c>href</c>, a relative href without <c>base</c>, or a
    /// <c>base</c> that is not a string holding an absolute URI (including blank strings):
    /// <c>Bad_DecodingError</c>.</description></item>
    /// <item><description>A scheme no mock binding serves: <c>Bad_NotSupported</c>.</description></item>
    /// <item><description>A scheme of an unreachable binding: <c>Bad_NotFound</c> ("asset was
    /// not found on the network").</description></item>
    /// </list>
    /// A TD without properties, actions or events passes as long as its <c>base</c> is valid.
    /// </summary>
    internal ServiceResult ValidateThingDescriptionBindings(ThingDescriptionInfo td)
    {
        if (td.HasInvalidBase)
        {
            return RejectThingDescription(
                StatusCodes.BadDecodingError,
                "Thing Description 'base' must be a string holding an absolute URI.");
        }

        var uris = new List<(string Uri, string Scheme)>();
        string baseScheme = null;
        if (td.Base != null)
        {
            if (!WotConBindings.TryGetScheme(td.Base, out baseScheme))
            {
                return RejectThingDescription(
                    StatusCodes.BadDecodingError,
                    $"Thing Description 'base' '{td.Base}' is not an absolute URI.");
            }

            uris.Add((td.Base, baseScheme));
        }

        foreach (var affordance in td.Forms)
        {
            if (!affordance.HasForms)
            {
                return RejectThingDescription(
                    StatusCodes.BadDecodingError,
                    $"'{affordance.Path}' must declare a non-empty 'forms' array.");
            }

            for (int i = 0; i < affordance.Hrefs.Count; i++)
            {
                var href = affordance.Hrefs[i];
                if (href == null)
                {
                    return RejectThingDescription(
                        StatusCodes.BadDecodingError,
                        $"Form {i} of '{affordance.Path}' is missing a string 'href'.");
                }

                if (WotConBindings.TryGetScheme(href, out var scheme))
                {
                    uris.Add((href, scheme));
                }
                else if (baseScheme == null)
                {
                    return RejectThingDescription(
                        StatusCodes.BadDecodingError,
                        $"Form {i} of '{affordance.Path}' has relative href '{href}' but the Thing Description has no 'base'.");
                }
            }
        }

        foreach (var (uri, scheme) in uris)
        {
            if (WotConBindings.FindByScheme(scheme) == null)
            {
                return RejectThingDescription(
                    StatusCodes.BadNotSupported,
                    $"URI scheme '{scheme}' of '{uri}' is not served by any supported WoT binding. " +
                    $"Supported schemes: {WotConBindings.SupportedSchemesDisplay}.");
            }
        }

        foreach (var (uri, scheme) in uris)
        {
            if (!WotConBindings.FindByScheme(scheme).Reachable)
            {
                return RejectThingDescription(
                    StatusCodes.BadNotFound,
                    $"The asset at '{uri}' was not found on the network.");
            }
        }

        return ServiceResult.Good;
    }

    /// <summary>
    /// Rejects a TD whose <c>uav:BrowseName</c> values give two actions the same Method
    /// BrowseName, because clients could not tell the Methods apart by browse path.
    /// </summary>
    private ServiceResult ValidateActionBrowseNames(ThingDescriptionInfo td)
    {
        var actionsByBrowseName = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var action in td.Actions.Values)
        {
            if (!actionsByBrowseName.TryAdd(action.BrowseName, action.Name))
            {
                return RejectThingDescription(
                    StatusCodes.BadDecodingError,
                    $"Actions '{actionsByBrowseName[action.BrowseName]}' and '{action.Name}' " +
                    $"have the same BrowseName '{action.BrowseName}'.");
            }
        }

        return ServiceResult.Good;
    }

    private ServiceResult RejectThingDescription(StatusCode statusCode, string message)
    {
        _logger?.LogWarning("[WotCon] Thing Description rejected ({StatusCode}): {Message}",
            statusCode, message);
        return ServiceResult.Create(statusCode, "{0}", message);
    }
}
