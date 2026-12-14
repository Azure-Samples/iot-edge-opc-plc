namespace OpcPlc.Tests.CompanionSpecs.WotCon;

using FluentAssertions;
using NUnit.Framework;
using Opc.Ua;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Verifies model-change events raised by the WoT asset-management methods.
/// </summary>
[TestFixture]
public class WotConModelChangeEventTests : SubscriptionTestsBase
{
    private const uint WotAssetConnectionManagementObjectId = 31;
    private const uint CreateAssetMethodInstanceId = 32;
    private const uint DeleteAssetMethodInstanceId = 35;
    private const uint CreateAssetForEndpointTypeMethodId = 49;
    private const uint FileCloseAndUpdateTypeMethodId = 111;

    private NodeId _eventType;

    public WotConModelChangeEventTests() : base(["--wotcon"])
    {
    }

    private ushort WotConNamespaceIndex => (ushort)Session.NamespaceUris.GetIndex(OpcPlc.Namespaces.WotCon);

    [SetUp]
    public async Task CreateMonitoredItem()
    {
        _eventType = ObjectTypeIds.GeneralModelChangeEventType;

        SetUpMonitoredItem(Server, NodeClass.Object, Attributes.EventNotifier);

        var filter = (EventFilter)MonitoredItem.Filter;
        filter.WhereClause.Push(FilterOperator.OfType, _eventType);
        filter.SelectClauses += new SimpleAttributeOperand
        {
            TypeDefinitionId = _eventType,
            BrowsePath = [new QualifiedName(BrowseNames.Changes)],
            AttributeId = Attributes.Value,
        };

        await AddMonitoredItemAsync().ConfigureAwait(false);
    }

    [Test]
    public async Task CreateAsset_ReportsNodeAdded()
    {
        ClearEvents();

        var assetId = await CreateAssetAsync("ModelChangeCreate_" + Guid.NewGuid().ToString("N")[..8])
            .ConfigureAwait(false);

        AssertModelChange(assetId, ModelChangeStructureVerbMask.NodeAdded);
    }

    [Test]
    public async Task CreateAssetForEndpoint_ReportsNodeAdded()
    {
        ClearEvents();

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (status, outputs) = await CallAsync(
            WotConNodeId(WotAssetConnectionManagementObjectId),
            WotConNodeId(CreateAssetForEndpointTypeMethodId),
            [
                new Variant("ModelChangeEndpoint_" + suffix),
                new Variant($"opc.tcp://model-change-{suffix}.invalid:4840"),
            ]).ConfigureAwait(false);

        StatusCode.IsGood(status).Should().BeTrue("CreateAssetForEndpoint should succeed, got {0}", status);
        var assetId = outputs.Should().ContainSingle().Subject.GetNodeId();
        assetId.IsNull.Should().BeFalse();

        AssertModelChange(assetId, ModelChangeStructureVerbMask.NodeAdded);
    }

    [Test]
    public async Task DeleteAsset_ReportsNodeDeleted()
    {
        ClearEvents();

        var assetId = await CreateAssetAsync("ModelChangeDelete_" + Guid.NewGuid().ToString("N")[..8])
            .ConfigureAwait(false);

        var (status, _) = await CallAsync(
            WotConNodeId(WotAssetConnectionManagementObjectId),
            WotConNodeId(DeleteAssetMethodInstanceId),
            [new Variant(assetId)]).ConfigureAwait(false);

        StatusCode.IsGood(status).Should().BeTrue("DeleteAsset should succeed, got {0}", status);

        AssertModelChange(assetId, ModelChangeStructureVerbMask.NodeDeleted, expectedEventCount: 2);
    }

    [Test]
    public async Task UploadThingDescription_ReportsOneAssetChangePerGeneration()
    {
        ClearEvents();

        var assetId = await CreateAssetAsync("ModelChangeUpload_" + Guid.NewGuid().ToString("N")[..8])
            .ConfigureAwait(false);
        var fileId = await ResolveWotFileAsync(assetId).ConfigureAwait(false);

        await UploadThingDescriptionAsync(fileId, "first", "second").ConfigureAwait(false);
        await UploadThingDescriptionAsync(fileId, "third").ConfigureAwait(false);

        // ReceiveEvents asserts the exact total, so a duplicate emission fails the test.
        var verbs = ReceiveEvents(3)
            .Cast<EventFieldList>()
            .Select(EventFieldListToDictionary)
            .Select(fields => GetChanges(fields).Should().ContainSingle().Subject)
            .Select(change =>
            {
                change.Affected.Should().Be(assetId);
                return (ModelChangeStructureVerbMask)change.Verb;
            })
            .ToList();

        // A re-upload replaces every TD-derived node but must raise a single change, not one per node.
        verbs.Should().Equal(
            ModelChangeStructureVerbMask.NodeAdded,
            ModelChangeStructureVerbMask.ReferenceAdded,
            ModelChangeStructureVerbMask.ReferenceDeleted | ModelChangeStructureVerbMask.ReferenceAdded);
    }

    private void AssertModelChange(
        NodeId assetId,
        ModelChangeStructureVerbMask expectedVerb,
        int expectedEventCount = 1)
    {
        var receivedEvents = ReceiveAtMostEvents(expectedEventCount)
            .Cast<EventFieldList>()
            .Select(EventFieldListToDictionary)
            .ToList();
        var eventFields = receivedEvents.Should().ContainSingle(
            fields => GetChanges(fields).Any(change =>
                change.Affected == assetId
                && ((ModelChangeStructureVerbMask)change.Verb).HasFlag(expectedVerb))).Subject;
        eventFields.Should().Contain(new Dictionary<string, object>
        {
            ["/EventType"] = _eventType,
            ["/SourceNode"] = Server,
            ["/SourceName"] = "Server",
        });

        var change = GetChanges(eventFields).Should().ContainSingle().Subject;
        change.Affected.Should().Be(assetId);
        change.AffectedType.Should().Be(ObjectTypeIds.BaseObjectType);
        ((ModelChangeStructureVerbMask)change.Verb).Should().HaveFlag(expectedVerb);
    }

    private static ModelChangeStructureDataType[] GetChanges(Dictionary<string, object> eventFields)
    {
        return eventFields["/Changes"] switch
        {
            ArrayOf<ModelChangeStructureDataType> values => values.ToArray(),
            ArrayOf<ExtensionObject> values => values.ToArray().Select(ExtensionObject.ToEncodeable)
                .OfType<ModelChangeStructureDataType>()
                .ToArray(),
            object value => throw new AssertionException(
                $"Expected model-change structures but received {value?.GetType().FullName ?? "null"}."),
        };
    }

    private async Task<NodeId> CreateAssetAsync(string assetName)
    {
        var (status, outputs) = await CallAsync(
            WotConNodeId(WotAssetConnectionManagementObjectId),
            WotConNodeId(CreateAssetMethodInstanceId),
            [new Variant(assetName)]).ConfigureAwait(false);

        StatusCode.IsGood(status).Should().BeTrue("CreateAsset should succeed, got {0}", status);
        var assetId = outputs.Should().ContainSingle().Subject.GetNodeId();
        assetId.IsNull.Should().BeFalse();
        return assetId;
    }

    private async Task<NodeId> ResolveWotFileAsync(NodeId assetId)
    {
        var response = await Session.TranslateBrowsePathsToNodeIdsAsync(
            null,
            new List<BrowsePath>
            {
                new()
                {
                    StartingNode = assetId,
                    RelativePath = new RelativePath
                    {
                        Elements =
                        [
                            new RelativePathElement
                            {
                                ReferenceTypeId = ReferenceTypeIds.HasComponent,
                                IncludeSubtypes = true,
                                TargetName = new QualifiedName("WoTFile", WotConNamespaceIndex),
                            },
                        ],
                    },
                },
            },
            CancellationToken.None).ConfigureAwait(false);

        var target = response.Results.ToArray().Should().ContainSingle().Subject.Targets.ToArray()
            .Should().ContainSingle().Subject;
        return ToNodeId(target.TargetId);
    }

    private async Task UploadThingDescriptionAsync(NodeId fileId, params string[] propertyNames)
    {
        string properties = string.Join(", ", propertyNames.Select(name => $$"""
            "{{name}}": { "type": "integer", "forms": [{ "href": "{{name}}" }] }
            """));
        string td = $$"""
            {
              "@context": "https://www.w3.org/2022/wot/td/v1.1",
              "title": "ModelChangeThing",
              "base": "opcplc-sim://model-change-thing.invalid/",
              "properties": { {{properties}} }
            }
            """;

        var (openStatus, openOutputs) = await CallAsync(
            fileId,
            new NodeId(Methods.FileType_Open, 0),
            [new Variant((byte)6)]).ConfigureAwait(false);
        StatusCode.IsGood(openStatus).Should().BeTrue("Open should succeed, got {0}", openStatus);
        uint handle = Convert.ToUInt32(openOutputs[0].AsBoxedObject(Variant.BoxingBehavior.Legacy));

        var (writeStatus, _) = await CallAsync(
            fileId,
            new NodeId(Methods.FileType_Write, 0),
            [new Variant(handle), Variant.From((ByteString)System.Text.Encoding.UTF8.GetBytes(td))])
            .ConfigureAwait(false);
        StatusCode.IsGood(writeStatus).Should().BeTrue("Write should succeed, got {0}", writeStatus);

        var (closeStatus, _) = await CallAsync(
            fileId,
            WotConNodeId(FileCloseAndUpdateTypeMethodId),
            [new Variant(handle)]).ConfigureAwait(false);
        StatusCode.IsGood(closeStatus).Should().BeTrue("CloseAndUpdate should succeed, got {0}", closeStatus);
    }

    private async Task<(StatusCode Status, List<Variant> Outputs)> CallAsync(
        NodeId objectId,
        NodeId methodId,
        List<Variant> arguments)
    {
        var response = await Session.CallAsync(
            null,
            new List<CallMethodRequest>
            {
                new CallMethodRequest
                {
                    ObjectId = objectId,
                    MethodId = methodId,
                    InputArguments = arguments,
                },
            },
            CancellationToken.None).ConfigureAwait(false);

        var result = response.Results.ToArray().Should().ContainSingle().Subject;
        return (result.StatusCode, result.OutputArguments.ToArray().ToList());
    }

    private NodeId WotConNodeId(uint identifier) => new(identifier, WotConNamespaceIndex);
}
