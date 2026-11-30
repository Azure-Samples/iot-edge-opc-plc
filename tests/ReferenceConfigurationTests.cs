namespace OpcPlc.Tests;

using FluentAssertions;
using NUnit.Framework;
using Opc.Ua;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

[TestFixture]
public class ReferenceConfigurationTests : SimulatorTestsBase
{
    public ReferenceConfigurationTests() : base(["--referencecases"])
    {
    }

    [Test]
    public async Task MissingTargetRetainsItsReferenceAndRejectsDirectRequests()
    {
        NodeId folder = ReferenceNodeId("References_HasMissingTarget");
        NodeId missing = ReferenceNodeId("References_HasMissingTarget_MissingTarget");
        NodeId healthy = ReferenceNodeId("References_HasMissingTarget_HealthyValue");
        BrowseResult browse = await BrowseAsync(folder).ConfigureAwait(false);

        browse.StatusCode.Should().Be(StatusCodes.Good);
        browse.References.Should().HaveCount(2);
        ReferenceDescription reference = browse.References.Should()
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
        read.Results[0].Value.Should().BeNull();
        read.Results[1].StatusCode.Should().Be(StatusCodes.Good);
        read.Results[1].Value.Should().Be(42.0);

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
        write.Results.Should().OnlyContain(status => status == StatusCodes.BadNotWritable);
        (await ReadValueAsync<double>(healthy).ConfigureAwait(false)).Should().Be(42.0);

        BrowseResult repeated = await BrowseAsync(folder).ConfigureAwait(false);
        repeated.References.Should().BeEquivalentTo(browse.References);
    }

    [Test]
    public async Task MissingTargetHonorsBrowseMasksAndClassFilters()
    {
        NodeId folder = ReferenceNodeId("References_HasMissingTarget");
        BrowseResponse response = await Session.BrowseAsync(null, null, 0,
            [
                new BrowseDescription
                {
                    NodeId = folder,
                    BrowseDirection = BrowseDirection.Forward,
                    ReferenceTypeId = ReferenceTypeIds.Organizes,
                    NodeClassMask = (uint)NodeClass.Object,
                    ResultMask = (uint)BrowseResultMask.All,
                },
                new BrowseDescription
                {
                    NodeId = folder,
                    BrowseDirection = BrowseDirection.Forward,
                    ReferenceTypeId = ReferenceTypeIds.Organizes,
                    NodeClassMask = (uint)NodeClass.Variable,
                    ResultMask = (uint)BrowseResultMask.All,
                },
                new BrowseDescription
                {
                    NodeId = folder,
                    BrowseDirection = BrowseDirection.Forward,
                    ReferenceTypeId = ReferenceTypeIds.Organizes,
                    ResultMask = 0,
                },
            ], CancellationToken.None).ConfigureAwait(false);

        response.Results.Should().OnlyContain(result => result.StatusCode == StatusCodes.Good);
        response.Results[0].References.Should().ContainSingle()
            .Which.NodeId.Should().Be(new ExpandedNodeId(ReferenceNodeId("References_HasMissingTarget_MissingTarget")));
        response.Results[1].References.Should().ContainSingle()
            .Which.NodeId.Should().Be(new ExpandedNodeId(ReferenceNodeId("References_HasMissingTarget_HealthyValue")));
        response.Results[2].References.Should().HaveCount(2);
        foreach (ReferenceDescription reference in response.Results[2].References)
        {
            NodeId.IsNull(reference.ReferenceTypeId).Should().BeTrue();
            reference.NodeClass.Should().Be(NodeClass.Unspecified);
            QualifiedName.IsNull(reference.BrowseName).Should().BeTrue();
            reference.DisplayName?.Text.Should().BeNullOrEmpty();
            NodeId.IsNull(reference.TypeDefinition).Should().BeTrue();
        }
    }

    [Test]
    public async Task OrganizesCycleReturnsBothDirectionsAndAReadableLeaf()
    {
        NodeId folder = ReferenceNodeId("References_HasOrganizesCycle");
        NodeId first = ReferenceNodeId("References_HasOrganizesCycle_A");
        NodeId second = ReferenceNodeId("References_HasOrganizesCycle_B");
        BrowseResult entry = await BrowseAsync(folder).ConfigureAwait(false);

        entry.StatusCode.Should().Be(StatusCodes.Good);
        entry.References.Should().ContainSingle().Which.NodeId.Should().Be(new ExpandedNodeId(first));
        BrowseResult firstPage = await BrowseAsync(first).ConfigureAwait(false);
        firstPage.References.Should().ContainSingle().Which.NodeId.Should().Be(new ExpandedNodeId(second));
        BrowseResult secondPage = await BrowseAsync(second).ConfigureAwait(false);
        secondPage.References.Should().HaveCount(2);
        secondPage.References.Should().ContainSingle(reference => ToNodeId(reference.NodeId) == first);
        (await ReadValueAsync<double>(ReferenceNodeId("References_HasOrganizesCycle_Value"))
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
        inverse.Results[0].References.Should()
            .ContainSingle(reference => ToNodeId(reference.NodeId) == second && !reference.IsForward);
    }

    [Test]
    public async Task DuplicateBrowseNamesReturnDistinctNodesAndBothPathTargets()
    {
        NodeId folder = ReferenceNodeId("References_HasDuplicateBrowseNames");
        NodeId first = ReferenceNodeId("References_HasDuplicateBrowseNames_Device1");
        NodeId second = ReferenceNodeId("References_HasDuplicateBrowseNames_Device2");
        BrowseResult result = await BrowseAsync(folder).ConfigureAwait(false);

        result.StatusCode.Should().Be(StatusCodes.Good);
        result.References.Select(reference => ToNodeId(reference.NodeId))
            .Should().BeEquivalentTo([first, second]);
        result.References.Should().OnlyContain(reference =>
            reference.BrowseName == new QualifiedName("Device", folder.NamespaceIndex)
            && reference.NodeClass == NodeClass.Object);
        result.References.Select(reference => reference.DisplayName.Text)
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
        translated.Results[0].Targets.Select(target => ToNodeId(target.TargetId))
            .Should().BeEquivalentTo([first, second]);
    }

    private NodeId ReferenceNodeId(string identifier) =>
        NodeId.Create(identifier, OpcPlc.Namespaces.OpcPlcReferenceTest, Session.NamespaceUris);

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
public class ReferenceConfigurationsDisabledTests : SimulatorTestsBase
{
    public ReferenceConfigurationsDisabledTests() : base([])
    {
    }

    [Test]
    public async Task DefaultReferenceFolderDoesNotContainTheOptInCases()
    {
        NodeId references = NodeId.Create("References",
            OpcPlc.Namespaces.OpcPlcReferenceTest, Session.NamespaceUris);
        BrowseResponse response = await Session.BrowseAsync(null, null, 0,
            [
                new BrowseDescription
                {
                    NodeId = references,
                    BrowseDirection = BrowseDirection.Forward,
                    ReferenceTypeId = ReferenceTypeIds.Organizes,
                    ResultMask = (uint)BrowseResultMask.All,
                },
            ], CancellationToken.None).ConfigureAwait(false);

        response.Results[0].StatusCode.Should().Be(StatusCodes.Good);
        response.Results[0].References.Should().Contain(reference =>
            reference.DisplayName.Text == "HasForwardReference");
        response.Results[0].References.Should().NotContain(reference =>
            reference.DisplayName.Text == "HasMissingTarget"
            || reference.DisplayName.Text == "HasOrganizesCycle"
            || reference.DisplayName.Text == "HasDuplicateBrowseNames");
    }
}
