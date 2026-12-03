namespace OpcPlc.Tests;

using FluentAssertions;
using FluentAssertions.Execution;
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
        ReferenceDescription root = result.References.ToArray().Should().ContainSingle(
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
        initial.References.ToArray().Should().HaveCount(3);
        initial.References.ToArray().Select(reference => reference.BrowseName.Name).Should().OnlyContain(name => name == "Device");
        initial.References.ToArray().Select(reference => reference.NodeId.NamespaceIndex).Distinct().Should().HaveCount(3);

        await SetAvailabilityAsync(true, false, false).ConfigureAwait(false);
        BrowseResult partial = await BrowseAsync(LocalId("MergedData"), 0).ConfigureAwait(false);
        partial.StatusCode.Should().Be(StatusCodes.UncertainNotAllNodesAvailable);
        partial.References.ToArray().Should().ContainSingle()
            .Which.NodeId.Should().Be(new ExpandedNodeId(SourceId(1, "Device")));

        await SetAvailabilityAsync(false, false, false).ConfigureAwait(false);
        BrowseResult empty = await BrowseAsync(LocalId("MergedData"), 0).ConfigureAwait(false);
        empty.StatusCode.Should().Be(StatusCodes.UncertainNotAllNodesAvailable);
        empty.References.ToArray().Should().BeEmpty();

        await ResetAsync().ConfigureAwait(false);
        BrowseResult recovered = await BrowseAsync(LocalId("MergedData"), 0).ConfigureAwait(false);
        recovered.StatusCode.Should().Be(StatusCodes.Good);
        recovered.References.ToArray().Select(reference => reference.NodeId)
            .Should().BeEquivalentTo(initial.References.ToArray().Select(reference => reference.NodeId));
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
            references.AddRange(page.References.ToArray());
            if (page.ContinuationPoint.IsEmpty)
            {
                break;
            }

            page.StatusCode.Should().Be(StatusCodes.Good);
            page = await BrowseNextAsync(page.ContinuationPoint).ConfigureAwait(false);
        }

        page.ContinuationPoint.IsEmpty.Should().BeTrue();
        page.StatusCode.Should().Be(StatusCodes.UncertainNotAllNodesAvailable);
        references.Select(reference => reference.NodeId).Should().BeEquivalentTo(new[]
        {
            new ExpandedNodeId(SourceId(1, "Device")), new ExpandedNodeId(SourceId(3, "Device")),
        });
    }

    [TestCase(0u)]
    [TestCase(1u)]
    public async Task PartialBrowseHonorsMetadataAndFiltersOnEveryPage(uint pageSize)
    {
        await ResetAsync().ConfigureAwait(false);
        await SetAvailabilityAsync(true, false, true).ConfigureAwait(false);
        ExpandedNodeId[] devices = [new(SourceId(1, "Device")), new(SourceId(3, "Device"))];
        ExpandedNodeId folderType = new(ObjectTypeIds.FolderType);
        BrowseDescription all = Description(LocalId("MergedData"));
        all.ReferenceTypeId = NodeId.Null;
        BrowseDescription objects = Description(LocalId("MergedData"));
        objects.ReferenceTypeId = NodeId.Null;
        objects.NodeClassMask = (uint)(NodeClass.Object | NodeClass.Variable);
        BrowseDescription names = Description(LocalId("MergedData"));
        names.ReferenceTypeId = NodeId.Null;
        names.ResultMask = (uint)BrowseResultMask.BrowseName;
        BrowseDescription ids = Description(LocalId("MergedData"));
        ids.ReferenceTypeId = NodeId.Null;
        ids.ResultMask = 0;

        using var assertions = new AssertionScope();
        foreach (BrowseDescription description in new[] { all, objects, names, ids })
        {
            BrowseResult first = await BrowseAsync(description, pageSize).ConfigureAwait(false);
            List<ReferenceDescription> references = await ReadPagesAsync(
                first, pageSize, StatusCodes.UncertainNotAllNodesAvailable).ConfigureAwait(false);
            references.Select(reference => reference.NodeId).Should().BeEquivalentTo(
                description == objects ? devices : devices.Append(folderType));
            foreach (ReferenceDescription reference in references)
            {
                bool isType = reference.NodeId == folderType;
                if (description != ids)
                {
                    reference.BrowseName.Should().Be(isType
                        ? new QualifiedName("FolderType")
                        : new QualifiedName("Device", reference.NodeId.NamespaceIndex));
                }

                if (description == names || description == ids)
                {
                    reference.DisplayName.IsNullOrEmpty.Should().BeTrue();
                    reference.NodeClass.Should().Be(NodeClass.Unspecified);
                    reference.TypeDefinition.IsNull.Should().BeTrue();
                    reference.ReferenceTypeId.IsNull.Should().BeTrue();
                }
                else
                {
                    reference.NodeClass.Should().Be(isType ? NodeClass.ObjectType : NodeClass.Object);
                    reference.DisplayName.Text.Should().Be(isType ? "FolderType"
                        : $"Subsystem {(reference.NodeId == devices[0] ? 1 : 3)} device");
                    if (isType)
                    {
                        reference.TypeDefinition.IsNull.Should().BeTrue();
                    }
                    else
                    {
                        reference.TypeDefinition.Should().Be(new ExpandedNodeId(
                            new NodeId("DeviceType", reference.NodeId.NamespaceIndex)));
                    }
                }
            }
        }
    }

    [Test]
    public async Task PartialBrowseEndingAtPageLimitRetainsAllReferences()
    {
        await SetAvailabilityAsync(true, false, true).ConfigureAwait(false);

        BrowseResult page = await BrowseAsync(LocalId("MergedData"), 2).ConfigureAwait(false);

        page.StatusCode.Should().Be(StatusCodes.UncertainNotAllNodesAvailable);
        page.ContinuationPoint.IsEmpty.Should().BeTrue();
        page.References.ToArray().Select(reference => reference.NodeId).Should().BeEquivalentTo(
            [new ExpandedNodeId(SourceId(1, "Device")), new ExpandedNodeId(SourceId(3, "Device"))]);
    }

    [Test]
    public async Task MixedBrowseBatchesKeepEachOperationsReferencesAndStatus()
    {
        await SetAvailabilityAsync(true, false, true).ConfigureAwait(false);
        BrowseResponse response = await Session.BrowseAsync(null, null, 1,
            [
                Description(SourceId(1, "Missing")),
                Description(LocalId("MergedData")),
                Description(LocalId("Sources")),
                Description(LocalId("MergedData")),
            ], CancellationToken.None).ConfigureAwait(false);
        response.ResponseHeader.ServiceResult.Should().Be(StatusCodes.Good);
        BrowseResult[] pages = response.Results.ToArray();
        pages[0].StatusCode.Should().Be(StatusCodes.BadNodeIdUnknown);
        var references = pages.Select(page => page.References.ToList()).ToArray();

        for (int attempt = 0; attempt < 8; attempt++)
        {
            int[] pending = Enumerable.Range(1, 3).Where(index => !pages[index].ContinuationPoint.IsEmpty)
                .Reverse().ToArray();
            if (pending.Length == 0)
            {
                break;
            }

            pending.Should().OnlyContain(index => pages[index].StatusCode == StatusCodes.Good);
            BrowseNextResponse next = await Session.BrowseNextAsync(null, false,
                new[] { (ByteString)new byte[] { 1, 2, 3 } }
                    .Concat(pending.Select(index => pages[index].ContinuationPoint)).ToArrayOf(),
                CancellationToken.None).ConfigureAwait(false);
            next.ResponseHeader.ServiceResult.Should().Be(StatusCodes.Good);
            next.Results[0].StatusCode.Should().Be(StatusCodes.BadContinuationPointInvalid);
            next.Results[0].References.Count.Should().Be(0);
            for (int index = 0; index < pending.Length; index++)
            {
                int operation = pending[index];
                pages[operation] = next.Results[index + 1];
                references[operation].AddRange(pages[operation].References.ToArray());
            }
        }

        pages.Should().OnlyContain(page => page.ContinuationPoint.IsEmpty);
        pages.Select(page => page.StatusCode).Should().Equal(StatusCodes.BadNodeIdUnknown,
            StatusCodes.UncertainNotAllNodesAvailable, StatusCodes.Good, StatusCodes.UncertainNotAllNodesAvailable);
        foreach (int operation in new[] { 1, 3 })
        {
            references[operation].Select(reference => reference.NodeId).Should().BeEquivalentTo(
                [new ExpandedNodeId(SourceId(1, "Device")), new ExpandedNodeId(SourceId(3, "Device"))]);
        }

        references[2].Select(reference => reference.NodeId).Should().BeEquivalentTo(
            Enumerable.Range(1, 3).Select(index => new ExpandedNodeId(LocalId($"Subsystem{index}"))));
    }

    [Test]
    public async Task ReleasingPartialBrowseContinuationDoesNotReportIncompleteness()
    {
        await SetAvailabilityAsync(true, false, true).ConfigureAwait(false);
        BrowseResult page = await BrowseAsync(LocalId("MergedData"), 1).ConfigureAwait(false);
        page.StatusCode.Should().Be(StatusCodes.Good);
        page.ContinuationPoint.IsEmpty.Should().BeFalse();

        BrowseNextResponse released = await Session.BrowseNextAsync(
            null, true, [page.ContinuationPoint], CancellationToken.None).ConfigureAwait(false);

        released.ResponseHeader.ServiceResult.Should().Be(StatusCodes.Good);
        released.Results[0].StatusCode.Should().Be(StatusCodes.Good);
        released.Results[0].References.Count.Should().Be(0);
        released.Results[0].ContinuationPoint.IsEmpty.Should().BeTrue();
        (await BrowseNextAsync(page.ContinuationPoint).ConfigureAwait(false)).StatusCode
            .Should().Be(StatusCodes.BadContinuationPointInvalid);
    }

    [Test]
    public async Task UnavailableSourceMetadataReadsMatchAnInitialMonitoredSample()
    {
        await ResetAsync().ConfigureAwait(false);
        await SetAvailabilityAsync(true, false, true).ConfigureAwait(false);
        NodeId temperature = SourceId(2, "Device.Temperature");
        DataValue cached = await ReadDataValueAsync(temperature).ConfigureAwait(false);
        FireTimersWithPeriod(TimeSpan.FromSeconds(1), 2);
        var sample = new TaskCompletionSource<DataValue>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sourceSample = new TaskCompletionSource<DataValue>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = new Subscription(PlcServer.CurrentInstance.Telemetry) {
            PublishingInterval = 100,
            PublishingEnabled = true,
        };
        Session.AddSubscription(subscription);
        await subscription.CreateAsync().ConfigureAwait(false);
        try
        {
            var item = new MonitoredItem(subscription.DefaultItem) {
                StartNodeId = temperature,
                AttributeId = Attributes.DataType,
                SamplingInterval = 100,
            };
            item.Notification += (monitored, _) => {
                foreach (DataValue value in monitored.DequeueValues())
                {
                    sample.TrySetResult(value);
                }
            };
            var sourceItem = new MonitoredItem(subscription.DefaultItem) {
                StartNodeId = temperature,
                AttributeId = Attributes.Value,
                SamplingInterval = 100,
            };
            sourceItem.Notification += (monitored, _) => {
                foreach (DataValue value in monitored.DequeueValues())
                {
                    sourceSample.TrySetResult(value);
                }
            };
            subscription.AddItems([item, sourceItem]);
            await subscription.ApplyChangesAsync().ConfigureAwait(false);
            DataValue initial = await sample.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            initial.StatusCode.Should().Be(StatusCodes.Good);
            initial.WrappedValue.GetNodeId().Should().Be(DataTypeIds.Double);
            DataValue initialSource = await sourceSample.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            initialSource.StatusCode.Should().Be(StatusCodes.UncertainNoCommunicationLastUsableValue);
            initialSource.WrappedValue.Should().Be(cached.WrappedValue);
            initialSource.SourceTimestamp.Should().Be(cached.SourceTimestamp);

            using var assertions = new AssertionScope();
            foreach (double maxAge in new double[] { 0, int.MaxValue })
            {
                ReadResponse response = await Session.ReadAsync(null, maxAge, TimestampsToReturn.Both,
                    [new ReadValueId { NodeId = temperature, AttributeId = Attributes.DataType }],
                    CancellationToken.None).ConfigureAwait(false);
                response.ResponseHeader.ServiceResult.Should().Be(StatusCodes.Good);
                response.Results[0].StatusCode.Should().Be(StatusCodes.Good, "registered metadata remains available");
                response.Results[0].WrappedValue.Should().Be(initial.WrappedValue);
                response.Results[0].SourceTimestamp.Should().Be(DateTimeUtc.MinValue);
            }
        }
        finally
        {
            await subscription.DeleteAsync(true).ConfigureAwait(false);
            await Session.RemoveSubscriptionAsync(subscription).ConfigureAwait(false);
        }
    }

    [Test]
    public async Task UnavailableSourcePreservesNodeAttributeAndWriteValidation()
    {
        await ResetAsync().ConfigureAwait(false);
        NodeId staticValue = SourceId(2, "Device.StaticValue");
        double initial = await ReadValueAsync<double>(staticValue).ConfigureAwait(false);
        await SetAvailabilityAsync(true, false, true).ConfigureAwait(false);
        NodeId missing = SourceId(2, "Missing");
        ReadResponse read = await Session.ReadAsync(null, 0, TimestampsToReturn.Both,
            [
                new ReadValueId { NodeId = missing, AttributeId = Attributes.Value },
                new ReadValueId { NodeId = SourceId(2, "Device"), AttributeId = Attributes.DataType },
            ], CancellationToken.None).ConfigureAwait(false);
        WriteResponse write = await Session.WriteAsync(null,
            [
                new WriteValue { NodeId = missing, AttributeId = Attributes.Value, Value = new DataValue(1.0) },
                new WriteValue { NodeId = staticValue,
                    AttributeId = Attributes.Value, Value = new DataValue("wrong type") },
                new WriteValue { NodeId = SourceId(2, "Device.Temperature.Unit"),
                    AttributeId = Attributes.Value, Value = new DataValue("K") },
                new WriteValue { NodeId = staticValue, AttributeId = Attributes.DisplayName,
                    Value = new DataValue(new LocalizedText("changed")) },
                new WriteValue { NodeId = staticValue,
                    AttributeId = Attributes.Value, Value = new DataValue(initial + 1.0) },
            ], CancellationToken.None).ConfigureAwait(false);
        using (new AssertionScope())
        {
            read.ResponseHeader.ServiceResult.Should().Be(StatusCodes.Good);
            read.Results[0].StatusCode.Should().Be(StatusCodes.BadNodeIdUnknown);
            read.Results[1].StatusCode.Should().Be(StatusCodes.BadAttributeIdInvalid);
            write.ResponseHeader.ServiceResult.Should().Be(StatusCodes.Good);
            write.Results.ToArray().Should().Equal(new StatusCode[] {
                StatusCodes.BadNodeIdUnknown, StatusCodes.BadTypeMismatch, StatusCodes.BadNotWritable,
                StatusCodes.BadNotWritable, StatusCodes.BadNoCommunication,
            });
        }

        await ResetAsync().ConfigureAwait(false);
        (await ReadValueAsync<double>(staticValue).ConfigureAwait(false)).Should().Be(initial);
        (await WriteValueAsync(staticValue, 123.5).ConfigureAwait(false)).Should().Be(StatusCodes.Good);
        (await ReadValueAsync<double>(staticValue).ConfigureAwait(false)).Should().Be(123.5);
    }

    [Test]
    public async Task UnavailableSourceValuesKeepLastGoodDataAndTimestampsThroughHiddenTicks()
    {
        await ResetAsync().ConfigureAwait(false);
        NodeId staticValue = SourceId(2, "Device.StaticValue");
        (await WriteValueAsync(staticValue, 321.5).ConfigureAwait(false)).Should().Be(StatusCodes.Good);
        FireTimersWithPeriod(TimeSpan.FromSeconds(1), 1);
        var requests = new[] { "Device.Temperature", "Device.Pressure", "Device.Running",
            "Device.StaticValue", "Device.Temperature.Unit" }.Select(identifier => new ReadValueId {
                NodeId = SourceId(2, identifier),
                AttributeId = Attributes.Value,
            }).ToList();
        requests.Add(new ReadValueId {
            NodeId = SourceId(2, "Device.Temperature.Unit"),
            AttributeId = Attributes.Value,
            IndexRange = "0:2",
        });
        requests.Add(new ReadValueId {
            NodeId = SourceId(2, "Device.Temperature"),
            AttributeId = Attributes.Value,
            IndexRange = "0",
        });
        ReadResponse healthy = await Session.ReadAsync(
            null, 0, TimestampsToReturn.Both, requests, CancellationToken.None).ConfigureAwait(false);
        healthy.Results.ToArray().Take(6).Should().OnlyContain(value => value.StatusCode == StatusCodes.Good);
        healthy.Results[5].WrappedValue.GetString().Should().Be("deg");
        healthy.Results[6].StatusCode.Should().Be(StatusCodes.BadIndexRangeNoData);
        await SetAvailabilityAsync(true, false, true).ConfigureAwait(false);

        using (new AssertionScope())
        {
            foreach (double maxAge in new double[] { 0, int.MaxValue })
            {
                FireTimersWithPeriod(TimeSpan.FromSeconds(1), 3);
                ReadResponse unavailable = await Session.ReadAsync(
                    null, maxAge, TimestampsToReturn.Both, requests, CancellationToken.None).ConfigureAwait(false);
                unavailable.ResponseHeader.ServiceResult.Should().Be(StatusCodes.Good);
                for (int index = 0; index < 6; index++)
                {
                    DataValue value = unavailable.Results[index];
                    value.StatusCode.Should().Be(StatusCodes.UncertainNoCommunicationLastUsableValue);
                    value.WrappedValue.Should().Be(healthy.Results[index].WrappedValue);
                    value.SourceTimestamp.Should().Be(healthy.Results[index].SourceTimestamp);
                    value.SourceTimestamp.Should().NotBe(DateTimeUtc.MinValue);
                    (value.ServerTimestamp >= healthy.Results[index].ServerTimestamp).Should().BeTrue();
                }

                unavailable.Results[6].StatusCode.Should().Be(StatusCodes.BadIndexRangeNoData);
            }
        }

        await ResetAsync().ConfigureAwait(false);
        ReadResponse recovered = await Session.ReadAsync(
            null, 0, TimestampsToReturn.Both, requests, CancellationToken.None).ConfigureAwait(false);
        recovered.Results.ToArray().Take(6).Should().OnlyContain(value => value.StatusCode == StatusCodes.Good);
        recovered.Results[0].WrappedValue.Should().NotBe(healthy.Results[0].WrappedValue);
        (recovered.Results[0].SourceTimestamp > healthy.Results[0].SourceTimestamp).Should().BeTrue();
        recovered.Results[3].WrappedValue.GetDouble().Should().Be(321.5);
        recovered.Results[4].WrappedValue.GetString().Should().Be("degC");
    }

    [Test]
    public async Task OutageDuringTickRetainsValueWithItsOwnTimestamp()
    {
        await ResetAsync().ConfigureAwait(false);
        NodeId temperature = SourceId(2, "Device.Temperature");
        DataValue before = await ReadDataValueAsync(temperature).ConfigureAwait(false);
        var owner = await PlcServer.CurrentInstance.NodeManager.GetManagerHandleAsync(
            temperature, CancellationToken.None).ConfigureAwait(false);
        var node = (BaseVariableState)((Opc.Ua.Server.NodeHandle)owner.handle).Node;
        using var valueWritten = new SemaphoreSlim(0);
        using var release = new ManualResetEventSlim();
        int tickThread = 0;
        int blocked = 0;
        ClockRead = () => {
            if (Environment.CurrentManagedThreadId == tickThread && node.Value != before.WrappedValue &&
                Interlocked.Exchange(ref blocked, 1) == 0)
            {
                valueWritten.Release();
                release.Wait(TimeSpan.FromSeconds(30));
            }
        };
        Task tick = Task.Factory.StartNew(() => {
            tickThread = Environment.CurrentManagedThreadId;
            FireTimersWithPeriod(TimeSpan.FromSeconds(1), 1);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Task outage = Task.CompletedTask;
        try
        {
            (await valueWritten.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false)).Should().BeTrue();
            outage = SetAvailabilityAsync(true, false, true);
            await Task.WhenAny(outage, Task.Delay(500)).ConfigureAwait(false);
        }
        finally
        {
            ClockRead = null;
            release.Set();
        }

        await Task.WhenAll(tick, outage).ConfigureAwait(false);
        DataValue retained = await ReadDataValueAsync(temperature).ConfigureAwait(false);
        await ResetAsync().ConfigureAwait(false);
        DataValue after = await ReadDataValueAsync(temperature).ConfigureAwait(false);
        retained.StatusCode.Should().Be(StatusCodes.UncertainNoCommunicationLastUsableValue);
        (retained.WrappedValue, retained.SourceTimestamp).Should().BeOneOf(
            [(before.WrappedValue, before.SourceTimestamp), (after.WrappedValue, after.SourceTimestamp)],
            "a retained value keeps the source timestamp of its own sample");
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
        response.Results.ToArray().Select(result => result.StatusCode).Should().Equal(
            StatusCodes.BadCommunicationError, StatusCodes.Good, StatusCodes.Good);
        response.Results[1].References.ToArray().Should().HaveCount(3);
        response.Results[2].References.ToArray().Should().ContainSingle();

        ReadResponse read = await Session.ReadAsync(null, 0, TimestampsToReturn.Both,
            [
                new ReadValueId { NodeId = SourceId(2, "Device.Temperature"), AttributeId = Attributes.DataType },
                new ReadValueId { NodeId = SourceId(1, "Device.Temperature"), AttributeId = Attributes.Value },
                new ReadValueId { NodeId = LocalId("Subsystem2.ConnectionStatus"), AttributeId = Attributes.Value },
            ], CancellationToken.None).ConfigureAwait(false);
        read.Results[0].StatusCode.Should().Be(StatusCodes.Good);
        read.Results[0].WrappedValue.GetNodeId().Should().Be(DataTypeIds.Double);
        read.Results[1].StatusCode.Should().Be(StatusCodes.Good);
        read.Results[2].StatusCode.Should().Be(StatusCodes.Good);
        read.Results[2].WrappedValue.GetStatusCode().Should().Be(StatusCodes.BadNoCommunication);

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
        onlySecond.References.ToArray().Should().ContainSingle()
            .Which.NodeId.Should().Be(new ExpandedNodeId(SourceId(2, "Device")));

        await SetAvailabilityAsync(true, false, true).ConfigureAwait(false);
        BrowseResult firstAndThird = await BrowseAsync(LocalId("MergedData"), 0).ConfigureAwait(false);
        firstAndThird.StatusCode.Should().Be(StatusCodes.UncertainNotAllNodesAvailable);
        firstAndThird.References.ToArray().Select(reference => reference.NodeId).Should().BeEquivalentTo(new[]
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

        response.Results.ToArray().Should().OnlyContain(result => result.StatusCode == StatusCodes.Good);
        response.Results[0].References.ToArray().Should().ContainSingle().Which.NodeId
            .Should().Be(new ExpandedNodeId(LocalId("AggregationSimulation")));
        response.Results[1].References.ToArray().Should().ContainSingle().Which.NodeId
            .Should().Be(new ExpandedNodeId(ObjectTypeIds.FolderType));
        response.Results[2].References.ToArray().Should().BeEmpty();
    }

    [Test]
    public async Task AvailabilityChangesPreserveExistingEnumerationSnapshots()
    {
        await ResetAsync().ConfigureAwait(false);
        List<ReferenceDescription> expectedMerged = (await BrowseAsync(LocalId("MergedData"), 0)
            .ConfigureAwait(false)).References.ToList();
        List<ReferenceDescription> expectedSource = (await BrowseAsync(SourceId(2, "Device"), 0)
            .ConfigureAwait(false)).References.ToList();
        BrowseResult merged = await BrowseAsync(LocalId("MergedData"), 1).ConfigureAwait(false);
        BrowseResult healthy = await BrowseAsync(SourceId(2, "Device"), 1).ConfigureAwait(false);
        merged.ContinuationPoint.IsEmpty.Should().BeFalse();
        healthy.ContinuationPoint.IsEmpty.Should().BeFalse();

        await SetAvailabilityAsync(true, false, true).ConfigureAwait(false);

        List<ReferenceDescription> originalMerged = await ReadPagesAsync(merged, 1, StatusCodes.Good)
            .ConfigureAwait(false);
        List<ReferenceDescription> originalSource = await ReadPagesAsync(healthy, 1, StatusCodes.Good)
            .ConfigureAwait(false);
        originalMerged.Select(reference => reference.NodeId).Should()
            .BeEquivalentTo(expectedMerged.Select(reference => reference.NodeId));
        originalSource.Select(reference => reference.NodeId).Should()
            .BeEquivalentTo(expectedSource.Select(reference => reference.NodeId));
        (await BrowseAsync(SourceId(2, "Device"), 0).ConfigureAwait(false)).StatusCode
            .Should().Be(StatusCodes.BadCommunicationError);

        BrowseResult partial = await BrowseAsync(LocalId("MergedData"), 1).ConfigureAwait(false);
        partial.ContinuationPoint.IsEmpty.Should().BeFalse();
        await ResetAsync().ConfigureAwait(false);
        List<ReferenceDescription> originalPartial = await ReadPagesAsync(
            partial, 1, StatusCodes.UncertainNotAllNodesAvailable).ConfigureAwait(false);
        originalPartial.Select(reference => reference.NodeId).Should().BeEquivalentTo(new[] {
            new ExpandedNodeId(SourceId(1, "Device")), new ExpandedNodeId(SourceId(3, "Device")),
        });
        BrowseResult current = await BrowseAsync(LocalId("MergedData"), 0).ConfigureAwait(false);
        current.StatusCode.Should().Be(StatusCodes.Good);
        current.References.ToArray().Select(reference => reference.NodeId).Should()
            .BeEquivalentTo(expectedMerged.Select(reference => reference.NodeId));
    }

    [Test]
    public async Task BrowsePathsResolveLocalRelationshipsAndFilterUnavailableMergedTargets()
    {
        await ResetAsync().ConfigureAwait(false);
        ushort index = SourceId(2, "Device").NamespaceIndex;
        var path = new BrowsePath {
            StartingNode = SourceId(2, "Device"),
            RelativePath = RelativePath.Parse($"/{index}:Temperature", Session.TypeTree),
        };
        await SetAvailabilityAsync(true, false, true).ConfigureAwait(false);
        var missing = new BrowsePath {
            StartingNode = SourceId(2, "Device"),
            RelativePath = RelativePath.Parse($"/{index}:Missing", Session.TypeTree),
        };
        var merged = new BrowsePath {
            StartingNode = LocalId("MergedData"),
            RelativePath = RelativePath.Parse($"/{index}:Device", Session.TypeTree),
        };
        var unavailable = await Session.TranslateBrowsePathsToNodeIdsAsync(
            null, [path, missing, merged], CancellationToken.None).ConfigureAwait(false);
        using (new AssertionScope())
        {
            unavailable.ResponseHeader.ServiceResult.Should().Be(StatusCodes.Good);
            unavailable.Results[0].StatusCode.Should().Be(StatusCodes.Good);
            unavailable.Results[0].Targets.ToArray().Should().ContainSingle().Which.TargetId
                .Should().Be(new ExpandedNodeId(SourceId(2, "Device.Temperature")));
            unavailable.Results.ToArray().Skip(1).Should().OnlyContain(result => result.StatusCode == StatusCodes.BadNoMatch);
            unavailable.Results.ToArray().Skip(1).Should().OnlyContain(result => result.Targets.Count == 0);
        }

        await SetAvailabilityAsync(true, true, true).ConfigureAwait(false);
        var available = await Session.TranslateBrowsePathsToNodeIdsAsync(null, [path, merged], CancellationToken.None)
            .ConfigureAwait(false);
        available.Results[0].StatusCode.Should().Be(StatusCodes.Good);
        available.Results[0].Targets.ToArray().Should().ContainSingle().Which.TargetId
            .Should().Be(new ExpandedNodeId(SourceId(2, "Device.Temperature")));
        available.Results[1].StatusCode.Should().Be(StatusCodes.Good);
        available.Results[1].Targets.ToArray().Should().ContainSingle().Which.TargetId
            .Should().Be(new ExpandedNodeId(SourceId(2, "Device")));
    }

    [Test]
    public async Task SourceSubscriptionReportsOutageAndRecoveryWithoutModelChanges()
    {
        await ResetAsync().ConfigureAwait(false);
        NodeId[] nodes = [SourceId(3, "Device.Temperature"), SourceId(3, "Device.StaticValue"),
            SourceId(3, "Device.Temperature.Unit")];
        var unavailable = nodes.ToDictionary(node => node,
            _ => new TaskCompletionSource<DataValue>(TaskCreationOptions.RunContinuationsAsynchronously));
        var recovered = nodes.ToDictionary(node => node,
            _ => new TaskCompletionSource<DataValue>(TaskCreationOptions.RunContinuationsAsynchronously));
        var modelChanged = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = new Subscription(PlcServer.CurrentInstance.Telemetry) {
            PublishingInterval = 100,
            PublishingEnabled = true,
        };
        Session.AddSubscription(subscription);
        await subscription.CreateAsync().ConfigureAwait(false);
        try
        {
            foreach (NodeId node in nodes)
            {
                var valueItem = new MonitoredItem(subscription.DefaultItem) {
                    StartNodeId = node,
                    AttributeId = Attributes.Value,
                    SamplingInterval = 100,
                    QueueSize = 10,
                };
                valueItem.Notification += (item, _) => {
                    foreach (DataValue value in item.DequeueValues())
                    {
                        if (!StatusCode.IsGood(value.StatusCode))
                        {
                            unavailable[node].TrySetResult(value);
                        }
                        else if (StatusCode.IsGood(value.StatusCode) && unavailable[node].Task.IsCompleted)
                        {
                            recovered[node].TrySetResult(value);
                        }
                    }
                };
                subscription.AddItem(valueItem);
            }
            var filter = new EventFilter();
            filter.SelectClauses = [new SimpleAttributeOperand {
                TypeDefinitionId = ObjectTypeIds.BaseEventType,
                BrowsePath = [new QualifiedName(BrowseNames.EventType)],
                AttributeId = Attributes.Value,
            }];
            filter.WhereClause.Push(FilterOperator.OfType, ObjectTypeIds.BaseModelChangeEventType);
            var eventItem = new MonitoredItem(subscription.DefaultItem) {
                StartNodeId = Server,
                AttributeId = Attributes.EventNotifier,
                Filter = filter,
            };
            eventItem.Notification += (_, _) => modelChanged.TrySetResult(true);
            subscription.AddItem(eventItem);
            await subscription.ApplyChangesAsync().ConfigureAwait(false);

            await SetAvailabilityAsync(true, true, false).ConfigureAwait(false);
            DataValue[] cached = await Task.WhenAll(nodes.Select(node => unavailable[node].Task))
                .WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            cached.Should().OnlyContain(
                value => value.StatusCode == StatusCodes.UncertainNoCommunicationLastUsableValue);
            cached.Should().OnlyContain(value => !value.WrappedValue.IsNull && value.SourceTimestamp != DateTimeUtc.MinValue);
            FireTimersWithPeriod(TimeSpan.FromSeconds(1), 1);
            for (int index = 0; index < nodes.Length; index++)
            {
                DataValue frozen = await ReadDataValueAsync(nodes[index]).ConfigureAwait(false);
                frozen.StatusCode.Should().Be(StatusCodes.UncertainNoCommunicationLastUsableValue);
                frozen.WrappedValue.Should().Be(cached[index].WrappedValue);
                frozen.SourceTimestamp.Should().Be(cached[index].SourceTimestamp);
            }

            await SetAvailabilityAsync(true, true, true).ConfigureAwait(false);
            DataValue[] good = await Task.WhenAll(nodes.Select(node => recovered[node].Task))
                .WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            good.Should().OnlyContain(value => value.StatusCode == StatusCodes.Good);
            good[0].WrappedValue.Should().NotBe(cached[0].WrappedValue, "the source continues simulating during the outage");
            good[1].WrappedValue.Should().Be(cached[1].WrappedValue);
            good[2].WrappedValue.GetString().Should().Be("degC");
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

    private Task<BrowseResult> BrowseAsync(NodeId nodeId, uint pageSize)
        => BrowseAsync(Description(nodeId), pageSize);

    private async Task<BrowseResult> BrowseAsync(BrowseDescription description, uint pageSize)
    {
        BrowseResponse response = await Session.BrowseAsync(
            null, null, pageSize, [description], CancellationToken.None).ConfigureAwait(false);
        response.ResponseHeader.ServiceResult.Should().Be(StatusCodes.Good);
        return response.Results.ToArray().Should().ContainSingle().Subject;
    }

    private async Task<List<ReferenceDescription>> ReadPagesAsync(
        BrowseResult page, uint pageSize, StatusCode terminalStatus)
    {
        var references = new List<ReferenceDescription>();
        for (int attempt = 0; attempt < 16; attempt++)
        {
            if (pageSize != 0)
            {
                page.References.Count.Should().BeLessThanOrEqualTo((int)pageSize);
            }

            references.AddRange(page.References.ToArray());
            if (page.ContinuationPoint.IsEmpty)
            {
                page.StatusCode.Should().Be(terminalStatus);
                return references;
            }

            page.StatusCode.Should().Be(StatusCodes.Good, "unfinished Browse results must remain Good");
            page = await BrowseNextAsync(page.ContinuationPoint).ConfigureAwait(false);
        }

        page.ContinuationPoint.IsEmpty.Should().BeTrue("the bounded fixture must finish enumerating");
        return references;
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
            response.Results[0].References.ToArray().Should().NotContain(reference =>
                reference.BrowseName.Name == "Aggregation");
        }
    }

    private async Task<BrowseResult> BrowseNextAsync(ByteString continuationPoint)
    {
        BrowseNextResponse response = await Session.BrowseNextAsync(
            null, false, [continuationPoint], CancellationToken.None).ConfigureAwait(false);
        response.ResponseHeader.ServiceResult.Should().Be(StatusCodes.Good);
        return response.Results.ToArray().Should().ContainSingle().Subject;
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

    private async Task<CallMethodResult> CallAsync(string methodName, ArrayOf<Variant> arguments)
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
        return response.Results.ToArray().Should().ContainSingle().Subject;
    }
}
