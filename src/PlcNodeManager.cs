namespace OpcPlc;

using Microsoft.Extensions.Logging;
using Opc.Ua;
using Opc.Ua.Server;
using OpcPlc.Configuration;
using OpcPlc.PluginNodes.Models;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;

public partial class PlcNodeManager : AsyncCustomNodeManager
{
    private readonly OpcPlcConfiguration _config;
    private readonly ImmutableList<IPluginNodes> _pluginNodes;
    private readonly ILogger _logger;

    public PlcNodeManager(IServerInternal server, OpcPlcConfiguration config, ApplicationConfiguration appConfig, TimeService timeService, PlcSimulation plcSimulation, ImmutableList<IPluginNodes> pluginNodes, ILogger logger)
        : base(server, appConfig, [Namespaces.OpcPlcApplications, Namespaces.OpcPlcBoiler, Namespaces.OpcPlcBoilerInstance,])
    {
        _config = config;
        _timeService = timeService;
        PlcSimulationInstance = plcSimulation;
        _pluginNodes = pluginNodes;
        _logger = logger;
        SystemContext.NodeIdFactory = this;
        SystemContext.EncodeableFactory = Server.Factory;
    }

    public PlcSimulation PlcSimulationInstance { get; }

    /// <summary>
    /// Creates the NodeId for the specified node.
    /// </summary>
    public override NodeId New(ISystemContext context, NodeState node)
    {
        return node is BaseInstanceState instance &&
               instance.Parent != null &&
               instance.Parent.NodeId.TryGetValue(out string id)
                  ? new NodeId(id + "_" + instance.SymbolicName, instance.Parent.NodeId.NamespaceIndex)
                  : node.NodeId;
    }

    /// <summary>
    /// Does any initialization required before the address space can be used.
    /// </summary>
    /// <remarks>
    /// The externalReferences is an out parameter that allows the node manager to link to nodes
    /// in other node managers. For example, the 'Objects' node is managed by the CoreNodeManager and
    /// should have a reference to the root folder node(s) exposed by this node manager.
    /// </remarks>
    public override async ValueTask CreateAddressSpaceAsync(
        IDictionary<NodeId, IList<IReference>> externalReferences,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!externalReferences.TryGetValue(ObjectIds.ObjectsFolder, out IList<IReference> references))
        {
            externalReferences[ObjectIds.ObjectsFolder] = references = new List<IReference>();
        }

        _externalReferences = externalReferences;

        FolderState root = CreateFolder(parent: null, _config.ProgramName, _config.ProgramName, NamespaceType.OpcPlcApplications);
        root.AddReference(ReferenceTypeIds.Organizes, isInverse: true, ObjectIds.ObjectsFolder);
        references.Add(new NodeStateReference(ReferenceTypeIds.Organizes, isInverse: false, root.NodeId));
        root.EventNotifier = EventNotifiers.SubscribeToEvents;
        await AddRootNotifierAsync(root, cancellationToken).ConfigureAwait(false);

        try
        {
            FolderState telemetryFolder = CreateFolder(root, "Telemetry", "Telemetry", NamespaceType.OpcPlcApplications);
            FolderState methodsFolder = CreateFolder(root, "Methods", "Methods", NamespaceType.OpcPlcApplications);

            foreach (var plugin in _pluginNodes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await plugin.AddToAddressSpaceAsync(telemetryFolder, methodsFolder, this, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogErrorCreatingAddressSpace(e);
            throw;
        }

        await AddPredefinedNodeAsync(SystemContext, root, PredefinedNodeRegistration.TopLevel, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Registers a top-level node and links it under the DI DeviceSet folder (Objects/DeviceSet)
    /// using an Organizes reference, so DI-aware clients discover it via the standard device
    /// topology instead of the application's Telemetry folder. The DeviceSet node is owned by the
    /// DI node manager, therefore the forward (DeviceSet -> node) reference is supplied via
    /// externalReferences, which the MasterNodeManager applies to the DI node manager.
    /// Must be called during <see cref="CreateAddressSpaceAsync"/> while externalReferences is available.
    /// </summary>
    public void AddNodeToDeviceSet(NodeState node)
    {
        ushort diNamespaceIndex = (ushort)Server.NamespaceUris.GetIndex(Namespaces.DI);
        var deviceSetNodeId = new NodeId(RuntimeModelIds.Di.Objects.DeviceSet, diNamespaceIndex);

        if (!_externalReferences.TryGetValue(deviceSetNodeId, out IList<IReference> references))
        {
            _externalReferences[deviceSetNodeId] = references = new List<IReference>();
        }

        // Forward reference: DeviceSet -> node.
        references.Add(new NodeStateReference(ReferenceTypeIds.Organizes, isInverse: false, node.NodeId));

        // Inverse reference: node -> DeviceSet.
        node.AddReference(ReferenceTypeIds.Organizes, isInverse: true, deviceSetNodeId);

        AddPredefinedNodeSynchronously(node);
    }

    /// <summary>
    /// Registers a top-level node and links it directly under the standard Objects folder using an
    /// Organizes reference. Must be called during <see cref="CreateAddressSpaceAsync"/> while external
    /// references are available.
    /// </summary>
    public void AddNodeToObjects(NodeState node)
    {
        if (!_externalReferences.TryGetValue(ObjectIds.ObjectsFolder, out IList<IReference> references))
        {
            _externalReferences[ObjectIds.ObjectsFolder] = references = new List<IReference>();
        }

        references.Add(new NodeStateReference(ReferenceTypeIds.Organizes, isInverse: false, node.NodeId));
        node.AddReference(ReferenceTypeIds.Organizes, isInverse: true, ObjectIds.ObjectsFolder);

        AddPredefinedNodeSynchronously(node);
    }

    /// <summary>
    /// Links an already-registered node under the DI DeviceSet folder (Objects/DeviceSet) using an
    /// additional Organizes reference, without changing its existing parent. Unlike
    /// <see cref="AddNodeToDeviceSet"/>, this does NOT reparent the node and does NOT call
    /// AddPredefinedNode, so the node keeps its original location (e.g. the Boilers folder) and
    /// simply becomes additionally reachable via the standard DI device topology.
    /// The node's NodeId, namespace and BrowseName are unchanged.
    /// Must be called during <see cref="CreateAddressSpaceAsync"/> while externalReferences is available.
    /// </summary>
    public void LinkNodeToDeviceSet(NodeState node)
    {
        ushort diNamespaceIndex = (ushort)Server.NamespaceUris.GetIndex(Namespaces.DI);
        var deviceSetNodeId = new NodeId(RuntimeModelIds.Di.Objects.DeviceSet, diNamespaceIndex);

        if (!_externalReferences.TryGetValue(deviceSetNodeId, out IList<IReference> references))
        {
            _externalReferences[deviceSetNodeId] = references = new List<IReference>();
        }

        // Forward reference: DeviceSet -> node. The inverse (node -> DeviceSet) is intentionally
        // omitted to avoid a second hierarchical parent path; the node remains primarily owned by
        // its existing parent folder.
        references.Add(new NodeStateReference(ReferenceTypeIds.Organizes, isInverse: false, node.NodeId));
    }

    public SimulatedVariableNode<T> CreateVariableNode<T>(BaseDataVariableState variable)
    {
        return new SimulatedVariableNode<T>(SystemContext, variable, _timeService);
    }

    /// <summary>
    /// Creates a new folder.
    /// </summary>
    public FolderState CreateFolder(NodeState parent, string path, string name, NamespaceType namespaceType)
    {
        var existingFolder = parent?.FindChildBySymbolicName(SystemContext, name);
        if (existingFolder != null)
        {
            return (FolderState)existingFolder;
        }

        ushort namespaceIndex = NamespaceIndexes[(int)namespaceType];

        var folder = new FolderState(parent) {
            SymbolicName = name,
            ReferenceTypeId = ReferenceTypeIds.Organizes,
            TypeDefinitionId = ObjectTypeIds.FolderType,
            NodeId = new NodeId(path, namespaceIndex),
            BrowseName = new QualifiedName(path, namespaceIndex),
            DisplayName = new LocalizedText("en", name),
            WriteMask = AttributeWriteMask.None,
            UserWriteMask = AttributeWriteMask.None,
            EventNotifier = EventNotifiers.None,
        };

        parent?.AddChild(folder);

        return folder;
    }

    /// <summary>
    /// Creates a new extended variable.
    /// </summary>
    public BaseDataVariableState CreateBaseVariable(NodeState parent, dynamic path, string name, NodeId dataType, int valueRank, byte accessLevel, string description, NamespaceType namespaceType, bool randomize, object stepSizeValue, object minTypeValue, object maxTypeValue, object defaultValue = null)
    {
        var baseDataVariableState = new BaseDataVariableStateExtended(parent, randomize, stepSizeValue, minTypeValue, maxTypeValue) {
            SymbolicName = name,
            ReferenceTypeId = ReferenceTypeIds.Organizes,
            TypeDefinitionId = VariableTypeIds.BaseDataVariableType,
        };

        return CreateBaseVariable(baseDataVariableState, parent, path, name, dataType, valueRank, accessLevel, description, namespaceType, defaultValue);
    }

    /// <summary>
    /// Creates a new variable.
    /// </summary>
    public BaseDataVariableState CreateBaseVariable(NodeState parent, dynamic path, string name, NodeId dataType, int valueRank, byte accessLevel, string description, NamespaceType namespaceType, object defaultValue = null)
    {
        var baseDataVariableState = new BaseDataVariableState(parent) {
            SymbolicName = name,
            ReferenceTypeId = ReferenceTypeIds.Organizes,
            TypeDefinitionId = VariableTypeIds.BaseDataVariableType,
        };

        return CreateBaseVariable(baseDataVariableState, parent, path, name, dataType, valueRank, accessLevel, description, namespaceType, defaultValue);
    }

    /// <summary>
    /// Creates a new method.
    /// </summary>
    public MethodState CreateMethod(NodeState parent, string path, string name, string description, NamespaceType namespaceType)
    {
        ushort namespaceIndex = NamespaceIndexes[(int)namespaceType];

        var method = new MethodState(parent) {
            SymbolicName = name,
            ReferenceTypeId = ReferenceTypeIds.HasComponent,
            NodeId = new NodeId(path, namespaceIndex),
            BrowseName = new QualifiedName(path, namespaceIndex),
            DisplayName = new LocalizedText("en", name),
            WriteMask = AttributeWriteMask.None,
            UserWriteMask = AttributeWriteMask.None,
            Executable = true,
            UserExecutable = true,
            Description = new LocalizedText(description),
        };

        parent?.AddChild(method);

        return method;
    }

    /// <summary>
    /// Registers a node as a root notifier for event subscriptions.
    /// </summary>
    public void RegisterRootNotifier(NodeState notifier)
    {
        AddRootNotifierSynchronously(notifier);
    }

    private BaseDataVariableState CreateBaseVariable(BaseDataVariableState baseDataVariableState, NodeState parent, dynamic path, string name, NodeId dataType, int valueRank, byte accessLevel, string description, NamespaceType namespaceType, object defaultValue = null)
    {
        ushort namespaceIndex = NamespaceIndexes[(int)namespaceType];

        if (path is uint or long)
        {
            baseDataVariableState.NodeId = new NodeId((uint)path, namespaceIndex);
            baseDataVariableState.BrowseName = new QualifiedName(((uint)path).ToString(), namespaceIndex);
        }
        else if (path is string)
        {
            baseDataVariableState.NodeId = new NodeId((string)path, namespaceIndex);
            baseDataVariableState.BrowseName = new QualifiedName((string)path, namespaceIndex);
        }
        else
        {
            LogNodeIdType(path.GetType().ToString());
            baseDataVariableState.NodeId = (object)path switch
            {
                Guid guid => new NodeId(guid, namespaceIndex),
                byte[] identifier => new NodeId((ByteString)identifier, namespaceIndex),
                ByteString identifier => new NodeId(identifier, namespaceIndex),
                _ => throw new ArgumentException("Unsupported node identifier type.", nameof(path))
            };
            baseDataVariableState.BrowseName = new QualifiedName(name, namespaceIndex);
        }

        baseDataVariableState.DisplayName = new LocalizedText("en", name);
        baseDataVariableState.WriteMask = AttributeWriteMask.DisplayName | AttributeWriteMask.Description;
        baseDataVariableState.UserWriteMask = AttributeWriteMask.DisplayName | AttributeWriteMask.Description;
        baseDataVariableState.DataType = dataType;
        baseDataVariableState.ValueRank = valueRank;
        baseDataVariableState.AccessLevel = accessLevel;
        baseDataVariableState.UserAccessLevel = accessLevel;
        baseDataVariableState.Historizing = false;
        object initialValue = defaultValue ?? TypeInfo.GetDefaultValue(dataType, valueRank, Server.TypeTree);
        baseDataVariableState.Value = initialValue is byte[] bytes &&
            dataType == DataTypeIds.ByteString && valueRank == ValueRanks.Scalar
                ? Variant.From((ByteString)bytes)
                : VariantHelper.CastFrom(initialValue);
        baseDataVariableState.StatusCode = StatusCodes.Good;
        baseDataVariableState.Timestamp = _timeService.UtcNow();
        baseDataVariableState.Description = new LocalizedText(description);

        if (valueRank == ValueRanks.OneDimension)
        {
            baseDataVariableState.ArrayDimensions = [0];
        }
        else if (valueRank == ValueRanks.TwoDimensions)
        {
            baseDataVariableState.ArrayDimensions = [0, 0];
        }

        parent?.AddChild(baseDataVariableState);

        return baseDataVariableState;
    }

    /// <summary>
    /// Loads a predefined node set by using the specified handler.
    /// </summary>
    public async ValueTask LoadPredefinedNodesAsync(
        Func<ISystemContext, NodeStateCollection> loadPredefinedNodesHandler,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        NodeStateCollection nodes = loadPredefinedNodesHandler(SystemContext);
        foreach (NodeState node in nodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await AddPredefinedNodeAsync(SystemContext, node, PredefinedNodeRegistration.TopLevel, cancellationToken).ConfigureAwait(false);
        }

        await AddReverseReferencesAsync(_externalReferences, cancellationToken).ConfigureAwait(false);
    }

    private readonly TimeService _timeService;
    private IDictionary<NodeId, IList<IReference>> _externalReferences;

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Error creating address space")]
    partial void LogErrorCreatingAddressSpace(Exception exception);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "NodeId type is {NodeIdType}")]
    partial void LogNodeIdType(string nodeIdType);
}
