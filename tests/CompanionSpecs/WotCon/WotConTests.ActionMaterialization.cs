namespace OpcPlc.Tests.CompanionSpecs.WotCon;

using FluentAssertions;
using NUnit.Framework;
using Opc.Ua;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Tests for §6.3.9: a successful <c>CloseAndUpdate</c> materializes the TD's
/// <c>actions[*]</c> as OPC UA Methods under the asset. Covers argument synthesis from
/// the action's <c>input</c> / <c>output</c> JSON Schemas, invocation returning canned
/// outputs, and re-upload replacement semantics.
/// </summary>
public partial class WotConTests
{
    [Test]
    public async Task CloseAndUpdateTdWithActionsMaterializesMethodsUnderAsset()
    {
        var (assetId, fileId) = await CreateAssetAndResolveFileAsync("ActionAsset_" + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);

        const string td = """
            {
              "@context": "https://www.w3.org/2022/wot/td/v1.1",
              "title": "Lamp",
              "base": "opcplc-sim://lamp.invalid/",
              "actions": {
                "toggle": { "description": "Toggle the lamp", "forms": [{ "href": "actions/toggle" }] },
                "fade": {
                  "input":  { "type": "object", "properties": { "brightness": { "type": "integer" }, "duration": { "type": "number" } } },
                  "output": { "type": "object", "properties": { "success": { "type": "boolean" } } },
                  "forms": [{ "href": "actions/fade" }]
                }
              }
            }
            """;
        await UploadAndFinalizeTdAsync(fileId, td).ConfigureAwait(false);

        var methodRefs = await BrowseAssetMethodChildrenAsync(assetId).ConfigureAwait(false);
        methodRefs.Should().Contain(r => r.BrowseName.Name == "toggle");
        methodRefs.Should().Contain(r => r.BrowseName.Name == "fade");
    }

    [Test]
    public async Task CloseAndUpdateTdActionExposesInputAndOutputArgumentsFromJsonSchemas()
    {
        var (assetId, fileId) = await CreateAssetAndResolveFileAsync("ActionArgsAsset_" + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);

        const string td = """
            {
              "@context": "https://www.w3.org/2022/wot/td/v1.1",
              "title": "Lamp",
              "base": "opcplc-sim://lamp.invalid/",
              "actions": {
                "fade": {
                  "input":  { "type": "object", "properties": { "brightness": { "type": "integer" }, "duration": { "type": "number" } } },
                  "output": { "type": "object", "properties": { "success": { "type": "boolean" } } },
                  "forms": [{ "href": "actions/fade" }]
                }
              }
            }
            """;
        await UploadAndFinalizeTdAsync(fileId, td).ConfigureAwait(false);

        var methodRefs = await BrowseAssetMethodChildrenAsync(assetId).ConfigureAwait(false);
        var fadeMethodId = ToNodeId(methodRefs.Single(r => r.BrowseName.Name == "fade").NodeId);

        var inputArgs = await ReadArgumentArrayAsync(fadeMethodId, BrowseNames.InputArguments).ConfigureAwait(false);
        inputArgs.Should().HaveCount(2);
        inputArgs.Should().Contain(a => a.Name == "brightness" && a.DataType == DataTypeIds.Int64);
        inputArgs.Should().Contain(a => a.Name == "duration" && a.DataType == DataTypeIds.Double);

        var outputArgs = await ReadArgumentArrayAsync(fadeMethodId, BrowseNames.OutputArguments).ConfigureAwait(false);
        outputArgs.Should().ContainSingle();
        outputArgs[0].Name.Should().Be("success");
        outputArgs[0].DataType.Should().Be(DataTypeIds.Boolean);
    }

    [Test]
    public async Task CloseAndUpdateTdActionInvocationReturnsCannedOutputValues()
    {
        var (assetId, fileId) = await CreateAssetAndResolveFileAsync("InvokeActionAsset_" + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);

        const string td = """
            {
              "@context": "https://www.w3.org/2022/wot/td/v1.1",
              "title": "Lamp",
              "base": "opcplc-sim://lamp.invalid/",
              "actions": {
                "fade": {
                  "input":  { "type": "object", "properties": { "brightness": { "type": "integer" } } },
                  "output": { "type": "object", "properties": { "success": { "type": "boolean" }, "ticks": { "type": "integer" } } },
                  "forms": [{ "href": "actions/fade" }]
                }
              }
            }
            """;
        await UploadAndFinalizeTdAsync(fileId, td).ConfigureAwait(false);

        var methodRefs = await BrowseAssetMethodChildrenAsync(assetId).ConfigureAwait(false);
        var fadeMethodId = ToNodeId(methodRefs.Single(r => r.BrowseName.Name == "fade").NodeId);

        var (status, outputs) = await CallAsync(
            objectId: assetId,
            methodId: fadeMethodId,
            arguments: new List<Variant> { new Variant((long)int.MaxValue + 1) }).ConfigureAwait(false);

        StatusCode.IsGood(status).Should().BeTrue("invocation should succeed, got {0}", status);
        outputs.Should().HaveCount(2, "two output arguments declared in the TD");
        outputs[0].AsBoxedObject(Variant.BoxingBehavior.Legacy).Should().BeOfType<bool>();
        outputs[1].AsBoxedObject(Variant.BoxingBehavior.Legacy).Should().BeOfType<long>();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task CloseAndUpdate_IntegerAction_UsesInt64ArgumentsAndOutputs(bool isArray)
    {
        var (assetId, fileId) = await CreateAssetAndResolveFileAsync(
            "Int64Action_" + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);
        string schema = isArray
            ? """{ "type": "array", "items": { "type": "integer" } }"""
            : """{ "type": "integer" }""";
        string td = $$"""
            {
              "@context": "https://www.w3.org/2022/wot/td/v1.1",
              "title": "Int64Actions",
              "base": "opcplc-sim://int64-actions.invalid/",
              "actions": { "count": { "input": {{schema}}, "output": {{schema}}, "forms": [{ "href": "count" }] } }
            }
            """;
        await UploadAndFinalizeTdAsync(fileId, td).ConfigureAwait(false);

        var refs = await BrowseAssetMethodChildrenAsync(assetId).ConfigureAwait(false);
        var methodId = ToNodeId(refs.Single(r => r.BrowseName.Name == "count").NodeId);
        foreach (string browseName in new[] { BrowseNames.InputArguments, BrowseNames.OutputArguments })
        {
            var args = await ReadArgumentArrayAsync(methodId, browseName).ConfigureAwait(false);
            args.Should().ContainSingle();
            args[0].DataType.Should().Be(DataTypeIds.Int64);
            args[0].ValueRank.Should().Be(isArray ? ValueRanks.OneDimension : ValueRanks.Scalar);
        }

        var input = isArray ? Variant.From(new long[] { long.MinValue, long.MaxValue }.ToArrayOf())
            : new Variant(long.MaxValue);
        var (status, outputs) = await CallAsync(
            assetId, methodId, new List<Variant> { input }).ConfigureAwait(false);
        StatusCode.IsGood(status).Should().BeTrue("Int64 action invocation should succeed, got {0}", status);
        outputs.Should().ContainSingle();
        if (isArray)
        {
            outputs[0].AsBoxedObject(Variant.BoxingBehavior.Legacy).Should().BeOfType<long[]>().Which.Should().Equal(
                10_000_000_000L, 10_000_000_001L, 10_000_000_002L);
        }
        else
        {
            outputs[0].AsBoxedObject(Variant.BoxingBehavior.Legacy).Should().BeOfType<long>()
                .Which.Should().Be(10_000_000_000L);
        }
    }

    [Test]
    public async Task CloseAndUpdateReuploadReplacesMaterializedActions()
    {
        var (assetId, fileId) = await CreateAssetAndResolveFileAsync("ReplaceActionAsset_" + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);

        const string firstTd = """
            {
              "@context": "https://www.w3.org/2022/wot/td/v1.1",
              "title": "First",
              "base": "opcplc-sim://replace-actions.invalid/",
              "actions": { "alpha": { "forms": [{ "href": "alpha" }] } }
            }
            """;
        await UploadAndFinalizeTdAsync(fileId, firstTd).ConfigureAwait(false);

        var firstMethodRefs = await BrowseAssetMethodChildrenAsync(assetId).ConfigureAwait(false);
        var alphaMethodId = ToNodeId(firstMethodRefs.Single(r => r.BrowseName.Name == "alpha").NodeId);

        const string secondTd = """
            {
              "@context": "https://www.w3.org/2022/wot/td/v1.1",
              "title": "Second",
              "base": "opcplc-sim://replace-actions.invalid/",
              "actions": { "beta": { "forms": [{ "href": "beta" }] } }
            }
            """;
        await UploadAndFinalizeTdAsync(fileId, secondTd).ConfigureAwait(false);

        var secondMethodRefs = await BrowseAssetMethodChildrenAsync(assetId).ConfigureAwait(false);
        secondMethodRefs.Should().Contain(r => r.BrowseName.Name == "beta");
        secondMethodRefs.Should().NotContain(r => r.BrowseName.Name == "alpha",
            "re-upload must drop methods from the previous TD generation");
        await AssertMethodIsGoneAsync(assetId, alphaMethodId).ConfigureAwait(false);
    }

    [Test]
    public async Task ChillerTd_ActionMapsToCallableMethod()
    {
        var (assetId, _) = await CreateChillerAssetAsync().ConfigureAwait(false);

        var methodRef = (await BrowseAssetMethodChildrenAsync(assetId).ConfigureAwait(false))
            .Should().ContainSingle(r => r.BrowseName.Name == "SetTemperature").Subject;
        methodRef.BrowseName.NamespaceIndex.Should().Be(WotConNamespaceIndex);
        methodRef.DisplayName.Text.Should().Be("Set Temperature");
        var methodId = ToNodeId(methodRef.NodeId);

        var inputs = await ReadArgumentArrayAsync(methodId, BrowseNames.InputArguments).ConfigureAwait(false);
        inputs.Select(a => (a.Name, a.DataType, a.ValueRank)).Should().Equal(
            ("target", DataTypeIds.Double, ValueRanks.Scalar));
        var outputs = await ReadArgumentArrayAsync(methodId, BrowseNames.OutputArguments).ConfigureAwait(false);
        outputs.Select(a => (a.Name, a.DataType, a.ValueRank)).Should().Equal(
            ("accepted", DataTypeIds.Boolean, ValueRanks.Scalar),
            ("effectiveTarget", DataTypeIds.Double, ValueRanks.Scalar));

        (await ReadArgumentsDescriptionAsync(methodId, BrowseNames.InputArguments).ConfigureAwait(false))
            .Should().Be("SetTemperatureInput");
        (await ReadArgumentsDescriptionAsync(methodId, BrowseNames.OutputArguments).ConfigureAwait(false))
            .Should().Be("SetTemperatureOutput");

        var (status, values) = await CallAsync(assetId, methodId, [new Variant(22.5)]).ConfigureAwait(false);
        StatusCode.IsGood(status).Should().BeTrue("the call should succeed, got {0}", status);
        values.Should().HaveCount(2);
        values[0].AsBoxedObject(Variant.BoxingBehavior.Legacy).Should().BeOfType<bool>();
        values[1].AsBoxedObject(Variant.BoxingBehavior.Legacy).Should().BeOfType<double>();
    }

    [Test]
    public async Task ChillerTd_InputOnlyAction_HasNoOutputArguments()
    {
        var (assetId, _) = await CreateChillerAssetAsync().ConfigureAwait(false);
        var methodId = await FindActionMethodAsync(assetId, "AcknowledgeAlarm").ConfigureAwait(false);

        (await BrowsePropertyNamesAsync(methodId).ConfigureAwait(false))
            .Should().Equal(BrowseNames.InputArguments);
        var (status, outputs) = await CallAsync(assetId, methodId, [new Variant("alarm-1")]).ConfigureAwait(false);
        StatusCode.IsGood(status).Should().BeTrue("the call should succeed, got {0}", status);
        outputs.Should().BeEmpty();
    }

    [Test]
    public async Task ActionCall_InvalidArguments_AreRejected()
    {
        var (assetId, _) = await CreateChillerAssetAsync().ConfigureAwait(false);
        var methodId = await FindActionMethodAsync(assetId, "SetTemperature").ConfigureAwait(false);

        (await CallAsync(assetId, methodId, []).ConfigureAwait(false))
            .Status.Should().Be(StatusCodes.BadArgumentsMissing);
        (await CallAsync(assetId, methodId, [new Variant(22.5), new Variant(1.0)]).ConfigureAwait(false))
            .Status.Should().Be(StatusCodes.BadTooManyArguments);
        (await CallAsync(assetId, methodId, [new Variant("warm")]).ConfigureAwait(false))
            .Status.Should().Be(StatusCodes.BadInvalidArgument);
    }

    [Test]
    public async Task ActionCall_OnOtherAsset_IsRejected()
    {
        var (firstAssetId, _) = await CreateChillerAssetAsync().ConfigureAwait(false);
        var (secondAssetId, _) = await CreateChillerAssetAsync().ConfigureAwait(false);
        var methodId = await FindActionMethodAsync(firstAssetId, "SetTemperature").ConfigureAwait(false);

        var (status, _) = await CallAsync(secondAssetId, methodId, [new Variant(22.5)]).ConfigureAwait(false);

        status.Should().Be(StatusCodes.BadMethodInvalid);
    }

    [Test]
    public async Task DeleteAsset_RemovesActionMethods()
    {
        var (assetId, _) = await CreateChillerAssetAsync().ConfigureAwait(false);
        var methodId = await FindActionMethodAsync(assetId, "SetTemperature").ConfigureAwait(false);

        var (deleteStatus, _) = await CallAsync(
            WotConNodeId(WotAssetConnectionManagementObjectId),
            WotConNodeId(DeleteAssetMethodInstanceId),
            [new Variant(assetId)]).ConfigureAwait(false);

        StatusCode.IsGood(deleteStatus).Should().BeTrue("DeleteAsset should succeed, got {0}", deleteStatus);
        await AssertMethodIsGoneAsync(assetId, methodId).ConfigureAwait(false);
    }

    [TestCase("""
        "uav:BrowseName": "Reset"
        """, "Reset")]
    [TestCase("""
        "uav:BrowseName": "nsu=http://example.com/UA/;Reset"
        """, "Reset")]
    [TestCase("""
        "uav:BrowseName": "Pump:Reset"
        """, "Pump:Reset")]
    [TestCase("""
        "uav:browseName": "1:Reset"
        """, "Reset")]
    [TestCase("""
        "uav:browseName": "Lower", "uav:BrowseName": "Upper"
        """, "Upper")]
    [TestCase("""
        "uav:BrowseName": "1:"
        """, "reset")]
    [TestCase("""
        "uav:BrowseName": 42
        """, "reset")]
    public async Task ActionBrowseName_UsesNamePartOrActionKey(string browseNameMembers, string expected)
    {
        var (assetId, fileId) = await CreateAssetAndResolveFileAsync(
            "ActionName_" + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);
        await UploadAndFinalizeTdAsync(fileId, $$"""
            {
              "title": "Names",
              "base": "opcplc-sim://names.invalid/",
              "actions": { "reset": { {{browseNameMembers}}, "forms": [{ "href": "reset" }] } }
            }
            """).ConfigureAwait(false);

        var methodRef = (await BrowseAssetMethodChildrenAsync(assetId).ConfigureAwait(false))
            .Should().ContainSingle().Subject;
        methodRef.BrowseName.Name.Should().Be(expected);
        methodRef.DisplayName.Text.Should().Be("reset", "a missing title falls back to the action key");
    }

    [Test]
    public async Task ActionBrowseName_Duplicate_ReturnsBadDecodingErrorAndKeepsStoredTd()
    {
        var (assetId, fileId) = await CreateChillerAssetAsync().ConfigureAwait(false);

        var status = await UploadTdToFileAsync(fileId, """
            {
              "title": "Duplicates",
              "base": "opcplc-sim://duplicates.invalid/",
              "actions": {
                "first": { "uav:BrowseName": "1:second", "forms": [{ "href": "first" }] },
                "second": { "forms": [{ "href": "second" }] }
              }
            }
            """).ConfigureAwait(false);

        status.Should().Be(StatusCodes.BadDecodingError);
        (await BrowseAssetMethodChildrenAsync(assetId).ConfigureAwait(false))
            .Should().Contain(r => r.BrowseName.Name == "SetTemperature");
    }

    /// <summary>
    /// Creates an asset from an Actions-only TD with the action shapes of the aio-opcua-connector
    /// HTTP chiller sample.
    /// </summary>
    private async Task<(NodeId AssetId, NodeId FileId)> CreateChillerAssetAsync()
    {
        var (assetId, fileId) = await CreateAssetAndResolveFileAsync(
            "Chiller_" + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);
        await UploadAndFinalizeTdAsync(fileId, """
            {
              "@context": [
                "https://www.w3.org/2022/wot/td/v1.1",
                { "htv": "http://www.w3.org/2011/http#", "uav": "http://opcfoundation.org/UA/WoT-Con/" }
              ],
              "title": "Line 1 Coolant Chiller 02",
              "base": "https://chiller-02.invalid/api/v1/",
              "actions": {
                "setTemperature": {
                  "title": "Set Temperature",
                  "uav:BrowseName": "1:SetTemperature",
                  "input": {
                    "type": "object",
                    "title": "SetTemperatureInput",
                    "properties": { "target": { "type": "number", "minimum": 4, "maximum": 30 } },
                    "required": ["target"]
                  },
                  "output": {
                    "type": "object",
                    "title": "SetTemperatureOutput",
                    "properties": {
                      "accepted": { "type": "boolean" },
                      "effectiveTarget": { "type": "number" }
                    }
                  },
                  "forms": [{ "op": "invokeaction", "href": "setTemperature", "htv:methodName": "POST" }]
                },
                "acknowledgeAlarm": {
                  "title": "Acknowledge Alarm",
                  "uav:BrowseName": "1:AcknowledgeAlarm",
                  "input": { "type": "object", "properties": { "alarmId": { "type": "string" } } },
                  "forms": [{ "op": "invokeaction", "href": "acknowledgeAlarm", "htv:methodName": "POST" }]
                }
              }
            }
            """).ConfigureAwait(false);
        return (assetId, fileId);
    }

    private async Task<NodeId> FindActionMethodAsync(NodeId assetId, string browseName)
    {
        var refs = await BrowseAssetMethodChildrenAsync(assetId).ConfigureAwait(false);
        return ToNodeId(refs.Single(r => r.BrowseName.Name == browseName).NodeId);
    }

    private async Task AssertMethodIsGoneAsync(NodeId assetId, NodeId methodId)
    {
        (await ReadAttributeAsync(methodId, Attributes.NodeClass).ConfigureAwait(false))
            .StatusCode.Should().Be(StatusCodes.BadNodeIdUnknown);
        var (callStatus, _) = await CallAsync(assetId, methodId, []).ConfigureAwait(false);
        StatusCode.IsBad(callStatus).Should().BeTrue("a removed Method must not be callable, got {0}", callStatus);
    }

    private async Task<string> ReadArgumentsDescriptionAsync(NodeId methodId, string argumentsBrowseName)
    {
        var propertyRef = (await BrowsePropertiesAsync(methodId).ConfigureAwait(false))
            .Single(r => r.BrowseName.Name == argumentsBrowseName);
        var value = await ReadAttributeAsync(ToNodeId(propertyRef.NodeId), Attributes.Description).ConfigureAwait(false);
        StatusCode.IsGood(value.StatusCode).Should().BeTrue();
        return ((LocalizedText)value.WrappedValue.AsBoxedObject(Variant.BoxingBehavior.Legacy)).Text;
    }

    private async Task<string[]> BrowsePropertyNamesAsync(NodeId nodeId) =>
        (await BrowsePropertiesAsync(nodeId).ConfigureAwait(false)).Select(r => r.BrowseName.Name).ToArray();

    private async Task<ReferenceDescription[]> BrowsePropertiesAsync(NodeId nodeId)
    {
        var resp = await Session.BrowseAsync(
            null, null, 0,
            new List<BrowseDescription>
            {
                new()
                {
                    NodeId = nodeId,
                    BrowseDirection = BrowseDirection.Forward,
                    ReferenceTypeId = ReferenceTypeIds.HasProperty,
                    IncludeSubtypes = true,
                    ResultMask = (uint)BrowseResultMask.All,
                },
            },
            CancellationToken.None).ConfigureAwait(false);
        return resp.Results[0].References.ToArray();
    }

    private async Task<DataValue> ReadAttributeAsync(NodeId nodeId, uint attributeId)
    {
        var resp = await Session.ReadAsync(
            null, 0, TimestampsToReturn.Neither,
            new List<ReadValueId> { new() { NodeId = nodeId, AttributeId = attributeId } },
            CancellationToken.None).ConfigureAwait(false);
        return resp.Results[0];
    }

    private async Task<List<ReferenceDescription>> BrowseAssetMethodChildrenAsync(NodeId assetId)
    {
        var bd = new BrowseDescription
        {
            NodeId = assetId,
            BrowseDirection = BrowseDirection.Forward,
            ReferenceTypeId = ReferenceTypeIds.HasComponent,
            IncludeSubtypes = true,
            NodeClassMask = (uint)NodeClass.Method,
            ResultMask = (uint)BrowseResultMask.All,
        };
        var resp = await Session.BrowseAsync(
            null, null, 0,
            new List<BrowseDescription> { bd },
            CancellationToken.None).ConfigureAwait(false);
        resp.Results.ToArray().Should().ContainSingle();
        return resp.Results[0].References.ToArray().ToList();
    }

    private async Task<Argument[]> ReadArgumentArrayAsync(NodeId methodId, string argumentsBrowseName)
    {
        var browsePath = new BrowsePath
        {
            StartingNode = methodId,
            RelativePath = new RelativePath
            {
                Elements =
                [
                    new RelativePathElement
                    {
                        ReferenceTypeId = ReferenceTypeIds.HasProperty,
                        IsInverse = false,
                        IncludeSubtypes = true,
                        TargetName = new QualifiedName(argumentsBrowseName, 0),
                    },
                ],
            },
        };

        var resp = await Session.TranslateBrowsePathsToNodeIdsAsync(
            null,
            new List<BrowsePath> { browsePath },
            CancellationToken.None).ConfigureAwait(false);
        resp.Results.ToArray().Should().ContainSingle();
        var bp = resp.Results[0];
        StatusCode.IsGood(bp.StatusCode).Should().BeTrue("{0} property must resolve, got {1}", argumentsBrowseName, bp.StatusCode);
        bp.Targets.ToArray().Should().ContainSingle();
        var argsNodeId = ToNodeId(bp.Targets[0].TargetId);

        var dv = await ReadDataValueAsync(argsNodeId).ConfigureAwait(false);
        StatusCode.IsGood(dv.StatusCode).Should().BeTrue();
        var extObjects = dv.WrappedValue.AsBoxedObject(Variant.BoxingBehavior.Legacy) as ExtensionObject[];
        extObjects.Should().NotBeNull("{0} should decode as ExtensionObject[]", argumentsBrowseName);
        return extObjects.Select(value => (Argument)ExtensionObject.ToEncodeable(value)).ToArray();
    }
}
