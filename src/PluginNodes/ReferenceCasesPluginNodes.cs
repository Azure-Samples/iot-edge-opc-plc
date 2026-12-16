namespace OpcPlc.PluginNodes;

using Microsoft.Extensions.Logging;
using Opc.Ua;
using OpcPlc.PluginNodes.Models;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Static reference cases for client testing, exposed directly under the OPC UA Objects folder.
/// </summary>
public class ReferenceCasesPluginNodes(TimeService timeService, ILogger logger)
    : PluginNodeBase(timeService, logger), IPluginNodes
{
    private bool _isEnabled;

    public void AddOptions(Mono.Options.OptionSet optionSet)
    {
        optionSet.Add(
            "referencecases",
            $"add static reference cases to address space.\nDefault: {_isEnabled}",
            (string s) => _isEnabled = s is not null);
    }

    public ValueTask AddToAddressSpaceAsync(
        FolderState telemetryFolder,
        FolderState methodsFolder,
        PlcNodeManager plcNodeManager,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_isEnabled)
        {
            AddNodes(plcNodeManager);
        }

        return ValueTask.CompletedTask;
    }

    public void StartSimulation()
    {
        // Values are static.
    }

    public void StopSimulation()
    {
        // No simulation to stop.
    }

    private void AddNodes(PlcNodeManager plcNodeManager)
    {
        ushort namespaceIndex = plcNodeManager.NamespaceIndexes[(int)NamespaceType.OpcPlcApplications];
        FolderState root = CreateFolder(null, "ReferenceCases", "ReferenceCases", namespaceIndex);
        root.Description = new LocalizedText("Static reference cases for client testing.");

        FolderState missingFolder = CreateFolder(
            root, "ReferenceCases_HasMissingTarget", "HasMissingTarget", namespaceIndex);
        CreateValue(missingFolder, "ReferenceCases_HasMissingTarget_HealthyValue", "HealthyValue", 42.0,
            ReferenceTypeIds.Organizes);
        BaseObjectState missingTarget = CreateObject(
            null, "ReferenceCases_HasMissingTarget_MissingTarget", "MissingTarget", namespaceIndex);
        missingFolder.AddReferences([new NodeStateReference(ReferenceTypeIds.Organizes, false, missingTarget)]);

        FolderState cycleFolder = CreateFolder(
            root, "ReferenceCases_HasOrganizesCycle", "HasOrganizesCycle", namespaceIndex);
        FolderState first = CreateFolder(cycleFolder, "ReferenceCases_HasOrganizesCycle_A", "A", namespaceIndex);
        FolderState second = CreateFolder(first, "ReferenceCases_HasOrganizesCycle_B", "B", namespaceIndex);
        second.AddReference(ReferenceTypeIds.Organizes, false, first.NodeId);
        first.AddReference(ReferenceTypeIds.Organizes, true, second.NodeId);
        CreateValue(second, "ReferenceCases_HasOrganizesCycle_Value", "Value", 42.0, ReferenceTypeIds.Organizes);

        FolderState duplicatesFolder = CreateFolder(
            root, "ReferenceCases_HasDuplicateBrowseNames", "HasDuplicateBrowseNames", namespaceIndex);
        for (int id = 1; id <= 2; id++)
        {
            string identifier = $"ReferenceCases_HasDuplicateBrowseNames_Device{id}";
            BaseObjectState device = CreateObject(duplicatesFolder, identifier, "Device", namespaceIndex);
            device.DisplayName = new LocalizedText("en", $"Device {id}");
            CreateValue(device, identifier + "_Value", "Value", 40.0 + id, ReferenceTypeIds.HasComponent);
        }

        plcNodeManager.AddNodeToObjects(root);
    }

    private static FolderState CreateFolder(NodeState parent, string identifier, string name, ushort namespaceIndex)
    {
        var folder = new FolderState(parent) {
            SymbolicName = identifier,
            ReferenceTypeId = ReferenceTypeIds.Organizes,
            TypeDefinitionId = ObjectTypeIds.FolderType,
            NodeId = new NodeId(identifier, namespaceIndex),
            BrowseName = new QualifiedName(name, namespaceIndex),
            DisplayName = new LocalizedText("en", name),
            WriteMask = AttributeWriteMask.None,
            UserWriteMask = AttributeWriteMask.None,
            EventNotifier = EventNotifiers.None,
        };

        parent?.AddChild(folder);
        return folder;
    }

    private static BaseObjectState CreateObject(NodeState parent, string identifier, string name, ushort namespaceIndex)
    {
        var item = new BaseObjectState(parent) {
            SymbolicName = identifier,
            ReferenceTypeId = ReferenceTypeIds.Organizes,
            TypeDefinitionId = ObjectTypeIds.BaseObjectType,
            NodeId = new NodeId(identifier, namespaceIndex),
            BrowseName = new QualifiedName(name, namespaceIndex),
            DisplayName = new LocalizedText("en", name),
            WriteMask = AttributeWriteMask.None,
            UserWriteMask = AttributeWriteMask.None,
            EventNotifier = EventNotifiers.None,
        };

        parent?.AddChild(item);
        return item;
    }

    private BaseDataVariableState CreateValue(
        NodeState parent, string identifier, string name, double value, NodeId referenceTypeId)
    {
        var variable = new BaseDataVariableState(parent) {
            SymbolicName = identifier,
            ReferenceTypeId = referenceTypeId,
            TypeDefinitionId = VariableTypeIds.BaseDataVariableType,
            NodeId = new NodeId(identifier, parent.NodeId.NamespaceIndex),
            BrowseName = new QualifiedName(name, parent.NodeId.NamespaceIndex),
            DisplayName = new LocalizedText("en", name),
            WriteMask = AttributeWriteMask.None,
            UserWriteMask = AttributeWriteMask.None,
            DataType = DataTypeIds.Double,
            ValueRank = ValueRanks.Scalar,
            AccessLevel = AccessLevels.CurrentRead,
            UserAccessLevel = AccessLevels.CurrentRead,
            Historizing = false,
            Value = value,
            StatusCode = StatusCodes.Good,
            Timestamp = _timeService.UtcNow(),
        };

        parent.AddChild(variable);
        return variable;
    }
}
