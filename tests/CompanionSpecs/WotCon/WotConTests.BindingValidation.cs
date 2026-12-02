namespace OpcPlc.Tests.CompanionSpecs.WotCon;

using FluentAssertions;
using NUnit.Framework;
using Opc.Ua;
using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

/// <summary>
/// Tests for the CloseAndUpdate binding validation (OPC 10100-1 §6.3.1 / §6.3.10.2). Per W3C
/// WoT TD 1.1 every property, action and event carries a non-empty <c>forms</c> array whose
/// entries carry an <c>href</c>; the protocol is the URI scheme of each href resolved against
/// the TD <c>base</c>, and it must be served by one of the mock bindings.
/// </summary>
public partial class WotConTests
{
    [TestCase("""{"title":"T","base":"opcplc-sim://x/","properties":{"p":{"type":"number"}}}""",
        TestName = "CloseAndUpdate_PropertyWithoutForms_ReturnsBadDecodingError")]
    [TestCase("""{"title":"T","base":"opcplc-sim://x/","properties":{"p":{"type":"number","forms":[]}}}""",
        TestName = "CloseAndUpdate_PropertyWithEmptyForms_ReturnsBadDecodingError")]
    [TestCase("""{"title":"T","base":"opcplc-sim://x/","actions":{"a":{}}}""",
        TestName = "CloseAndUpdate_ActionWithoutForms_ReturnsBadDecodingError")]
    [TestCase("""{"title":"T","base":"opcplc-sim://x/","events":{"e":{"data":{"type":"string"}}}}""",
        TestName = "CloseAndUpdate_EventWithoutForms_ReturnsBadDecodingError")]
    [TestCase("""{"title":"T","base":"opcplc-sim://x/","properties":{"p":{"type":"number","forms":[{"op":"readproperty"}]}}}""",
        TestName = "CloseAndUpdate_FormWithoutHref_ReturnsBadDecodingError")]
    [TestCase("""{"title":"T","properties":{"p":{"type":"number","forms":[{"href":"p"}]}}}""",
        TestName = "CloseAndUpdate_RelativeHrefWithoutBase_ReturnsBadDecodingError")]
    [TestCase("""{"title":"T","base":"plc-1"}""",
        TestName = "CloseAndUpdate_RelativeBase_ReturnsBadDecodingError")]
    [TestCase("""{"title":"T","base":""}""",
        TestName = "CloseAndUpdate_EmptyBase_ReturnsBadDecodingError")]
    [TestCase("""{"title":"T","base":"   "}""",
        TestName = "CloseAndUpdate_WhitespaceBase_ReturnsBadDecodingError")]
    [TestCase("""{"title":"T","base":123}""",
        TestName = "CloseAndUpdate_NumericBase_ReturnsBadDecodingError")]
    [TestCase("""{"title":"T","base":null}""",
        TestName = "CloseAndUpdate_NullBase_ReturnsBadDecodingError")]
    [TestCase("""{"title":"T","base":"opcplc-sim://x/","forms":[]}""",
        TestName = "CloseAndUpdate_EmptyThingLevelForms_ReturnsBadDecodingError")]
    public async Task CloseAndUpdate_InvalidForms_ReturnsBadDecodingError(string td)
    {
        var status = await UploadTdAsync("InvalidForms_", td).ConfigureAwait(false);

        status.Code.Should().Be(StatusCodes.BadDecodingError,
            "W3C WoT TD 1.1 makes forms and href mandatory and relative hrefs need a base");
    }

    [TestCase("""{"title":"T","properties":{"p":{"type":"number","forms":[{"href":"coap://x/p"}]}}}""",
        TestName = "CloseAndUpdate_UnsupportedHrefScheme_ReturnsBadNotSupported")]
    [TestCase("""{"title":"T","base":"mqtt://broker.invalid/","properties":{"p":{"type":"number","forms":[{"href":"p"}]}}}""",
        TestName = "CloseAndUpdate_UnsupportedBaseSchemeWithRelativeHref_ReturnsBadNotSupported")]
    [TestCase("""{"title":"T","base":"coap://x/"}""",
        TestName = "CloseAndUpdate_UnsupportedBaseSchemeWithoutAffordances_ReturnsBadNotSupported")]
    [TestCase("""{"title":"T","base":"modbus+tcp://x:502/1","properties":{"p":{"type":"number","forms":[{"href":"0?quantity=1"},{"href":"coap://x/p"}]}}}""",
        TestName = "CloseAndUpdate_OneUnsupportedFormAmongSupported_ReturnsBadNotSupported")]
    [TestCase("""{"title":"T","base":"opcplc-unreachable://x/","properties":{"p":{"type":"number","forms":[{"href":"coap://x/p"}]}}}""",
        TestName = "CloseAndUpdate_UnsupportedAndUnreachableSchemes_PrefersBadNotSupported")]
    public async Task CloseAndUpdate_UnsupportedScheme_ReturnsBadNotSupported(string td)
    {
        var status = await UploadTdAsync("UnsupportedScheme_", td).ConfigureAwait(false);

        status.Code.Should().Be(StatusCodes.BadNotSupported,
            "a form href or base whose URI scheme no SupportedWoTBindings entry serves must be rejected");
    }

    [TestCase("""{"title":"T","base":"opcplc-unreachable://x/","properties":{"p":{"type":"number","forms":[{"href":"p"}]}}}""",
        TestName = "CloseAndUpdate_UnreachableBase_ReturnsBadNotFound")]
    [TestCase("""{"title":"T","base":"opcplc-sim://x/","properties":{"p":{"type":"number","forms":[{"href":"opcplc-unreachable://y/p"}]}}}""",
        TestName = "CloseAndUpdate_UnreachableHref_ReturnsBadNotFound")]
    public async Task CloseAndUpdate_UnreachableSimulator_ReturnsBadNotFound(string td)
    {
        string assetName = "Unreachable_" + Guid.NewGuid().ToString("N")[..8];
        var (assetId, fileId) = await CreateAssetAndResolveFileAsync(assetName).ConfigureAwait(false);

        var status = await UploadTdToFileAsync(fileId, td).ConfigureAwait(false);

        status.Code.Should().Be(StatusCodes.BadNotFound,
            "§6.3.10.2: the asset behind the unreachable simulator binding is not found on the network");
        (await ReadStoredTdAsync(fileId).ConfigureAwait(false)).Should().BeEmpty("a rejected TD is not stored");
        (await BrowseAssetVariableChildrenAsync(assetId).ConfigureAwait(false))
            .Should().NotContain(r => r.BrowseName.Name == "p", "a rejected TD is not materialized");
    }

    [TestCase("opcplc-sim://sim.invalid/")]
    [TestCase("modbus+tcp://modbus.invalid:502/1")]
    [TestCase("MODBUS+TCP://modbus.invalid:502/1")]
    [TestCase("http://http.invalid/")]
    [TestCase("https://https.invalid/")]
    [TestCase("opc.tcp://opcua.invalid:4840")]
    public async Task CloseAndUpdate_SupportedBaseScheme_MaterializesProperty(string baseUri)
    {
        var (assetId, fileId) = await CreateAssetAndResolveFileAsync(
            "SupportedScheme_" + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);
        string td = $$"""
            {
              "title": "T",
              "base": "{{baseUri}}",
              "properties": { "p": { "type": "number", "forms": [{ "href": "p" }] } },
              "actions": { "a": { "forms": [{ "href": "a" }] } },
              "events": { "e": { "forms": [{ "href": "e" }] } }
            }
            """;

        await UploadAndFinalizeTdAsync(fileId, td).ConfigureAwait(false);

        (await BrowseAssetVariableChildrenAsync(assetId).ConfigureAwait(false))
            .Should().Contain(r => r.BrowseName.Name == "p");
    }

    [Test]
    public async Task CloseAndUpdate_InvalidBase_KeepsExistingEndpoint()
    {
        // An invalid base must be rejected, not treated as omitted: otherwise the re-upload
        // would clear the asset's AssetEndpoint and drop it from DiscoverAssets.
        string endpoint = $"modbus+tcp://keep-endpoint-{Guid.NewGuid():N}.invalid:502/1";
        var (_, fileId) = await CreateAssetAndResolveFileAsync(
            "KeepEndpoint_" + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);
        string td = $$"""{"title":"T","base":"{{endpoint}}"}""";
        await UploadAndFinalizeTdAsync(fileId, td).ConfigureAwait(false);

        var status = await UploadTdToFileAsync(fileId, """{"title":"T","base":""}""").ConfigureAwait(false);

        status.Code.Should().Be(StatusCodes.BadDecodingError);
        (await ReadStoredTdAsync(fileId).ConfigureAwait(false)).Should().Be(td);
        (await CallDiscoverAssetsAsync().ConfigureAwait(false)).Should().Contain(endpoint);
    }

    [Test]
    public async Task CloseAndUpdate_BindingUriInContext_IsIgnored()
    {
        // @context only adds vocabulary; the protocol comes from the form hrefs. A TD that
        // names an unsupported binding vocabulary but uses a supported scheme is accepted.
        var status = await UploadTdAsync("ContextIgnored_", """
            {
              "@context": ["https://www.w3.org/2022/wot/td/v1.1", "https://www.w3.org/2019/wot/coap"],
              "title": "T",
              "base": "modbus+tcp://context.invalid:502/1",
              "properties": { "p": { "type": "number", "forms": [{ "href": "0?quantity=1" }] } }
            }
            """).ConfigureAwait(false);

        StatusCode.IsGood(status).Should().BeTrue("binding URIs in @context are not validated, got {0}", status);
    }

    [Test]
    public async Task CloseAndUpdate_ThingLevelForms_AreValidated()
    {
        var accepted = await UploadTdAsync("ThingForms_", """
            {"title":"T","base":"opcplc-sim://x/","forms":[{"href":"all","op":"readallproperties"}]}
            """).ConfigureAwait(false);
        StatusCode.IsGood(accepted).Should().BeTrue("Thing-level forms with a supported scheme are accepted, got {0}", accepted);

        var rejected = await UploadTdAsync("ThingForms_", """
            {"title":"T","base":"opcplc-sim://x/","forms":[{"href":"coap://x/all","op":"readallproperties"}]}
            """).ConfigureAwait(false);
        rejected.Code.Should().Be(StatusCodes.BadNotSupported);
    }

    [Test]
    public async Task CloseAndUpdate_ConnectorModbusTd_IsAcceptedAndDiscoverable()
    {
        // Shape of the aio-opcua-connector E2E TD (openmodsim-plc-demo.td.jsonld): a Modbus
        // base with a per-run unique path, relative hrefs, modv: form terms and no binding
        // URI in @context.
        string endpoint = $"modbus+tcp://host.docker.internal:1502/{Guid.NewGuid():N}";
        var (assetId, fileId) = await CreateAssetAndResolveFileAsync(
            "ConnectorModbus_" + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);
        string td = $$"""
            {
              "@context": ["https://www.w3.org/2022/wot/td/v1.1", { "uav": "http://opcfoundation.org/UA/" }],
              "id": "urn:openmodsim:plc-demo",
              "@type": ["Thing"],
              "title": "OpenModSim PLC Demo",
              "securityDefinitions": { "nosec_sc": { "scheme": "nosec" } },
              "security": ["nosec_sc"],
              "base": "{{endpoint}}",
              "properties": {
                "tankHighLevelSetpoint": {
                  "type": "integer",
                  "readOnly": false,
                  "observable": true,
                  "forms": [{
                    "href": "0?quantity=1",
                    "op": ["readproperty", "writeproperty", "observeproperty"],
                    "modv:type": "xsd:short",
                    "modv:entity": "HoldingRegister",
                    "modv:pollingTime": 1000
                  }]
                },
                "motorRunning": {
                  "type": "boolean",
                  "readOnly": true,
                  "forms": [{ "href": "0?quantity=1", "op": ["readproperty"], "modv:entity": "DiscreteInput" }]
                }
              }
            }
            """;

        await UploadAndFinalizeTdAsync(fileId, td).ConfigureAwait(false);

        (await BrowseAssetVariableChildrenAsync(assetId).ConfigureAwait(false))
            .Select(r => r.BrowseName.Name).Should().Contain(["tankHighLevelSetpoint", "motorRunning"]);
        (await CallDiscoverAssetsAsync().ConfigureAwait(false)).Should().Contain(endpoint);
    }

    [Test]
    public async Task CloseAndUpdate_ConnectorAbsoluteHttpHrefWithoutBase_IsAccepted()
    {
        // Shape of the aio-opcua-connector PrimitiveArrays E2E TD: no base, absolute http href.
        var (assetId, fileId) = await CreateAssetAndResolveFileAsync(
            "ConnectorHttp_" + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);
        const string td = """
            {
              "@context": "https://www.w3.org/2022/wot/td/v1.1",
              "id": "urn:wot-array-integer",
              "title": "wot-array-integer",
              "securityDefinitions": { "nosec_sc": { "scheme": "nosec" } },
              "security": ["nosec_sc"],
              "properties": {
                "values": {
                  "type": "array",
                  "items": { "type": "integer" },
                  "readOnly": true,
                  "observable": true,
                  "forms": [{ "href": "http://example.invalid/samples", "op": ["readproperty", "observeproperty"] }]
                }
              }
            }
            """;

        await UploadAndFinalizeTdAsync(fileId, td).ConfigureAwait(false);

        (await BrowseAssetVariableChildrenAsync(assetId).ConfigureAwait(false))
            .Should().Contain(r => r.BrowseName.Name == "values");
    }

    private async Task<StatusCode> UploadTdAsync(string assetNamePrefix, string td)
    {
        var (_, fileId) = await CreateAssetAndResolveFileAsync(
            assetNamePrefix + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);
        return await UploadTdToFileAsync(fileId, td).ConfigureAwait(false);
    }

    private async Task<StatusCode> UploadTdToFileAsync(NodeId fileId, string td)
    {
        uint handle = await OpenWriteAsync(fileId, Encoding.UTF8.GetBytes(td)).ConfigureAwait(false);
        var (status, _) = await CallAsync(
            objectId: fileId,
            methodId: WotConNodeId(FileCloseAndUpdateTypeMethodId),
            arguments: new VariantCollection { new Variant(handle) }).ConfigureAwait(false);
        return status;
    }
}
