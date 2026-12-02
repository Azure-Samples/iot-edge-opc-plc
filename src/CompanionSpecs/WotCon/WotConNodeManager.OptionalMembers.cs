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
    private const uint SupportedWoTBindingsTypeVariableId = Opc.Ua.WotCon.Variables.WoTAssetConnectionManagementType_SupportedWoTBindings;
    private const uint DiscoverAssetsTypeMethodId = Opc.Ua.WotCon.Methods.WoTAssetConnectionManagementType_DiscoverAssets;
    private const uint DiscoverAssetsOutputArgumentsId = Opc.Ua.WotCon.Variables.WoTAssetConnectionManagementType_DiscoverAssets_OutputArguments;
    private const uint CreateAssetForEndpointTypeMethodId = Opc.Ua.WotCon.Methods.WoTAssetConnectionManagementType_CreateAssetForEndpoint;
    private const uint CreateAssetForEndpointInputArgumentsId = Opc.Ua.WotCon.Variables.WoTAssetConnectionManagementType_CreateAssetForEndpoint_InputArguments;
    private const uint CreateAssetForEndpointOutputArgumentsId = Opc.Ua.WotCon.Variables.WoTAssetConnectionManagementType_CreateAssetForEndpoint_OutputArguments;
    private const uint ConnectionTestTypeMethodId = Opc.Ua.WotCon.Methods.WoTAssetConnectionManagementType_ConnectionTest;
    private const uint ConnectionTestInputArgumentsId = Opc.Ua.WotCon.Variables.WoTAssetConnectionManagementType_ConnectionTest_InputArguments;
    private const uint ConnectionTestOutputArgumentsId = Opc.Ua.WotCon.Variables.WoTAssetConnectionManagementType_ConnectionTest_OutputArguments;
    private const uint ConfigurationTypeObjectId = Opc.Ua.WotCon.Objects.WoTAssetConnectionManagementType_Configuration;
    private const uint WoTAssetConfigurationTypeId = Opc.Ua.WotCon.ObjectTypes.WoTAssetConfigurationType;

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
    /// <see cref="Call"/> override consults this dict to remap incoming type-method calls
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
                browseName: Opc.Ua.WotCon.BrowseNames.DiscoverAssets,
                inputArgs: null,
                outputArgs: new[] { MakeArgArray("AssetEndpoints", DataTypes.String) },
                handler: OnDiscoverAssets);

            MaterializeOptionalMethod(
                context,
                nsIdx,
                managementObject,
                typeMethodId: CreateAssetForEndpointTypeMethodId,
                browseName: Opc.Ua.WotCon.BrowseNames.CreateAssetForEndpoint,
                inputArgs: new[]
                {
                    MakeArg("AssetName", DataTypes.String),
                    MakeArg("AssetEndpoint", DataTypes.String),
                },
                outputArgs: new[] { MakeArg("AssetId", DataTypes.NodeId) },
                handler: OnCreateAssetForEndpoint);

            MaterializeOptionalMethod(
                context,
                nsIdx,
                managementObject,
                typeMethodId: ConnectionTestTypeMethodId,
                browseName: Opc.Ua.WotCon.BrowseNames.ConnectionTest,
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
        var prop = new PropertyState<string[]>(managementObject)
        {
            NodeId = new NodeId(Guid.NewGuid(), NamespaceIndex),
            BrowseName = new QualifiedName(Opc.Ua.WotCon.BrowseNames.SupportedWoTBindings, NamespaceIndex),
            DisplayName = Opc.Ua.WotCon.BrowseNames.SupportedWoTBindings,
            ReferenceTypeId = ReferenceTypeIds.HasProperty,
            TypeDefinitionId = VariableTypeIds.PropertyType,
            DataType = new NodeId(UriStringDataTypeId, 0),
            ValueRank = ValueRanks.OneDimension,
            ArrayDimensions = new[] { 0u },
            AccessLevel = AccessLevels.CurrentRead,
            UserAccessLevel = AccessLevels.CurrentRead,
            Value = (string[])WotConBindings.SupportedBindings.Clone(),
            StatusCode = StatusCodes.Good,
            Timestamp = DateTime.UtcNow,
        };

        managementObject.AddChild(prop);
        AddPredefinedNode(context, prop);
        _logger?.LogDebug("[WotCon] Materialized SupportedWoTBindings property NodeId={NodeId} (type-side i={TypeId}) with {Count} binding(s)",
            prop.NodeId, SupportedWoTBindingsTypeVariableId, WotConBindings.SupportedBindings.Length);
    }

    private void MaterializeConfigurationObject(ISystemContext context, ushort nsIdx, BaseObjectState managementObject)
    {
        var configObject = new BaseObjectState(managementObject)
        {
            NodeId = new NodeId(Guid.NewGuid(), NamespaceIndex),
            BrowseName = new QualifiedName(Opc.Ua.WotCon.BrowseNames.Configuration, NamespaceIndex),
            DisplayName = Opc.Ua.WotCon.BrowseNames.Configuration,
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
        var license = new PropertyState<string>(configObject)
        {
            NodeId = new NodeId(Guid.NewGuid(), NamespaceIndex),
            BrowseName = new QualifiedName(Opc.Ua.WotCon.BrowseNames.License, NamespaceIndex),
            DisplayName = Opc.Ua.WotCon.BrowseNames.License,
            ReferenceTypeId = ReferenceTypeIds.HasProperty,
            TypeDefinitionId = VariableTypeIds.PropertyType,
            DataType = DataTypeIds.String,
            ValueRank = ValueRanks.Scalar,
            AccessLevel = AccessLevels.CurrentRead,
            UserAccessLevel = AccessLevels.CurrentRead,
            Value = ServerLicenseSpdx,
            StatusCode = StatusCodes.Good,
            Timestamp = DateTime.UtcNow,
        };

        configObject.AddChild(license);
        managementObject.AddChild(configObject);
        AddPredefinedNode(context, configObject);
        AddPredefinedNode(context, license);
    }

    /// <summary>
    /// Materializes an optional method on i=31 as a fresh <see cref="MethodState"/> with its
    /// own NodeId and rehydrated <c>InputArguments</c> / <c>OutputArguments</c> properties,
    /// then registers <paramref name="handler"/> on both the new instance and the type-side
    /// method (i=<paramref name="typeMethodId"/>) and records the type-to-instance remap so
    /// the <see cref="Call"/> override can route either invocation form.
    /// </summary>
    private void MaterializeOptionalMethod(
        ISystemContext context,
        ushort nsIdx,
        BaseObjectState managementObject,
        uint typeMethodId,
        string browseName,
        Argument[] inputArgs,
        Argument[] outputArgs,
        GenericMethodCalledEventHandler handler)
    {
        var typeMethodNodeId = new NodeId(typeMethodId, nsIdx);
        var method = new MethodState(managementObject)
        {
            NodeId = new NodeId(Guid.NewGuid(), NamespaceIndex),
            BrowseName = new QualifiedName(browseName, NamespaceIndex),
            DisplayName = browseName,
            SymbolicName = browseName,
            ReferenceTypeId = ReferenceTypeIds.HasComponent,
            MethodDeclarationId = typeMethodNodeId,
            Executable = true,
            UserExecutable = true,
            OnCallMethod = handler,
        };

        if (inputArgs != null)
        {
            method.InputArguments = new PropertyState<Argument[]>(method)
            {
                NodeId = new NodeId(Guid.NewGuid(), NamespaceIndex),
                BrowseName = BrowseNames.InputArguments,
                DisplayName = BrowseNames.InputArguments,
                ReferenceTypeId = ReferenceTypeIds.HasProperty,
                TypeDefinitionId = VariableTypeIds.PropertyType,
                DataType = DataTypeIds.Argument,
                ValueRank = ValueRanks.OneDimension,
                Value = inputArgs,
            };
        }

        if (outputArgs != null)
        {
            method.OutputArguments = new PropertyState<Argument[]>(method)
            {
                NodeId = new NodeId(Guid.NewGuid(), NamespaceIndex),
                BrowseName = BrowseNames.OutputArguments,
                DisplayName = BrowseNames.OutputArguments,
                ReferenceTypeId = ReferenceTypeIds.HasProperty,
                TypeDefinitionId = VariableTypeIds.PropertyType,
                DataType = DataTypeIds.Argument,
                ValueRank = ValueRanks.OneDimension,
                Value = outputArgs,
            };
        }

        managementObject.AddChild(method);
        AddPredefinedNode(context, method);

        // Belt-and-braces: under normal operation the Call override remaps the type-method
        // NodeId to the instance method above before dispatch, so this second wire is
        // redundant. It's kept as a backstop for any path that resolves the type method
        // directly (e.g. a client that bypasses the remap, or a future SDK change in the
        // Call pipeline) so the same handler still fires.
        var typeMethodNode = FindPredefinedNode<MethodState>(typeMethodNodeId);
        if (typeMethodNode != null)
        {
            typeMethodNode.OnCallMethod = handler;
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
        IList<object> inputArguments,
        IList<object> outputArguments)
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
        outputArguments[0] = result;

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
    private ServiceResult OnCreateAssetForEndpoint(
        ISystemContext context,
        MethodState method,
        IList<object> inputArguments,
        IList<object> outputArguments)
    {
        if (inputArguments.Count < 2)
        {
            _logger?.LogWarning("[WotCon] CreateAssetForEndpoint called with insufficient arguments");
            return new ServiceResult(StatusCodes.BadArgumentsMissing);
        }

        var assetName = inputArguments[0] as string;
        var endpoint = inputArguments[1] as string;
        if (string.IsNullOrWhiteSpace(assetName))
        {
            // Mirrors §6.3.2's Bad_BrowseNameInvalid for an invalid AssetName; the
            // AssetName flows into the asset's BrowseName the same way as in CreateAsset.
            return new ServiceResult(StatusCodes.BadBrowseNameInvalid, "AssetName cannot be empty");
        }

        if (string.IsNullOrWhiteSpace(endpoint) || !WotConBindings.TryGetScheme(endpoint, out var scheme))
        {
            // §6.3.5 doesn't define a status for this. Bad_InvalidArgument is the closest
            // match — the method's whole point is the endpoint, so an empty or scheme-less
            // one is a malformed request, not a missing optional argument.
            return new ServiceResult(StatusCodes.BadInvalidArgument,
                $"AssetEndpoint '{endpoint}' must be an absolute URI.");
        }

        var binding = WotConBindings.FindByScheme(scheme);
        if (binding == null)
        {
            return new ServiceResult(StatusCodes.BadNotSupported,
                $"URI scheme '{scheme}' of '{endpoint}' is not served by any supported WoT binding. " +
                $"Supported schemes: {WotConBindings.SupportedSchemesDisplay}.");
        }

        if (!binding.Reachable)
        {
            return new ServiceResult(StatusCodes.BadNotFound, $"The asset at '{endpoint}' was not found on the network.");
        }

        string json = binding.RenderSampleThingDescription(assetName, endpoint);
        var parsed = ThingDescriptionParser.Parse(json, _logger);
        var validation = ValidateThingDescriptionBindings(parsed);
        if (ServiceResult.IsBad(validation))
        {
            return validation;
        }

        var (result, asset) = CreateAssetInternal(context, assetName);
        if (ServiceResult.IsBad(result))
        {
            return result;
        }

        var fileNode = FindPredefinedNode<FileState>(asset.FileNodeId);
        var (applyResult, _) = fileNode == null
            ? (new ServiceResult(StatusCodes.BadInternalError, "Asset WoTFile node not found."), false)
            : ApplyThingDescription(asset, fileNode, json, parsed, Encoding.UTF8.GetByteCount(json));
        if (ServiceResult.IsBad(applyResult))
        {
            _logger?.LogWarning(
                "[WotCon] CreateAssetForEndpoint '{AssetName}': sample TD for binding '{Binding}' failed ({Status}); rolling back",
                assetName, binding.Name, applyResult.StatusCode);
            DeleteAssetInternal(context, asset.AssetId);
            return applyResult;
        }

        _logger?.LogInformation(
            "[WotCon] CreateAssetForEndpoint '{AssetName}' endpoint={Endpoint}: materialized '{Binding}' sample TD",
            assetName, endpoint, binding.Name);
        outputArguments[0] = asset.AssetId;
        return ServiceResult.Good;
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
        IList<object> inputArguments,
        IList<object> outputArguments)
    {
        if (inputArguments.Count < 1)
        {
            _logger?.LogWarning("[WotCon] ConnectionTest called with insufficient arguments");
            return new ServiceResult(StatusCodes.BadArgumentsMissing);
        }

        var endpoint = inputArguments[0] as string;
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return new ServiceResult(StatusCodes.BadInvalidArgument, "AssetEndpoint cannot be empty");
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

    private ServiceResult RejectThingDescription(uint statusCode, string message)
    {
        _logger?.LogWarning("[WotCon] Thing Description rejected ({StatusCode}): {Message}",
            new StatusCode(statusCode).SymbolicId, message);
        return new ServiceResult(statusCode, message);
    }
}
