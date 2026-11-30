namespace OpcPlc.Tests;

using FluentAssertions;
using NUnit.Framework;
using Opc.Ua;
using Opc.Ua.Client;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

[TestFixture]
public class AggregationSimulationTests : SimulatorTestsBase
{
    private const string AggregationNamespace = "http://microsoft.com/Opc/OpcPlc/Aggregation";

    public AggregationSimulationTests() : base(["--aggregation"])
    {
    }

    [Test]
    public async Task AggregationRootIsDiscoverable()
    {
        BrowseResult result = await BrowseAsync(ObjectsFolder, 0).ConfigureAwait(false);

        result.StatusCode.Should().Be(StatusCodes.Good);
        ReferenceDescription root = result.References.Should().ContainSingle(
            reference => reference.BrowseName.Name == "Aggregation",
            "enabling aggregation should expose its separate object under Objects").Subject;
        root.DisplayName.Text.Should().Be("Aggregation");
        root.NodeId.Should().Be(new ExpandedNodeId(LocalId("AggregationSimulation")));
    }

    [Test]
    public async Task ProcessValuesChangeWhileStaticValueStaysUnchanged()
    {
        await ResetAsync().ConfigureAwait(false);
        NodeId temperatureId = SourceId(1, "Device.Temperature");
        NodeId pressureId = SourceId(1, "Device.Pressure");
        NodeId runningId = SourceId(1, "Device.Running");
        double temperature = await ReadValueAsync<double>(temperatureId).ConfigureAwait(false);
        double pressure = await ReadValueAsync<double>(pressureId).ConfigureAwait(false);
        bool running = await ReadValueAsync<bool>(runningId).ConfigureAwait(false);

        FireTimersWithPeriod(TimeSpan.FromSeconds(1), 1);

        (await ReadValueAsync<double>(temperatureId).ConfigureAwait(false)).Should().NotBe(temperature);
        (await ReadValueAsync<double>(pressureId).ConfigureAwait(false)).Should().NotBe(pressure);
        (await ReadValueAsync<bool>(runningId).ConfigureAwait(false)).Should().NotBe(running);

        NodeId staticId = SourceId(1, "Device.StaticValue");
        (await WriteValueAsync(staticId, 123.5).ConfigureAwait(false)).Should().Be(StatusCodes.Good);
        FireTimersWithPeriod(TimeSpan.FromSeconds(1), 3);
        (await ReadValueAsync<double>(staticId).ConfigureAwait(false)).Should().Be(123.5);
    }

    [Test]
    public async Task PartialBrowseRecoversWithStableSourceIdentities()
    {
        await ResetAsync().ConfigureAwait(false);
        BrowseResult initial = await BrowseAsync(LocalId("MergedData"), 0).ConfigureAwait(false);
        initial.StatusCode.Should().Be(StatusCodes.Good);
        initial.References.Should().HaveCount(3);
        initial.References.Select(reference => reference.BrowseName.Name).Should().OnlyContain(name => name == "Device");
        initial.References.Select(reference => reference.NodeId.NamespaceIndex).Distinct().Should().HaveCount(3);

        await SetAvailabilityAsync(true, false, false).ConfigureAwait(false);
        BrowseResult partial = await BrowseAsync(LocalId("MergedData"), 0).ConfigureAwait(false);
        partial.StatusCode.Should().Be(StatusCodes.UncertainNotAllNodesAvailable);
        partial.References.Should().ContainSingle()
            .Which.NodeId.Should().Be(new ExpandedNodeId(SourceId(1, "Device")));

        await SetAvailabilityAsync(false, false, false).ConfigureAwait(false);
        BrowseResult empty = await BrowseAsync(LocalId("MergedData"), 0).ConfigureAwait(false);
        empty.StatusCode.Should().Be(StatusCodes.UncertainNotAllNodesAvailable);
        empty.References.Should().BeEmpty();

        await ResetAsync().ConfigureAwait(false);
        BrowseResult recovered = await BrowseAsync(LocalId("MergedData"), 0).ConfigureAwait(false);
        recovered.StatusCode.Should().Be(StatusCodes.Good);
        recovered.References.Select(reference => reference.NodeId)
            .Should().BeEquivalentTo(initial.References.Select(reference => reference.NodeId));
    }

    [Test]
    public async Task PagedPartialBrowsePreservesReferencesAndReportsIncompleteness()
    {
        await ResetAsync().ConfigureAwait(false);
        await SetAvailabilityAsync(true, false, true).ConfigureAwait(false);

        var references = new List<ReferenceDescription>();
        BrowseResult page = await BrowseAsync(LocalId("MergedData"), 1).ConfigureAwait(false);
        for (int attempt = 0; attempt < 8; attempt++)
        {
            references.AddRange(page.References);
            if (page.ContinuationPoint is not { Length: > 0 })
            {
                break;
            }

            page.StatusCode.Should().Be(StatusCodes.Good);
            page = await BrowseNextAsync(page.ContinuationPoint).ConfigureAwait(false);
        }

        page.ContinuationPoint.Should().BeNullOrEmpty();
        page.StatusCode.Should().Be(StatusCodes.UncertainNotAllNodesAvailable);
        references.Select(reference => reference.NodeId).Should().BeEquivalentTo(new[]
        {
            new ExpandedNodeId(SourceId(1, "Device")), new ExpandedNodeId(SourceId(3, "Device")),
        });
    }

    [Test]
    public async Task UnavailableSourceDoesNotBreakLocalDiagnosticsOrHealthyOperations()
    {
        await ResetAsync().ConfigureAwait(false);
        await SetAvailabilityAsync(true, false, true).ConfigureAwait(false);

        BrowseResponse response = await Session.BrowseAsync(null, null, 0,
            [
                Description(LocalId("Subsystem2.Data")),
                Description(LocalId("Sources")),
                Description(LocalId("Subsystem1.Data")),
            ], CancellationToken.None).ConfigureAwait(false);
        response.ResponseHeader.ServiceResult.Should().Be(StatusCodes.Good);
        response.Results.Select(result => result.StatusCode).Should().Equal(
            new StatusCode(StatusCodes.BadCommunicationError), StatusCodes.Good, StatusCodes.Good);
        response.Results[1].References.Should().HaveCount(3);
        response.Results[2].References.Should().ContainSingle();

        ReadResponse read = await Session.ReadAsync(null, 0, TimestampsToReturn.Both,
            [
                new ReadValueId { NodeId = SourceId(2, "Device.Temperature"), AttributeId = Attributes.DataType },
                new ReadValueId { NodeId = SourceId(1, "Device.Temperature"), AttributeId = Attributes.Value },
                new ReadValueId { NodeId = LocalId("Subsystem2.ConnectionStatus"), AttributeId = Attributes.Value },
            ], CancellationToken.None).ConfigureAwait(false);
        read.Results[0].StatusCode.Should().Be(StatusCodes.BadNoCommunication);
        read.Results[1].StatusCode.Should().Be(StatusCodes.Good);
        read.Results[2].StatusCode.Should().Be(StatusCodes.Good);
        read.Results[2].Value.Should().Be(new StatusCode(StatusCodes.BadNoCommunication));

        (await WriteValueAsync(SourceId(2, "Device.Temperature"), 42.0).ConfigureAwait(false))
            .Should().Be(StatusCodes.BadNoCommunication);
        await SetAvailabilityAsync(true, true, true).ConfigureAwait(false);
        (await WriteValueAsync(SourceId(2, "Device.Temperature"), 42.0).ConfigureAwait(false))
            .Should().Be(StatusCodes.Good);
        (await ReadValueAsync<double>(SourceId(2, "Device.Temperature")).ConfigureAwait(false)).Should().Be(42.0);
    }

    [Test]
    public async Task SetAvailabilityControlsAllThreeSubsystems()
    {
        await ResetAsync().ConfigureAwait(false);
        await SetAvailabilityAsync(false, true, false).ConfigureAwait(false);
        BrowseResult onlySecond = await BrowseAsync(LocalId("MergedData"), 0).ConfigureAwait(false);
        onlySecond.StatusCode.Should().Be(StatusCodes.UncertainNotAllNodesAvailable);
        onlySecond.References.Should().ContainSingle()
            .Which.NodeId.Should().Be(new ExpandedNodeId(SourceId(2, "Device")));

        await SetAvailabilityAsync(true, false, true).ConfigureAwait(false);
        BrowseResult firstAndThird = await BrowseAsync(LocalId("MergedData"), 0).ConfigureAwait(false);
        firstAndThird.StatusCode.Should().Be(StatusCodes.UncertainNotAllNodesAvailable);
        firstAndThird.References.Select(reference => reference.NodeId).Should().BeEquivalentTo(new[]
        {
            new ExpandedNodeId(SourceId(1, "Device")), new ExpandedNodeId(SourceId(3, "Device")),
        });
    }

    [Test]
    public async Task MergedBrowseDoesNotWarnForReferencesThatDoNotDependOnSources()
    {
        await ResetAsync().ConfigureAwait(false);
        await SetAvailabilityAsync(true, false, true).ConfigureAwait(false);
        BrowseDescription inverse = Description(LocalId("MergedData"));
        inverse.BrowseDirection = BrowseDirection.Inverse;
        BrowseDescription type = Description(LocalId("MergedData"));
        type.ReferenceTypeId = ReferenceTypeIds.HasTypeDefinition;
        BrowseDescription variables = Description(LocalId("MergedData"));
        variables.NodeClassMask = (uint)NodeClass.Variable;

        BrowseResponse response = await Session.BrowseAsync(null, null, 0,
            [inverse, type, variables], CancellationToken.None).ConfigureAwait(false);

        response.Results.Should().OnlyContain(result => result.StatusCode == StatusCodes.Good);
        response.Results[0].References.Should().ContainSingle().Which.NodeId
            .Should().Be(new ExpandedNodeId(LocalId("AggregationSimulation")));
        response.Results[1].References.Should().ContainSingle().Which.NodeId
            .Should().Be(new ExpandedNodeId(ObjectTypeIds.FolderType));
        response.Results[2].References.Should().BeEmpty();
    }

    [Test]
    public async Task AvailabilityChangeInvalidatesOnlyAffectedContinuationPoints()
    {
        await ResetAsync().ConfigureAwait(false);
        BrowseResult merged = await BrowseAsync(LocalId("MergedData"), 1).ConfigureAwait(false);
        BrowseResult healthy = await BrowseAsync(SourceId(1, "Device"), 1).ConfigureAwait(false);
        merged.ContinuationPoint.Should().NotBeNullOrEmpty();
        healthy.ContinuationPoint.Should().NotBeNullOrEmpty();

        await SetAvailabilityAsync(true, false, true).ConfigureAwait(false);

        (await BrowseNextAsync(merged.ContinuationPoint).ConfigureAwait(false)).StatusCode
            .Should().Be(StatusCodes.BadContinuationPointInvalid);
        BrowseResult continued = await BrowseNextAsync(healthy.ContinuationPoint).ConfigureAwait(false);
        continued.StatusCode.Should().Be(StatusCodes.Good);
        if (continued.ContinuationPoint is { Length: > 0 })
        {
            await Session.BrowseNextAsync(null, true, [continued.ContinuationPoint], CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    [Test]
    public async Task BrowsePathsRespectSourceAvailability()
    {
        await ResetAsync().ConfigureAwait(false);
        ushort index = SourceId(2, "Device").NamespaceIndex;
        var path = new BrowsePath {
            StartingNode = SourceId(2, "Device"),
            RelativePath = RelativePath.Parse($"/{index}:Temperature", Session.TypeTree),
        };
        await SetAvailabilityAsync(true, false, true).ConfigureAwait(false);
        var unavailable = await Session.TranslateBrowsePathsToNodeIdsAsync(null, [path], CancellationToken.None)
            .ConfigureAwait(false);
        unavailable.Results[0].StatusCode.Should().Be(StatusCodes.BadNoMatch);
        unavailable.Results[0].Targets.Should().BeNullOrEmpty();

        await SetAvailabilityAsync(true, true, true).ConfigureAwait(false);
        var available = await Session.TranslateBrowsePathsToNodeIdsAsync(null, [path], CancellationToken.None)
            .ConfigureAwait(false);
        available.Results[0].StatusCode.Should().Be(StatusCodes.Good);
        available.Results[0].Targets.Should().ContainSingle().Which.TargetId
            .Should().Be(new ExpandedNodeId(SourceId(2, "Device.Temperature")));
    }

    [Test]
    public async Task SourceSubscriptionReportsOutageAndRecoveryWithoutModelChanges()
    {
        await ResetAsync().ConfigureAwait(false);
        double initial = await ReadValueAsync<double>(SourceId(3, "Device.Temperature")).ConfigureAwait(false);
        var unavailable = new TaskCompletionSource<DataValue>(TaskCreationOptions.RunContinuationsAsynchronously);
        var recovered = new TaskCompletionSource<DataValue>(TaskCreationOptions.RunContinuationsAsynchronously);
        var modelChanged = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = new Subscription(Session.DefaultSubscription) { PublishingInterval = 100 };
        Session.AddSubscription(subscription);
        await subscription.CreateAsync().ConfigureAwait(false);
        try
        {
            var valueItem = new MonitoredItem(subscription.DefaultItem) {
                StartNodeId = SourceId(3, "Device.Temperature"),
                AttributeId = Attributes.Value,
                SamplingInterval = 100,
                QueueSize = 10,
            };
            valueItem.Notification += (item, _) => {
                foreach (DataValue value in item.DequeueValues())
                {
                    if (value.StatusCode == StatusCodes.BadNoCommunication)
                    {
                        unavailable.TrySetResult(value);
                    }
                    else if (StatusCode.IsGood(value.StatusCode) && unavailable.Task.IsCompleted)
                    {
                        recovered.TrySetResult(value);
                    }
                }
            };
            var filter = new EventFilter();
            filter.SelectClauses.Add(new SimpleAttributeOperand {
                TypeDefinitionId = ObjectTypeIds.BaseEventType,
                BrowsePath = [new QualifiedName(BrowseNames.EventType)],
                AttributeId = Attributes.Value,
            });
            filter.WhereClause.Push(FilterOperator.OfType, ObjectTypeIds.BaseModelChangeEventType);
            var eventItem = new MonitoredItem(subscription.DefaultItem) {
                StartNodeId = Server,
                AttributeId = Attributes.EventNotifier,
                Filter = filter,
            };
            eventItem.Notification += (_, _) => modelChanged.TrySetResult(true);
            subscription.AddItems([valueItem, eventItem]);
            await subscription.ApplyChangesAsync().ConfigureAwait(false);

            await SetAvailabilityAsync(true, true, false).ConfigureAwait(false);
            DataValue bad = await unavailable.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            bad.Value.Should().BeNull();
            FireTimersWithPeriod(TimeSpan.FromSeconds(1), 1);
            await SetAvailabilityAsync(true, true, true).ConfigureAwait(false);
            DataValue good = await recovered.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            good.Value.Should().NotBe(initial, "the source continues simulating while its connection is unavailable");
            await Task.Delay(300).ConfigureAwait(false);
            modelChanged.Task.IsCompleted.Should().BeFalse("source recovery does not change the source model");
        }
        finally
        {
            await subscription.DeleteAsync(true).ConfigureAwait(false);
            await Session.RemoveSubscriptionAsync(subscription).ConfigureAwait(false);
        }
    }

    private NodeId LocalId(string identifier) => NodeId.Create(identifier, AggregationNamespace, Session.NamespaceUris);

    private NodeId SourceId(int sourceId, string identifier)
        => NodeId.Create(identifier, $"{AggregationNamespace}/Subsystem{sourceId}", Session.NamespaceUris);

    private async Task<BrowseResult> BrowseAsync(NodeId nodeId, uint pageSize)
    {
        BrowseResponse response = await Session.BrowseAsync(
            null, null, pageSize, [Description(nodeId)], CancellationToken.None).ConfigureAwait(false);
        response.ResponseHeader.ServiceResult.Should().Be(StatusCodes.Good);
        return response.Results.Should().ContainSingle().Subject;
    }

    [TestFixture]
    public class AggregationSimulationDisabledTests : SimulatorTestsBase
    {
        [Test]
        public async Task NormalPlcDoesNotExposeAggregationControls()
        {
            BrowseResponse response = await Session.BrowseAsync(null, null, 0,
                [
                    new BrowseDescription
                    {
                        NodeId = ObjectsFolder,
                        BrowseDirection = BrowseDirection.Forward,
                        ReferenceTypeId = ReferenceTypeIds.Organizes,
                        ResultMask = (uint)BrowseResultMask.BrowseName,
                    },
                ], CancellationToken.None).ConfigureAwait(false);
            response.Results[0].References.Should().NotContain(reference =>
                reference.BrowseName.Name == "Aggregation");
        }
    }

    private async Task<BrowseResult> BrowseNextAsync(byte[] continuationPoint)
    {
        BrowseNextResponse response = await Session.BrowseNextAsync(
            null, false, [continuationPoint], CancellationToken.None).ConfigureAwait(false);
        response.ResponseHeader.ServiceResult.Should().Be(StatusCodes.Good);
        return response.Results.Should().ContainSingle().Subject;
    }

    private static BrowseDescription Description(NodeId nodeId) => new() {
        NodeId = nodeId,
        BrowseDirection = BrowseDirection.Forward,
        ReferenceTypeId = ReferenceTypeIds.HierarchicalReferences,
        IncludeSubtypes = true,
        ResultMask = (uint)BrowseResultMask.All,
    };

    private async Task SetAvailabilityAsync(bool subsystem1, bool subsystem2, bool subsystem3)
    {
        CallMethodResult result = await CallAsync("SetAvailability",
            [new Variant(subsystem1), new Variant(subsystem2), new Variant(subsystem3)]).ConfigureAwait(false);
        result.StatusCode.Should().Be(StatusCodes.Good);
    }

    private async Task ResetAsync()
    {
        (await CallAsync("Reset", []).ConfigureAwait(false)).StatusCode.Should().Be(StatusCodes.Good);
    }

    private async Task<CallMethodResult> CallAsync(string methodName, VariantCollection arguments)
    {
        CallResponse response = await Session.CallAsync(null,
            [
                new CallMethodRequest
                {
                    ObjectId = LocalId("AggregationSimulation"),
                    MethodId = LocalId(methodName),
                    InputArguments = arguments,
                },
            ], CancellationToken.None).ConfigureAwait(false);
        return response.Results.Should().ContainSingle().Subject;
    }
}
