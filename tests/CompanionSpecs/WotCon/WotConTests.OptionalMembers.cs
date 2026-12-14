namespace OpcPlc.Tests.CompanionSpecs.WotCon;

using FluentAssertions;
using NUnit.Framework;
using Opc.Ua;
using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Tests for the optional members of <c>WoTAssetConnectionManagementType</c> materialized
/// on the standard instance <c>WoTAssetConnectionManagement</c> (i=31):
/// <c>SupportedWoTBindings</c> advertises the mock bindings, <c>CreateAssetForEndpoint</c>
/// materializes the selected binding's sample TD, <c>ConnectionTest</c> reports reachability
/// by URI scheme, and <c>Configuration</c> exposes the server <c>License</c>.
/// See OPC 10100-1 §6.3.1 / §6.3.5 / §6.3.6 / §6.3.7.
/// </summary>
public partial class WotConTests
{
    // Type-side NodeIds of the optional members (declared on i=1, materialized at runtime
    // onto i=31 with runtime-allocated instance NodeIds).
    private const uint SupportedWoTBindingsTypeVariableId = 40;
    private const uint DiscoverAssetsTypeMethodId = 41;
    private const uint CreateAssetForEndpointTypeMethodId = 49;
    private const uint ConnectionTestTypeMethodId = 75;
    private const uint WoTAssetConfigurationTypeId = 105;

    [TestCase("opcplc-sim://endpoint-first-{0}.invalid/")]
    [TestCase("modbus+tcp://endpoint-first-{0}.invalid:502/1")]
    [TestCase("http://endpoint-first-{0}.invalid/things/demo")]
    [TestCase("https://endpoint-first-{0}.invalid/things/demo")]
    [TestCase("opc.tcp://endpoint-first-{0}.invalid:4840")]
    public async Task CreateAssetForEndpoint_MaterializesBindingSampleTd(string endpointFormat)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var assetName = "CreateAFE_" + suffix;
        var endpoint = string.Format(CultureInfo.InvariantCulture, endpointFormat, suffix);

        var (status, outputs) = await CallCreateAssetForEndpointAsync(assetName, endpoint).ConfigureAwait(false);

        StatusCode.IsGood(status).Should().BeTrue(
            "CreateAssetForEndpoint must succeed for fresh inputs (§6.3.5), got {0}", status);
        outputs.Should().ContainSingle("§6.3.5 declares a single AssetId output argument");
        var assetId = outputs[0].GetNodeId();
        assetId.IsNull.Should().BeFalse("AssetId output must be a non-null NodeId");

        // The binding's sample TD is materialized: simulated variables and the action exist
        // without a separate TD upload.
        (await BrowseAssetVariableChildrenAsync(assetId).ConfigureAwait(false))
            .Select(r => r.BrowseName.Name).Should().Contain(["temperature", "counter", "enabled"]);
        (await BrowseAssetMethodChildrenAsync(assetId).ConfigureAwait(false))
            .Should().Contain(r => r.BrowseName.Name == "reset");

        // §6.3.1.1: the materialized TD is readable via WoTFile, with base = endpoint and
        // title = AssetName.
        var fileId = await ResolveWoTFileAsync(assetId).ConfigureAwait(false);
        string storedTd = await ReadStoredTdAsync(fileId).ConfigureAwait(false);
        using (var document = JsonDocument.Parse(storedTd))
        {
            document.RootElement.GetProperty("base").GetString().Should().Be(endpoint);
            document.RootElement.GetProperty("title").GetString().Should().Be(assetName);
        }

        (await ReadFilePropertyAsync<ulong>(fileId, BrowseNames.Size).ConfigureAwait(false))
            .Should().Be((ulong)Encoding.UTF8.GetByteCount(storedTd));

        var endpoints = await CallDiscoverAssetsAsync().ConfigureAwait(false);
        endpoints.Should().Contain(endpoint, "the endpoint must be visible to DiscoverAssets without a TD upload");

        // §6.3.8 AssetEndpoint Property must be materialized under the new asset.
        var endpointPropId = await ResolveChildByBrowseNameAsync(
            parent: assetId,
            childBrowseName: "AssetEndpoint",
            isProperty: true).ConfigureAwait(false);
        var read = await Session.ReadAsync(
            null, 0, TimestampsToReturn.Neither,
            new List<ReadValueId>
            {
                new ReadValueId { NodeId = endpointPropId, AttributeId = Attributes.Value },
            },
            CancellationToken.None).ConfigureAwait(false);
        read.Results[0].WrappedValue.AsBoxedObject(Variant.BoxingBehavior.Legacy).Should().Be(endpoint, "AssetEndpoint Property must carry the supplied URI verbatim");
    }

    [Test]
    public async Task CreateAssetForEndpoint_TdUpload_ReplacesSampleTd()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (status, outputs) = await CallCreateAssetForEndpointAsync(
            "CreateAFEReplace_" + suffix, $"modbus+tcp://replace-{suffix}.invalid:502/1").ConfigureAwait(false);
        StatusCode.IsGood(status).Should().BeTrue("CreateAssetForEndpoint must succeed, got {0}", status);
        var assetId = outputs[0].GetNodeId();
        var fileId = await ResolveWoTFileAsync(assetId).ConfigureAwait(false);

        await UploadAndFinalizeTdAsync(fileId, $$"""
            {
              "title": "Replacement",
              "base": "modbus+tcp://replace-{{suffix}}.invalid:502/1",
              "properties": { "pressure": { "type": "number", "forms": [{ "href": "4?quantity=2" }] } }
            }
            """).ConfigureAwait(false);

        (await BrowseAssetVariableChildrenAsync(assetId).ConfigureAwait(false))
            .Select(r => r.BrowseName.Name).Should().Contain("pressure").And.NotContain("temperature");
    }

    [TestCase("", TestName = "CreateAssetForEndpoint_EmptyEndpoint_ReturnsBadInvalidArgument")]
    [TestCase("plc-1", TestName = "CreateAssetForEndpoint_HostNameEndpoint_ReturnsBadInvalidArgument")]
    [TestCase("10.0.0.1:502", TestName = "CreateAssetForEndpoint_HostPortEndpoint_ReturnsBadInvalidArgument")]
    public async Task CreateAssetForEndpoint_EndpointWithoutScheme_ReturnsBadInvalidArgument(string endpoint)
    {
        var assetName = "CreateAFENoScheme_" + Guid.NewGuid().ToString("N")[..8];

        var (status, _) = await CallCreateAssetForEndpointAsync(assetName, endpoint).ConfigureAwait(false);

        status.Should().Be(StatusCodes.BadInvalidArgument);
        await AssertAssetNameIsFreeAsync(assetName).ConfigureAwait(false);
    }

    [Test]
    public async Task CreateAssetForEndpoint_UnsupportedScheme_ReturnsBadNotSupported()
    {
        var assetName = "CreateAFEUnsupported_" + Guid.NewGuid().ToString("N")[..8];

        var (status, _) = await CallCreateAssetForEndpointAsync(assetName, "coap://unsupported.invalid/").ConfigureAwait(false);

        status.Should().Be(StatusCodes.BadNotSupported,
            "no SupportedWoTBindings entry serves coap://, and there is no fallback to an empty asset");
        await AssertAssetNameIsFreeAsync(assetName).ConfigureAwait(false);
    }

    [Test]
    public async Task CreateAssetForEndpoint_UnreachableSimulator_ReturnsBadNotFound()
    {
        var assetName = "CreateAFEUnreachable_" + Guid.NewGuid().ToString("N")[..8];

        var (status, _) = await CallCreateAssetForEndpointAsync(assetName, "opcplc-unreachable://plc.invalid/").ConfigureAwait(false);

        status.Should().Be(StatusCodes.BadNotFound, "the unreachable simulator's asset is not found on the network");
        await AssertAssetNameIsFreeAsync(assetName).ConfigureAwait(false);
    }

    [Test]
    public async Task CreateAssetForEndpoint_MaterializationFailure_RollsBackAndAllowsRetry()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var assetName = "CreateAFERollback_" + suffix;
        var endpoint = $"opcplc-sim://rollback-{suffix}.invalid/";
        var timeout = TimeSpan.FromSeconds(30);

        OpcPlc.CompanionSpecs.WotCon.WotConNodeManager.MaterializationFaultInjector = name =>
        {
            if (name == assetName)
            {
                throw new InvalidOperationException("injected materialization failure");
            }
        };
        try
        {
            // The timeout turns a deadlock between the rollback and the mutation gate into a test failure.
            var (failedStatus, _) = await CallCreateAssetForEndpointAsync(assetName, endpoint)
                .WaitAsync(timeout).ConfigureAwait(false);
            failedStatus.Should().Be(StatusCodes.BadInternalError);
        }
        finally
        {
            OpcPlc.CompanionSpecs.WotCon.WotConNodeManager.MaterializationFaultInjector = null;
        }

        var (assets, _) = await BrowseManagedAssetsAsync().ConfigureAwait(false);
        assets.Should().NotContain(r => r.BrowseName.Name == assetName, "the failed create must be rolled back");
        (await CallDiscoverAssetsAsync().ConfigureAwait(false)).Should().NotContain(endpoint);

        var (retryStatus, outputs) = await CallCreateAssetForEndpointAsync(assetName, endpoint)
            .WaitAsync(timeout).ConfigureAwait(false);
        StatusCode.IsGood(retryStatus).Should().BeTrue("a retry with the same name must succeed, got {0}", retryStatus);
        (await BrowseAssetVariableChildrenAsync(outputs[0].GetNodeId()).ConfigureAwait(false))
            .Select(r => r.BrowseName.Name).Should().Contain("temperature");
        (await CallDiscoverAssetsAsync().ConfigureAwait(false)).Should().Contain(endpoint);
    }

    [Test]
    public async Task CreateAssetForEndpoint_DuplicateName_ReturnsBadBrowseNameDuplicated()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var assetName = "CreateAFEDup_" + suffix;

        var (status1, _) = await CallAsync(
            objectId: WotConNodeId(WotAssetConnectionManagementObjectId),
            methodId: WotConNodeId(CreateAssetForEndpointTypeMethodId),
            arguments: new List<Variant>
            {
                new Variant(assetName),
                new Variant($"opc.tcp://first-{suffix}.invalid:4840"),
            }).ConfigureAwait(false);
        StatusCode.IsGood(status1).Should().BeTrue("first CreateAssetForEndpoint must succeed, got {0}", status1);

        var (status2, _) = await CallAsync(
            objectId: WotConNodeId(WotAssetConnectionManagementObjectId),
            methodId: WotConNodeId(CreateAssetForEndpointTypeMethodId),
            arguments: new List<Variant>
            {
                new Variant(assetName),
                new Variant($"opc.tcp://second-{suffix}.invalid:4840"),
            }).ConfigureAwait(false);
        status2.Should().Be(StatusCodes.BadBrowseNameDuplicated,
            "§6.3.5 inherits the §6.3.2 duplicate-name rule — a second create with the same AssetName must fail, got {0}", status2);
    }

    [TestCase("opcplc-sim://never-onboarded.invalid/", true, "Simulated",
        TestName = "ConnectionTest_SimulatorScheme_ReturnsSimulated")]
    [TestCase("modbus+tcp://host.docker.internal:1502/never-onboarded", true, "Simulated",
        TestName = "ConnectionTest_ModbusSchemeWithoutAsset_ReturnsSimulated")]
    [TestCase("http://never-onboarded.invalid/", true, "Simulated",
        TestName = "ConnectionTest_HttpScheme_ReturnsSimulated")]
    [TestCase("https://never-onboarded.invalid/", true, "Simulated",
        TestName = "ConnectionTest_HttpsScheme_ReturnsSimulated")]
    [TestCase("opc.tcp://never-onboarded.invalid:4840", true, "Simulated",
        TestName = "ConnectionTest_OpcUaScheme_ReturnsSimulated")]
    [TestCase("opcplc-unreachable://plc.invalid/", false, "Unreachable",
        TestName = "ConnectionTest_UnreachableSimulator_ReturnsUnreachable")]
    [TestCase("coap://never-onboarded.invalid/", false, "UnsupportedProtocol",
        TestName = "ConnectionTest_UnsupportedScheme_ReturnsUnsupportedProtocol")]
    [TestCase("10.0.0.1:502", false, "InvalidEndpoint",
        TestName = "ConnectionTest_EndpointWithoutScheme_ReturnsInvalidEndpoint")]
    public async Task ConnectionTest_ReportsReachabilityByScheme(string endpoint, bool expectedSuccess, string expectedStatus)
    {
        // OPC 10100-1 §6.3.6: Success reports whether a connection to the asset could be
        // established. The simulator decides that from the endpoint's URI scheme alone, so
        // ConnectionTest agrees with CreateAssetForEndpoint and no asset needs to exist.
        var (status, outputs) = await CallAsync(
            objectId: WotConNodeId(WotAssetConnectionManagementObjectId),
            methodId: WotConNodeId(ConnectionTestTypeMethodId),
            arguments: new List<Variant> { new Variant(endpoint) }).ConfigureAwait(false);

        StatusCode.IsGood(status).Should().BeTrue(
            "ConnectionTest method itself must return Good; the verdict travels on the outputs (§6.3.6), got {0}", status);
        outputs.Should().HaveCount(2, "§6.3.6 declares two output arguments (Success, Status)");
        outputs[0].AsBoxedObject(Variant.BoxingBehavior.Legacy).Should().Be(expectedSuccess);
        outputs[1].AsBoxedObject(Variant.BoxingBehavior.Legacy).Should().Be(expectedStatus);
    }

    [Test]
    public async Task ConnectionTest_AgreesWithCreateAssetForEndpoint()
    {
        // ConnectionTest before onboarding predicts the CreateAssetForEndpoint outcome.
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var endpoint = $"modbus+tcp://agree-{suffix}.invalid:502/1";

        var (_, before) = await CallAsync(
            objectId: WotConNodeId(WotAssetConnectionManagementObjectId),
            methodId: WotConNodeId(ConnectionTestTypeMethodId),
            arguments: new List<Variant> { new Variant(endpoint) }).ConfigureAwait(false);
        before[0].AsBoxedObject(Variant.BoxingBehavior.Legacy).Should().Be(true);

        var (createStatus, _) = await CallCreateAssetForEndpointAsync("ConnTestAgree_" + suffix, endpoint).ConfigureAwait(false);
        StatusCode.IsGood(createStatus).Should().BeTrue("CreateAssetForEndpoint must succeed, got {0}", createStatus);

        var (_, after) = await CallAsync(
            objectId: WotConNodeId(WotAssetConnectionManagementObjectId),
            methodId: WotConNodeId(ConnectionTestTypeMethodId),
            arguments: new List<Variant> { new Variant(endpoint) }).ConfigureAwait(false);
        after[0].AsBoxedObject(Variant.BoxingBehavior.Legacy).Should().Be(true);
        after[1].AsBoxedObject(Variant.BoxingBehavior.Legacy).Should().Be("Simulated");
    }

    [Test]
    public async Task SupportedWoTBindings_AdvertisesMockBindings()
    {
        // OPC 10100-1 §6.3.1: Property on WoTAssetConnectionManagementType. Materialized at
        // runtime under i=31 with a fresh NodeId; resolve by BrowseName under the management
        // object rather than by the type-side i=40. The server advertises every mock binding
        // it implements, in a stable order.
        var fileId = await ResolveChildByBrowseNameAsync(
            parent: WotConNodeId(WotAssetConnectionManagementObjectId),
            childBrowseName: "SupportedWoTBindings",
            isProperty: true).ConfigureAwait(false);

        var nodesToRead = new List<ReadValueId>
        {
            new ReadValueId { NodeId = fileId, AttributeId = Attributes.Value },
        };
        var resp = await Session.ReadAsync(
            null, 0, TimestampsToReturn.Neither, nodesToRead, CancellationToken.None).ConfigureAwait(false);
        var result = resp.Results[0];
        StatusCode.IsGood(result.StatusCode).Should().BeTrue(
            "SupportedWoTBindings must be readable, got {0}", result.StatusCode);
        result.WrappedValue.AsBoxedObject(Variant.BoxingBehavior.Legacy).Should().BeAssignableTo<string[]>(
            "SupportedWoTBindings is declared as WoTBindingType[] which the NodeSet backs with UriString[]");
        ((string[])result.WrappedValue.AsBoxedObject(Variant.BoxingBehavior.Legacy)).Should().Equal(
            "https://opcfoundation.org/OpcPlc/simulator",
            "https://opcfoundation.org/OpcPlc/unreachable-simulator",
            "https://www.w3.org/2019/wot/modbus",
            "https://www.w3.org/2019/wot/http",
            "http://opcfoundation.org/UA/WoT-Binding/");
    }

    [Test]
    public async Task Configuration_ObjectIsBrowseable()
    {
        // OPC 10100-1 §6.3.7: Configuration : WoTAssetConfigurationType is an Optional child
        // of WoTAssetConnectionManagementType. Exposes a single empty License property; the
        // <WoTConfigurationParameterName> placeholder is omitted.
        var configId = await ResolveChildByBrowseNameAsync(
            parent: WotConNodeId(WotAssetConnectionManagementObjectId),
            childBrowseName: "Configuration",
            isProperty: false).ConfigureAwait(false);

        // Browse forward HasTypeDefinition to confirm the type definition is WoTAssetConfigurationType.
        var typeDefBrowse = new BrowseDescription
        {
            NodeId = configId,
            BrowseDirection = BrowseDirection.Forward,
            ReferenceTypeId = ReferenceTypeIds.HasTypeDefinition,
            IncludeSubtypes = false,
            NodeClassMask = (uint)NodeClass.ObjectType,
            ResultMask = (uint)BrowseResultMask.All,
        };
        var typeDefResp = await Session.BrowseAsync(
            null, null, 0,
            new List<BrowseDescription> { typeDefBrowse },
            CancellationToken.None).ConfigureAwait(false);
        typeDefResp.Results.ToArray().Should().ContainSingle();
        var typeDefRefs = typeDefResp.Results[0].References.ToArray();
        typeDefRefs.Should().ContainSingle("Configuration must have exactly one HasTypeDefinition");
        var typeDefNodeId = ExpandedNodeId.ToNodeId(typeDefRefs[0].NodeId, Session.NamespaceUris);
        typeDefNodeId.Should().Be(WotConNodeId(WoTAssetConfigurationTypeId),
            "Configuration must be typed as WoTAssetConfigurationType per §6.3.7");

        // Resolve the License property and verify it reads as an empty string.
        var licenseId = await ResolveChildByBrowseNameAsync(
            parent: configId,
            childBrowseName: "License",
            isProperty: true).ConfigureAwait(false);

        var nodesToRead = new List<ReadValueId>
        {
            new ReadValueId { NodeId = licenseId, AttributeId = Attributes.Value },
        };
        var resp = await Session.ReadAsync(
            null, 0, TimestampsToReturn.Neither, nodesToRead, CancellationToken.None).ConfigureAwait(false);
        var result = resp.Results[0];
        StatusCode.IsGood(result.StatusCode).Should().BeTrue(
            "Configuration/License must be readable, got {0}", result.StatusCode);
        result.WrappedValue.AsBoxedObject(Variant.BoxingBehavior.Legacy).Should().Be("MIT",
            "License surfaces the SPDX identifier of the simulator's license per §6.3.7");
    }

    private Task<(StatusCode Status, List<Variant> Outputs)> CallCreateAssetForEndpointAsync(string assetName, string endpoint)
    {
        return CallAsync(
            objectId: WotConNodeId(WotAssetConnectionManagementObjectId),
            methodId: WotConNodeId(CreateAssetForEndpointTypeMethodId),
            arguments: new List<Variant> { new Variant(assetName), new Variant(endpoint) });
    }

    /// <summary>
    /// Asserts that a failed create left no asset behind: CreateAsset with the same name succeeds.
    /// </summary>
    private async Task AssertAssetNameIsFreeAsync(string assetName)
    {
        var (status, _) = await CallAsync(
            objectId: WotConNodeId(WotAssetConnectionManagementObjectId),
            methodId: WotConNodeId(CreateAssetMethodInstanceId),
            arguments: new List<Variant> { new Variant(assetName) }).ConfigureAwait(false);
        StatusCode.IsGood(status).Should().BeTrue("a rejected create must not leave an asset named '{0}', got {1}", assetName, status);
    }

    /// <summary>
    /// Browses forward <c>HasProperty</c> or <c>HasComponent</c> children of
    /// <paramref name="parent"/> and returns the NodeId of the single child whose
    /// BrowseName name part matches <paramref name="childBrowseName"/>. Fails the test if
    /// zero or more than one match.
    /// </summary>
    private async Task<NodeId> ResolveChildByBrowseNameAsync(NodeId parent, string childBrowseName, bool isProperty)
    {
        var bd = new BrowseDescription
        {
            NodeId = parent,
            BrowseDirection = BrowseDirection.Forward,
            ReferenceTypeId = isProperty ? ReferenceTypeIds.HasProperty : ReferenceTypeIds.HasComponent,
            IncludeSubtypes = true,
            NodeClassMask = isProperty ? (uint)NodeClass.Variable : (uint)NodeClass.Object,
            ResultMask = (uint)BrowseResultMask.All,
        };
        var resp = await Session.BrowseAsync(
            null, null, 0,
            new List<BrowseDescription> { bd },
            CancellationToken.None).ConfigureAwait(false);
        resp.Results.ToArray().Should().ContainSingle();
        var matches = resp.Results[0].References.ToArray()
            .Where(r => r.BrowseName.Name == childBrowseName)
            .ToList();
        matches.Should().ContainSingle(
            "expected exactly one '{0}' child of {1}", childBrowseName, parent);
        var nodeId = ExpandedNodeId.ToNodeId(matches[0].NodeId, Session.NamespaceUris);
        nodeId.IsNull.Should().BeFalse();
        return nodeId;
    }
}
