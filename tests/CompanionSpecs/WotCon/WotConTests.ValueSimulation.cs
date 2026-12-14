namespace OpcPlc.Tests.CompanionSpecs.WotCon;

using FluentAssertions;
using NUnit.Framework;
using Opc.Ua;
using System;
using System.Linq;
using System.Threading.Tasks;
using static System.TimeSpan;

/// <summary>
/// Tests for the per-tick value simulation of materialized WoT-Con property Variables: values
/// drift so OPC UA subscriptions observe changes, while Variables the Thing Description marks
/// non-observable or write-only stay untouched.
/// </summary>
public partial class WotConTests
{
    private const string SimulationTd = """
        {
          "@context": "https://www.w3.org/2022/wot/td/v1.1",
          "title": "SimulatedThing",
          "base": "opcplc-sim://simulated-thing.invalid/",
          "properties": {
            "temperature": { "type": "number", "forms": [{ "href": "temperature" }] },
            "counter":     { "type": "integer", "forms": [{ "href": "counter" }] },
            "running":     { "type": "boolean", "forms": [{ "href": "running" }] },
            "state":       { "type": "string", "forms": [{ "href": "state" }] },
            "samples":     { "type": "array", "items": { "type": "integer" }, "forms": [{ "href": "samples" }] },
            "static":      { "type": "number", "observable": false, "forms": [{ "href": "static" }] }
          }
        }
        """;

    [Test]
    public async Task SimulationTick_AdvancesMaterializedPropertyValues()
    {
        var (assetId, fileId) = await CreateAssetAndResolveFileAsync("SimAsset_" + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);
        await UploadAndFinalizeTdAsync(fileId, SimulationTd).ConfigureAwait(false);

        var nodeIds = await ResolveMaterializedPropertiesAsync(assetId).ConfigureAwait(false);

        // Compare two adjacent ticks rather than seed-vs-tick: the seed is the tick 0 value, and
        // e.g. the boolean toggle matches it again on every even tick this fixture happens to be at.
        FireTimersWithPeriod(FromSeconds(1), numberOfTimes: 1);

        var before = await ReadPropertyValuesAsync(nodeIds, "temperature", "counter", "running", "state", "samples").ConfigureAwait(false);

        // A single tick is enough: every generator moves on each tick.
        FireTimersWithPeriod(FromSeconds(1), numberOfTimes: 1);

        var after = await ReadPropertyValuesAsync(nodeIds, "temperature", "counter", "running", "state", "samples").ConfigureAwait(false);

        after["temperature"].Should().BeOfType<double>().And.NotBe(before["temperature"]);
        after["counter"].Should().BeOfType<long>().And.NotBe(before["counter"]);
        after["running"].Should().BeOfType<bool>().And.NotBe(before["running"]);
        after["state"].Should().BeOfType<string>().And.NotBe(before["state"]);
        after["samples"].Should().BeOfType<long[]>().And.NotBeEquivalentTo((long[])before["samples"]);
    }

    [Test]
    public async Task SimulationTick_Int64Ramp_WrapsAboveInt32Range()
    {
        const long rampStart = 10_000_000_000L;
        const int rampPeriod = 101;
        var (assetId, fileId) = await CreateAssetAndResolveFileAsync(
            "Int64Ramp_" + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);
        await UploadAndFinalizeTdAsync(fileId, SimulationTd).ConfigureAwait(false);
        var nodeIds = await ResolveMaterializedPropertiesAsync(assetId).ConfigureAwait(false);

        // The fixture shares the simulation tick across tests, so start from an observed tick.
        FireTimersWithPeriod(FromSeconds(1), numberOfTimes: 1);
        long first = await ReadValueAsync<long>(nodeIds["counter"]).ConfigureAwait(false);
        first.Should().BeInRange(rampStart, rampStart + rampPeriod - 1);

        for (int tick = 1; tick <= rampPeriod; tick++)
        {
            FireTimersWithPeriod(FromSeconds(1), numberOfTimes: 1);
            var values = await ReadPropertyValuesAsync(nodeIds, "counter", "samples").ConfigureAwait(false);
            long offset = (first - rampStart + tick) % rampPeriod;
            values["counter"].Should().BeOfType<long>().Which.Should().Be(rampStart + offset);
            values["samples"].Should().BeOfType<long[]>().Which.Should().Equal(
                rampStart + offset,
                rampStart + ((offset + 1) % rampPeriod),
                rampStart + ((offset + 2) % rampPeriod));
        }
    }

    [Test]
    public async Task SimulationTick_LeavesNonObservablePropertyUnchanged()
    {
        // observable:false materializes MinimumSamplingInterval = -1 to tell clients sampling is
        // unsupported, so drifting the value would contradict the Thing Description.
        var (assetId, fileId) = await CreateAssetAndResolveFileAsync("SimStaticAsset_" + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);
        await UploadAndFinalizeTdAsync(fileId, SimulationTd).ConfigureAwait(false);

        var nodeIds = await ResolveMaterializedPropertiesAsync(assetId).ConfigureAwait(false);
        var before = await ReadPropertyValuesAsync(nodeIds, "static").ConfigureAwait(false);

        FireTimersWithPeriod(FromSeconds(1), numberOfTimes: 5);

        var after = await ReadPropertyValuesAsync(nodeIds, "static").ConfigureAwait(false);
        after["static"].Should().Be(before["static"]);
    }

    [Test]
    public async Task SimulationTick_AfterTdReupload_AdvancesTheNewVariableGeneration()
    {
        // CloseAndUpdate deletes and recreates the property nodes; the tick walks the asset's
        // current NodeId table, so the replacement generation has to keep drifting.
        var (assetId, fileId) = await CreateAssetAndResolveFileAsync("SimReuploadAsset_" + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);
        await UploadAndFinalizeTdAsync(fileId, SimulationTd).ConfigureAwait(false);

        FireTimersWithPeriod(FromSeconds(1), numberOfTimes: 2);

        await UploadAndFinalizeTdAsync(fileId, SimulationTd).ConfigureAwait(false);

        var nodeIds = await ResolveMaterializedPropertiesAsync(assetId).ConfigureAwait(false);
        var before = await ReadPropertyValuesAsync(nodeIds, "counter").ConfigureAwait(false);

        FireTimersWithPeriod(FromSeconds(1), numberOfTimes: 1);

        var after = await ReadPropertyValuesAsync(nodeIds, "counter").ConfigureAwait(false);
        after["counter"].Should().NotBe(before["counter"]);
    }

    /// <summary>
    /// Browses the asset's materialized property Variables into a name → NodeId map.
    /// </summary>
    private async Task<System.Collections.Generic.Dictionary<string, NodeId>> ResolveMaterializedPropertiesAsync(NodeId assetId)
    {
        var refs = await BrowseAssetVariableChildrenAsync(assetId).ConfigureAwait(false);
        return refs.ToDictionary(r => r.BrowseName.Name, r => ToNodeId(r.NodeId), StringComparer.Ordinal);
    }

    private async Task<System.Collections.Generic.Dictionary<string, object>> ReadPropertyValuesAsync(
        System.Collections.Generic.Dictionary<string, NodeId> nodeIds,
        params string[] names)
    {
        var values = new System.Collections.Generic.Dictionary<string, object>(StringComparer.Ordinal);

        foreach (string name in names)
        {
            nodeIds.Should().ContainKey(name);
            var dataValue = await ReadDataValueAsync(nodeIds[name]).ConfigureAwait(false);
            StatusCode.IsGood(dataValue.StatusCode).Should().BeTrue("reading '{0}' should succeed", name);
            values[name] = dataValue.WrappedValue.AsBoxedObject(Variant.BoxingBehavior.Legacy);
        }

        return values;
    }
}
