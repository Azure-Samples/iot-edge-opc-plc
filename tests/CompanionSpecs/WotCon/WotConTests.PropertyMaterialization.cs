namespace OpcPlc.Tests.CompanionSpecs.WotCon;

using FluentAssertions;
using NUnit.Framework;
using Opc.Ua;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Tests for §6.3.8 Table 14: a successful <c>CloseAndUpdate</c> materializes the TD's
/// <c>properties[*]</c> as OPC UA Variables under the asset, honouring
/// <c>readOnly</c> / <c>writeOnly</c> (AccessLevel), <c>unit</c> (EngineeringUnits
/// PropertyState), and array element types. Re-uploads replace the previous
/// generation.
/// </summary>
public partial class WotConTests
{
    [Test]
    public async Task CloseAndUpdate_TdWithProperties_MaterializesVariablesUnderAsset()
    {
        // Per OPC 10100-1 §6.3.8 Table 14: each TD `properties[*]` entry becomes an OPC UA
        // Variable under the asset. Exercise the three primitive mappings plus an array.
        var (assetId, fileId) = await CreateAssetAndResolveFileAsync("PropAsset_" + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);

        const string td = """
            {
              "@context": "https://www.w3.org/2022/wot/td/v1.1",
              "title": "Boiler",
              "properties": {
                "temperature": { "type": "number", "unit": "Cel", "description": "boiler outlet temperature", "forms": [{ "href": "http://boiler.invalid/temperature" }] },
                "running":     { "type": "boolean", "readOnly": true, "forms": [{ "href": "http://boiler.invalid/running" }] },
                "setpoint":    { "type": "number", "writeOnly": true, "forms": [{ "href": "http://boiler.invalid/setpoint" }] },
                "samples":     { "type": "array", "items": { "type": "integer" }, "forms": [{ "href": "http://boiler.invalid/samples" }] }
              }
            }
            """;
        await UploadAndFinalizeTdAsync(fileId, td).ConfigureAwait(false);

        var refs = await BrowseAssetVariableChildrenAsync(assetId).ConfigureAwait(false);

        refs.Should().Contain(r => r.BrowseName.Name == "temperature");
        refs.Should().Contain(r => r.BrowseName.Name == "running");
        refs.Should().Contain(r => r.BrowseName.Name == "setpoint");
        refs.Should().Contain(r => r.BrowseName.Name == "samples");

        // Scalar number → Double, scalar value seeded.
        var temperatureId = ToNodeId(refs.Single(r => r.BrowseName.Name == "temperature").NodeId);
        var temperatureValue = await ReadDataValueAsync(temperatureId).ConfigureAwait(false);
        StatusCode.IsGood(temperatureValue.StatusCode).Should().BeTrue();
        temperatureValue.WrappedValue.AsBoxedObject(Variant.BoxingBehavior.Legacy).Should().BeOfType<double>();

        // Array of integer → Int64 with ValueRank.OneDimension; seed yields long[].
        var samplesId = ToNodeId(refs.Single(r => r.BrowseName.Name == "samples").NodeId);
        var samplesValue = await ReadDataValueAsync(samplesId).ConfigureAwait(false);
        StatusCode.IsGood(samplesValue.StatusCode).Should().BeTrue();
        samplesValue.WrappedValue.AsBoxedObject(Variant.BoxingBehavior.Legacy).Should().BeOfType<long[]>();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task CloseAndUpdate_IntegerProperty_UsesInt64AndPreservesLargeWrittenValues(bool isArray)
    {
        var (assetId, fileId) = await CreateAssetAndResolveFileAsync(
            "Int64Asset_" + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);
        string schema = isArray
            ? """{ "type": "array", "items": { "type": "integer" }, "observable": false, "forms": [{ "href": "counter" }] }"""
            : """{ "type": "integer", "observable": false, "forms": [{ "href": "counter" }] }""";
        string td = $$"""
            {
              "@context": "https://www.w3.org/2022/wot/td/v1.1",
              "title": "Int64Properties",
              "base": "opcplc-sim://int64-properties.invalid/",
              "properties": { "counter": {{schema}} }
            }
            """;
        await UploadAndFinalizeTdAsync(fileId, td).ConfigureAwait(false);

        var refs = await BrowseAssetVariableChildrenAsync(assetId).ConfigureAwait(false);
        var nodeId = ToNodeId(refs.Single(r => r.BrowseName.Name == "counter").NodeId);
        var response = await Session.ReadAsync(
            null, 0, TimestampsToReturn.Neither,
            new List<ReadValueId>
            {
                new ReadValueId { NodeId = nodeId, AttributeId = Attributes.DataType },
                new ReadValueId { NodeId = nodeId, AttributeId = Attributes.ValueRank },
            },
            CancellationToken.None).ConfigureAwait(false);
        response.Results.ToArray().Should().HaveCount(2);
        response.Results.ToArray().Should().OnlyContain(value => StatusCode.IsGood(value.StatusCode));
        response.Results[0].WrappedValue.AsBoxedObject(Variant.BoxingBehavior.Legacy).Should().Be(DataTypeIds.Int64);
        response.Results[1].WrappedValue.AsBoxedObject(Variant.BoxingBehavior.Legacy).Should()
            .Be(isArray ? ValueRanks.OneDimension : ValueRanks.Scalar);

        var seed = await ReadDataValueAsync(nodeId).ConfigureAwait(false);
        StatusCode.IsGood(seed.StatusCode).Should().BeTrue();
        if (isArray)
        {
            seed.WrappedValue.AsBoxedObject(Variant.BoxingBehavior.Legacy).Should().BeOfType<long[]>()
                .Which.Should().Equal(10_000_000_000L, 10_000_000_001L, 10_000_000_002L);
        }
        else
        {
            seed.WrappedValue.AsBoxedObject(Variant.BoxingBehavior.Legacy).Should().BeOfType<long>()
                .Which.Should().Be(10_000_000_000L);
        }

        long[] values = [long.MinValue, (long)int.MinValue - 1, (long)int.MaxValue + 1, long.MaxValue];
        foreach (long value in values)
        {
            var writtenValue = isArray ? Variant.From(new long[] { value, 0L }.ToArrayOf()) : new Variant(value);
            var status = await WriteValueAsync(nodeId, writtenValue).ConfigureAwait(false);
            StatusCode.IsGood(status).Should().BeTrue("writing Int64 value {0} should succeed", value);
            var read = await ReadDataValueAsync(nodeId).ConfigureAwait(false);
            StatusCode.IsGood(read.StatusCode).Should().BeTrue();
            if (isArray)
            {
                read.WrappedValue.AsBoxedObject(Variant.BoxingBehavior.Legacy).Should().BeOfType<long[]>()
                    .Which.Should().Equal(value, 0L);
            }
            else
            {
                read.WrappedValue.AsBoxedObject(Variant.BoxingBehavior.Legacy).Should().BeOfType<long>()
                    .Which.Should().Be(value);
            }
        }
    }

    [Test]
    public async Task CloseAndUpdate_TdProperty_HonoursReadOnlyAndWriteOnlyAccessLevels()
    {
        // readOnly → AccessLevel.CurrentRead only; writeOnly → CurrentWrite only;
        // neither → CurrentReadOrWrite (default).
        var (assetId, fileId) = await CreateAssetAndResolveFileAsync("AccessLevelAsset_" + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);

        const string td = """
            {
              "@context": "https://www.w3.org/2022/wot/td/v1.1",
              "title": "AccessLevels",
              "base": "modbus+tcp://access-levels.invalid:502/1",
              "properties": {
                "ro":  { "type": "number", "readOnly": true, "forms": [{ "href": "0?quantity=1" }] },
                "wo":  { "type": "number", "writeOnly": true, "forms": [{ "href": "1?quantity=1" }] },
                "rw":  { "type": "number", "forms": [{ "href": "2?quantity=1" }] }
              }
            }
            """;
        await UploadAndFinalizeTdAsync(fileId, td).ConfigureAwait(false);

        var refs = await BrowseAssetVariableChildrenAsync(assetId).ConfigureAwait(false);

        byte roLevel = await ReadAccessLevelAsync(ToNodeId(refs.Single(r => r.BrowseName.Name == "ro").NodeId)).ConfigureAwait(false);
        byte woLevel = await ReadAccessLevelAsync(ToNodeId(refs.Single(r => r.BrowseName.Name == "wo").NodeId)).ConfigureAwait(false);
        byte rwLevel = await ReadAccessLevelAsync(ToNodeId(refs.Single(r => r.BrowseName.Name == "rw").NodeId)).ConfigureAwait(false);

        roLevel.Should().Be(AccessLevels.CurrentRead);
        woLevel.Should().Be(AccessLevels.CurrentWrite);
        rwLevel.Should().Be(AccessLevels.CurrentReadOrWrite);
    }

    [Test]
    public async Task CloseAndUpdate_TdPropertyWithUnit_ExposesEngineeringUnitsChild()
    {
        // TD `unit` becomes a standard OPC UA EngineeringUnits PropertyState
        // (HasProperty, DataType=EUInformation) on the variable.
        var (assetId, fileId) = await CreateAssetAndResolveFileAsync("UnitAsset_" + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);

        const string td = """
            {
              "@context": "https://www.w3.org/2022/wot/td/v1.1",
              "title": "WithUnit",
              "base": "opc.tcp://with-unit.invalid:4840",
              "properties": {
                "temperature": { "type": "number", "unit": "Cel", "forms": [{ "href": "?id=ns=2;s=Temperature" }] }
              }
            }
            """;
        await UploadAndFinalizeTdAsync(fileId, td).ConfigureAwait(false);

        var refs = await BrowseAssetVariableChildrenAsync(assetId).ConfigureAwait(false);
        var temperatureId = ToNodeId(refs.Single(r => r.BrowseName.Name == "temperature").NodeId);

        var propertyBrowse = new BrowseDescription
        {
            NodeId = temperatureId,
            BrowseDirection = BrowseDirection.Forward,
            ReferenceTypeId = ReferenceTypeIds.HasProperty,
            IncludeSubtypes = true,
            NodeClassMask = (uint)NodeClass.Variable,
            ResultMask = (uint)BrowseResultMask.All,
        };
        var browseResp = await Session.BrowseAsync(
            null, null, 0,
            new List<BrowseDescription> { propertyBrowse },
            CancellationToken.None).ConfigureAwait(false);
        var euRef = browseResp.Results[0].References.ToArray()
            .SingleOrDefault(r => r.BrowseName.Name == BrowseNames.EngineeringUnits);
        euRef.Should().NotBeNull("temperature must expose an EngineeringUnits property");

        var euValue = await ReadDataValueAsync(ToNodeId(euRef.NodeId)).ConfigureAwait(false);
        StatusCode.IsGood(euValue.StatusCode).Should().BeTrue();
        var eu = ExtensionObject.ToEncodeable((ExtensionObject)euValue.WrappedValue.AsBoxedObject(Variant.BoxingBehavior.Legacy)) as EUInformation;
        eu.Should().NotBeNull();
        eu.DisplayName.Text.Should().Be("Cel");
    }

    [Test]
    public async Task CloseAndUpdate_Reupload_ReplacesMaterializedProperties()
    {
        // A second CloseAndUpdate with a different TD must drop the old variables and
        // expose only the new ones — the asset's visible address space reflects the
        // most recently uploaded TD.
        var (assetId, fileId) = await CreateAssetAndResolveFileAsync("ReplaceAsset_" + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);

        const string firstTd = """
            {
              "@context": "https://www.w3.org/2022/wot/td/v1.1",
              "title": "First",
              "base": "opcplc-sim://replace-properties.invalid/",
              "properties": { "alpha": { "type": "number", "forms": [{ "href": "alpha" }] } }
            }
            """;
        await UploadAndFinalizeTdAsync(fileId, firstTd).ConfigureAwait(false);

        var firstRefs = await BrowseAssetVariableChildrenAsync(assetId).ConfigureAwait(false);
        firstRefs.Should().Contain(r => r.BrowseName.Name == "alpha");

        const string secondTd = """
            {
              "@context": "https://www.w3.org/2022/wot/td/v1.1",
              "title": "Second",
              "base": "opcplc-sim://replace-properties.invalid/",
              "properties": { "beta": { "type": "boolean", "forms": [{ "href": "beta" }] } }
            }
            """;
        await UploadAndFinalizeTdAsync(fileId, secondTd).ConfigureAwait(false);

        var secondRefs = await BrowseAssetVariableChildrenAsync(assetId).ConfigureAwait(false);
        secondRefs.Should().Contain(r => r.BrowseName.Name == "beta");
        secondRefs.Should().NotContain(r => r.BrowseName.Name == "alpha",
            "re-upload must drop variables from the previous TD generation");
    }
}
