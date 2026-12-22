namespace OpcPlc.Tests.CompanionSpecs.WotCon;

using FluentAssertions;
using NUnit.Framework;
using Opc.Ua;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Tests for OPC 10100-1 §6.3.11: materialized Variables (from TD <c>properties</c>) under
/// an asset must be linked with <c>HasWoTComponent</c> (subtype of <c>HasComponent</c>).
/// The target of <c>HasWoTComponent</c> must be a Variable, so Methods (from TD
/// <c>actions</c>) and the per-asset <c>WoTFile</c> must stay on plain <c>HasComponent</c>.
/// </summary>
public partial class WotConTests
{
    private const uint HasWoTComponentReferenceTypeId = 142;

    [Test]
    public async Task CloseAndUpdateTdPropertiesAreLinkedViaHasWoTComponent()
    {
        var (assetId, fileId) = await CreateAssetAndResolveFileAsync("HwtcProp_" + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);

        const string td = """
            {
              "@context": "https://www.w3.org/2022/wot/td/v1.1",
              "title": "Sensor",
              "base": "opcplc-sim://sensor.invalid/",
              "properties": {
                "temperature": { "type": "number", "forms": [{ "href": "temperature" }] }
              }
            }
            """;
        await UploadAndFinalizeTdAsync(fileId, td).ConfigureAwait(false);

        var refs = await BrowseStrictHasWoTComponentChildrenAsync(assetId).ConfigureAwait(false);
        refs.Should().Contain(r => r.BrowseName.Name == "temperature" && r.NodeClass == NodeClass.Variable);
    }

    [Test]
    public async Task CloseAndUpdateTdActionsAreLinkedViaPlainHasComponent()
    {
        var (assetId, fileId) = await CreateAssetAndResolveFileAsync("HwtcAct_" + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);

        const string td = """
            {
              "@context": "https://www.w3.org/2022/wot/td/v1.1",
              "title": "Lamp",
              "base": "opcplc-sim://lamp.invalid/",
              "actions": {
                "toggle": { "forms": [{ "href": "toggle" }] }
              }
            }
            """;
        await UploadAndFinalizeTdAsync(fileId, td).ConfigureAwait(false);

        var refs = await BrowseAssetMethodChildrenAsync(assetId).ConfigureAwait(false);
        var methodRef = refs.Single(r => r.BrowseName.Name == "toggle");
        ToNodeId(methodRef.ReferenceTypeId).Should().Be(ReferenceTypeIds.HasComponent);

        var inverse = await Session.BrowseAsync(
            null, null, 0,
            new List<BrowseDescription>
            {
                new()
                {
                    NodeId = ToNodeId(methodRef.NodeId),
                    BrowseDirection = BrowseDirection.Inverse,
                    ReferenceTypeId = ReferenceTypeIds.HierarchicalReferences,
                    IncludeSubtypes = true,
                    ResultMask = (uint)BrowseResultMask.All,
                },
            },
            CancellationToken.None).ConfigureAwait(false);
        var parentRef = inverse.Results[0].References.ToArray().Should().ContainSingle().Subject;
        ToNodeId(parentRef.NodeId).Should().Be(assetId);
        ToNodeId(parentRef.ReferenceTypeId).Should().Be(ReferenceTypeIds.HasComponent);
    }

    [Test]
    public async Task CreateAssetPerAssetWoTFileStaysOnPlainHasComponent()
    {
        var (assetId, _) = await CreateAssetAndResolveFileAsync("HwtcFile_" + Guid.NewGuid().ToString("N")[..8]).ConfigureAwait(false);

        var hwtcRefs = await BrowseStrictHasWoTComponentChildrenAsync(assetId).ConfigureAwait(false);
        hwtcRefs.Should().NotContain(
            r => r.BrowseName.Name == "WoTFile",
            "WoTFile is OPC 10000-5 FileType plumbing, not a WoT affordance \u2014 must remain on plain HasComponent");
    }

    /// <summary>
    /// Browses forward children of an asset reached strictly via <c>HasWoTComponent</c>
    /// (<c>IncludeSubtypes=false</c>) so the assertion fails if the wiring degrades
    /// back to plain <c>HasComponent</c>.
    /// </summary>
    private async Task<List<ReferenceDescription>> BrowseStrictHasWoTComponentChildrenAsync(NodeId assetId)
    {
        var bd = new BrowseDescription
        {
            NodeId = assetId,
            BrowseDirection = BrowseDirection.Forward,
            ReferenceTypeId = new NodeId(HasWoTComponentReferenceTypeId, WotConNamespaceIndex),
            IncludeSubtypes = false,
            NodeClassMask = (uint)(NodeClass.Variable | NodeClass.Method),
            ResultMask = (uint)BrowseResultMask.All,
        };

        var resp = await Session.BrowseAsync(
            null, null, 0,
            new List<BrowseDescription> { bd },
            CancellationToken.None).ConfigureAwait(false);
        resp.Results.ToArray().Should().ContainSingle();
        return resp.Results[0].References.ToArray().ToList();
    }
}
