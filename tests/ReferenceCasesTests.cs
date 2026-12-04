namespace OpcPlc.Tests;

using FluentAssertions;
using NUnit.Framework;
using Opc.Ua;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

[TestFixture]
public class ReferenceCasesTests : SimulatorTestsBase
{
    public ReferenceCasesTests() : base(["--referencecases"])
    {
    }

    [Test]
    public async Task MissingTargetRetainsItsReferenceAndRejectsDirectRequests()
    {
        NodeId folder = GetOpcPlcNodeId("ReferenceCases_HasMissingTarget");
        NodeId missing = GetOpcPlcNodeId("ReferenceCases_HasMissingTarget_MissingTarget");
        NodeId healthy = GetOpcPlcNodeId("ReferenceCases_HasMissingTarget_HealthyValue");
        BrowseResult browse = await BrowseAsync(folder).ConfigureAwait(false);

        browse.StatusCode.Should().Be(StatusCodes.Good);
        browse.References.ToArray().Should().HaveCount(2);
        ReferenceDescription reference = browse.References.ToArray().Should()
            .ContainSingle(item => ToNodeId(item.NodeId) == missing).Subject;
        reference.ReferenceTypeId.Should().Be(ReferenceTypeIds.Organizes);
        reference.IsForward.Should().BeTrue();
        reference.NodeClass.Should().Be(NodeClass.Object);
        reference.BrowseName.Should().Be(new QualifiedName("MissingTarget", missing.NamespaceIndex));
        reference.DisplayName.Text.Should().Be("MissingTarget");
        ToNodeId(reference.TypeDefinition).Should().Be(ObjectTypeIds.BaseObjectType);

        ReadResponse read = await Session.ReadAsync(null, 0, TimestampsToReturn.Neither,
            [
                new ReadValueId { NodeId = missing, AttributeId = Attributes.NodeClass },
                new ReadValueId { NodeId = healthy, AttributeId = Attributes.Value },
            ], CancellationToken.None).ConfigureAwait(false);
        read.Results[0].StatusCode.Should().Be(StatusCodes.BadNodeIdUnknown);
        read.Results[0].WrappedValue.IsNull.Should().BeTrue();
        read.Results[1].StatusCode.Should().Be(StatusCodes.Good);
        read.Results[1].WrappedValue.GetDouble().Should().Be(42.0);

        BrowseResponse direct = await Session.BrowseAsync(null, null, 0,
            [
                new BrowseDescription { NodeId = missing, BrowseDirection = BrowseDirection.Forward },
                new BrowseDescription { NodeId = healthy, BrowseDirection = BrowseDirection.Forward },
            ], CancellationToken.None).ConfigureAwait(false);
        direct.Results[0].StatusCode.Should().Be(StatusCodes.BadNodeIdUnknown);
        direct.Results[1].StatusCode.Should().Be(StatusCodes.Good);

        WriteResponse write = await Session.WriteAsync(null,
            [
                new WriteValue { NodeId = healthy, AttributeId = Attributes.Value, Value = new DataValue(99.0) },
                new WriteValue
                {
                    NodeId = healthy,
                    AttributeId = Attributes.DisplayName,
                    Value = new DataValue(new LocalizedText("Changed")),
                },
            ], CancellationToken.None).ConfigureAwait(false);
        write.Results.ToArray().Should().OnlyContain(status => status == StatusCodes.BadNotWritable);
        (await ReadValueAsync<double>(healthy).ConfigureAwait(false)).Should().Be(42.0);
    }

    [Test]
    public async Task OrganizesCycleReturnsBothDirectionsAndAReadableLeaf()
    {
        NodeId folder = GetOpcPlcNodeId("ReferenceCases_HasOrganizesCycle");
        NodeId first = GetOpcPlcNodeId("ReferenceCases_HasOrganizesCycle_A");
        NodeId second = GetOpcPlcNodeId("ReferenceCases_HasOrganizesCycle_B");
        BrowseResult entry = await BrowseAsync(folder).ConfigureAwait(false);

        entry.StatusCode.Should().Be(StatusCodes.Good);
        entry.References.ToArray().Should().ContainSingle().Which.NodeId.Should().Be(new ExpandedNodeId(first));
        BrowseResult firstPage = await BrowseAsync(first).ConfigureAwait(false);
        firstPage.References.ToArray().Should().ContainSingle().Which.NodeId.Should().Be(new ExpandedNodeId(second));
        BrowseResult secondPage = await BrowseAsync(second).ConfigureAwait(false);
        secondPage.References.ToArray().Should().HaveCount(2);
        secondPage.References.ToArray().Should().ContainSingle(reference => ToNodeId(reference.NodeId) == first);
        (await ReadValueAsync<double>(GetOpcPlcNodeId("ReferenceCases_HasOrganizesCycle_Value"))
            .ConfigureAwait(false)).Should().Be(42.0);

        BrowseResponse inverse = await Session.BrowseAsync(null, null, 0,
            [
                new BrowseDescription
                {
                    NodeId = first,
                    BrowseDirection = BrowseDirection.Inverse,
                    ReferenceTypeId = ReferenceTypeIds.Organizes,
                    ResultMask = (uint)BrowseResultMask.All,
                },
            ], CancellationToken.None).ConfigureAwait(false);
        inverse.Results[0].References.ToArray().Should()
            .ContainSingle(reference => ToNodeId(reference.NodeId) == second && !reference.IsForward);
    }

    [Test]
    public async Task DuplicateBrowseNamesReturnDistinctNodesAndBothPathTargets()
    {
        NodeId folder = GetOpcPlcNodeId("ReferenceCases_HasDuplicateBrowseNames");
        NodeId first = GetOpcPlcNodeId("ReferenceCases_HasDuplicateBrowseNames_Device1");
        NodeId second = GetOpcPlcNodeId("ReferenceCases_HasDuplicateBrowseNames_Device2");
        BrowseResult result = await BrowseAsync(folder).ConfigureAwait(false);

        result.StatusCode.Should().Be(StatusCodes.Good);
        result.References.ToArray().Select(reference => ToNodeId(reference.NodeId))
            .Should().BeEquivalentTo([first, second]);
        result.References.ToArray().Should().OnlyContain(reference =>
            reference.BrowseName == new QualifiedName("Device", folder.NamespaceIndex)
            && reference.NodeClass == NodeClass.Object);
        result.References.ToArray().Select(reference => reference.DisplayName.Text)
            .Should().BeEquivalentTo(["Device 1", "Device 2"]);

        TranslateBrowsePathsToNodeIdsResponse translated = await Session.TranslateBrowsePathsToNodeIdsAsync(null,
            [
                new BrowsePath
                {
                    StartingNode = folder,
                    RelativePath = new RelativePath
                    {
                        Elements =
                        [
                            new RelativePathElement
                            {
                                ReferenceTypeId = ReferenceTypeIds.Organizes,
                                IsInverse = false,
                                TargetName = new QualifiedName("Device", folder.NamespaceIndex),
                            },
                        ],
                    },
                },
            ], CancellationToken.None).ConfigureAwait(false);
        translated.Results[0].StatusCode.Should().Be(StatusCodes.Good);
        translated.Results[0].Targets.ToArray().Select(target => ToNodeId(target.TargetId))
            .Should().BeEquivalentTo([first, second]);
    }

    [Test]
    public async Task ReferenceCasesRootIsBrowsableFromObjects()
    {
        NodeId root = GetOpcPlcNodeId("ReferenceCases");
        BrowseResult objects = await BrowseAsync(ObjectsFolder).ConfigureAwait(false);
        ReferenceDescription entry = objects.References.ToArray().Should()
            .ContainSingle(reference => ToNodeId(reference.NodeId) == root).Subject;
        entry.BrowseName.Should().Be(new QualifiedName("ReferenceCases", root.NamespaceIndex));
        entry.DisplayName.Text.Should().Be("ReferenceCases");
        entry.NodeClass.Should().Be(NodeClass.Object);
        ToNodeId(entry.TypeDefinition).Should().Be(ObjectTypeIds.FolderType);

        BrowseResult cases = await BrowseAsync(root).ConfigureAwait(false);
        cases.References.ToArray().Select(reference => ToNodeId(reference.NodeId)).Should().BeEquivalentTo(
            [
                GetOpcPlcNodeId("ReferenceCases_HasMissingTarget"),
                GetOpcPlcNodeId("ReferenceCases_HasOrganizesCycle"),
                GetOpcPlcNodeId("ReferenceCases_HasDuplicateBrowseNames"),
            ]);
        cases.References.ToArray().Should().OnlyContain(reference =>
            ToNodeId(reference.TypeDefinition) == ObjectTypeIds.FolderType);

        (await FindNodeAsync(ObjectsFolder, OpcPlc.Namespaces.OpcPlcApplications,
            "ReferenceCases", "HasMissingTarget", "HealthyValue").ConfigureAwait(false))
            .Should().Be(GetOpcPlcNodeId("ReferenceCases_HasMissingTarget_HealthyValue"));
        (await FindNodeAsync(ObjectsFolder, OpcPlc.Namespaces.OpcPlcApplications,
            "ReferenceCases", "HasOrganizesCycle", "A", "B", "Value").ConfigureAwait(false))
            .Should().Be(GetOpcPlcNodeId("ReferenceCases_HasOrganizesCycle_Value"));
    }

    private async Task<BrowseResult> BrowseAsync(NodeId nodeId)
    {
        BrowseResponse response = await Session.BrowseAsync(null, null, 0,
            [
                new BrowseDescription
                {
                    NodeId = nodeId,
                    BrowseDirection = BrowseDirection.Forward,
                    ReferenceTypeId = ReferenceTypeIds.Organizes,
                    ResultMask = (uint)BrowseResultMask.All,
                },
            ], CancellationToken.None).ConfigureAwait(false);
        return response.Results[0];
    }
}

[TestFixture]
public class ReferenceCasesDisabledTests : SimulatorTestsBase
{
    public ReferenceCasesDisabledTests() : base([])
    {
    }

    [Test]
    public async Task ReferenceCasesRootIsAbsentByDefault()
    {
        NodeId root = GetOpcPlcNodeId("ReferenceCases");
        BrowseResponse browse = await Session.BrowseAsync(null, null, 0,
            [
                new BrowseDescription
                {
                    NodeId = ObjectsFolder,
                    BrowseDirection = BrowseDirection.Forward,
                    ReferenceTypeId = ReferenceTypeIds.Organizes,
                    ResultMask = (uint)BrowseResultMask.All,
                },
            ], CancellationToken.None).ConfigureAwait(false);
        ReadResponse read = await Session.ReadAsync(null, 0, TimestampsToReturn.Neither,
            [new ReadValueId { NodeId = root, AttributeId = Attributes.NodeClass }],
            CancellationToken.None).ConfigureAwait(false);

        browse.Results[0].StatusCode.Should().Be(StatusCodes.Good);
        browse.Results[0].References.ToArray().Should().NotContain(reference =>
            ToNodeId(reference.NodeId) == root || reference.BrowseName.Name == "ReferenceCases");
        read.Results[0].StatusCode.Should().Be(StatusCodes.BadNodeIdUnknown);
    }
}
