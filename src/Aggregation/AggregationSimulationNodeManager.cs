namespace OpcPlc.Aggregation;

using Opc.Ua;
using Opc.Ua.Server;
using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>Simulates independent source outages behind a stable aggregation endpoint.</summary>
public sealed class AggregationSimulationNodeManager : CustomNodeManager2
{
    private const string NamespaceUri = OpcPlc.Namespaces.OpcPlcApplications + "Aggregation";
    private readonly TimeService _timeService;
    private readonly List<Subsystem> _subsystems = [];
    private readonly List<IDisposable> _simulations = [];
    private NodeId _mergedDataId;
    private int _revision;

    public AggregationSimulationNodeManager(
        IServerInternal server, ApplicationConfiguration configuration, TimeService timeService)
        : base(server, configuration,
            [NamespaceUri, NamespaceUri + "/Subsystem1", NamespaceUri + "/Subsystem2", NamespaceUri + "/Subsystem3"])
    {
        _timeService = timeService;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (IDisposable simulation in _simulations)
            {
                simulation.Dispose();
            }

            _simulations.Clear();
        }

        base.Dispose(disposing);
    }

    public override void CreateAddressSpace(IDictionary<NodeId, IList<IReference>> externalReferences)
    {
        lock (Lock)
        {
            FolderState root = CreateFolder(null, "AggregationSimulation", "AggregationSimulation");
            root.AddReference(ReferenceTypeIds.Organizes, true, ObjectIds.ObjectsFolder);
            if (!externalReferences.TryGetValue(ObjectIds.ObjectsFolder, out IList<IReference> references))
            {
                externalReferences[ObjectIds.ObjectsFolder] = references = new List<IReference>();
            }

            references.Add(new NodeStateReference(ReferenceTypeIds.Organizes, false, root.NodeId));
            FolderState sources = CreateFolder(root, "Sources", "Sources");
            FolderState merged = CreateFolder(root, "MergedData", "MergedData");
            _mergedDataId = merged.NodeId;
            merged.OnCreateBrowser = CreateMergedBrowser;

            for (int id = 1; id <= 3; id++)
            {
                FolderState source = CreateFolder(sources, $"Subsystem{id}", $"Subsystem{id}");
                FolderState data = CreateFolder(source, $"Subsystem{id}.Data", "Data");
                var subsystem = new Subsystem {
                    NamespaceIndex = NamespaceIndexes[id],
                    DataId = data.NodeId,
                    Status = CreateVariable(source, $"Subsystem{id}.ConnectionStatus", "ConnectionStatus",
                        DataTypeIds.StatusCode, new StatusCode(StatusCodes.Good), NamespaceIndex),
                };
                _subsystems.Add(subsystem);
                data.OnCreateBrowser = CreateSourceBrowser;

                var deviceType = new BaseObjectTypeState {
                    NodeId = new NodeId("DeviceType", subsystem.NamespaceIndex),
                    BrowseName = new QualifiedName("DeviceType", subsystem.NamespaceIndex),
                    DisplayName = "DeviceType",
                    SuperTypeId = ObjectTypeIds.BaseObjectType,
                    OnCreateBrowser = CreateSourceBrowser,
                };
                AddPredefinedNode(SystemContext, deviceType);
                var device = new BaseObjectState(data) {
                    NodeId = new NodeId("Device", subsystem.NamespaceIndex),
                    BrowseName = new QualifiedName("Device", subsystem.NamespaceIndex),
                    DisplayName = $"Subsystem {id} device",
                    ReferenceTypeId = ReferenceTypeIds.Organizes,
                    TypeDefinitionId = deviceType.NodeId,
                    OnCreateBrowser = CreateSourceBrowser,
                };
                data.AddChild(device);
                merged.AddReference(ReferenceTypeIds.Organizes, false, device.NodeId);
                BaseDataVariableState temperature = CreateVariable(device, "Device.Temperature", "Temperature", DataTypeIds.Double,
                    20.0 + id, subsystem.NamespaceIndex);
                var unit = new PropertyState<string>(temperature) {
                    NodeId = new NodeId("Device.Temperature.Unit", subsystem.NamespaceIndex),
                    BrowseName = new QualifiedName("Unit", subsystem.NamespaceIndex),
                    DisplayName = "Unit",
                    ReferenceTypeId = ReferenceTypeIds.HasProperty,
                    TypeDefinitionId = VariableTypeIds.PropertyType,
                    DataType = DataTypeIds.String,
                    ValueRank = ValueRanks.Scalar,
                    AccessLevel = AccessLevels.CurrentRead,
                    UserAccessLevel = AccessLevels.CurrentRead,
                    Value = "degC",
                    OnCreateBrowser = CreateSourceBrowser,
                    OnSimpleReadValue = ReadSourceValue,
                };
                temperature.AddChild(unit);
                subsystem.Variables.Add(unit);
                CreateVariable(device, "Device.Pressure", "Pressure", DataTypeIds.Double,
                    100.0 + id, subsystem.NamespaceIndex);
                CreateVariable(device, "Device.Running", "Running", DataTypeIds.Boolean,
                    true, subsystem.NamespaceIndex);
                CreateVariable(device, "Device.StaticValue", "StaticValue", DataTypeIds.Double,
                    42.0, subsystem.NamespaceIndex);
            }

            MethodState setAvailability = CreateMethod(root, "SetAvailability");
            setAvailability.InputArguments = new PropertyState<Argument[]>(setAvailability) {
                NodeId = new NodeId("SetAvailability.InputArguments", NamespaceIndex),
                BrowseName = BrowseNames.InputArguments,
                DisplayName = BrowseNames.InputArguments,
                TypeDefinitionId = VariableTypeIds.PropertyType,
                ReferenceTypeId = ReferenceTypeIds.HasProperty,
                DataType = DataTypeIds.Argument,
                ValueRank = ValueRanks.OneDimension,
                Value =
                [
                    new Argument { Name = "Subsystem1Available", DataType = DataTypeIds.Boolean, ValueRank = ValueRanks.Scalar },
                    new Argument { Name = "Subsystem2Available", DataType = DataTypeIds.Boolean, ValueRank = ValueRanks.Scalar },
                    new Argument { Name = "Subsystem3Available", DataType = DataTypeIds.Boolean, ValueRank = ValueRanks.Scalar },
                ],
            };
            setAvailability.OnCallMethod = SetAvailability;
            CreateMethod(root, "Reset").OnCallMethod = Reset;
            AddPredefinedNode(SystemContext, root);

            foreach (Subsystem subsystem in _subsystems)
            {
                StartSimulation<double>(subsystem, "Device.Temperature", value => value >= 30.0 ? 20.0 : value + 0.25);
                StartSimulation<double>(subsystem, "Device.Pressure", value => value >= 110.0 ? 100.0 : value + 0.5);
                StartSimulation<bool>(subsystem, "Device.Running", value => !value);
            }
        }
    }

    private void StartSimulation<T>(Subsystem subsystem, string identifier, Func<T, T> update)
    {
        var variable = FindPredefinedNode<BaseDataVariableState>(new NodeId(identifier, subsystem.NamespaceIndex));
        var simulation = new SimulatedVariableNode<T>(SystemContext, variable, _timeService);
        _simulations.Add(simulation);
        simulation.Start(update, 1000);
    }

    public override void Browse(
        OperationContext context, ref ContinuationPoint continuationPoint, IList<ReferenceDescription> references)
    {
        lock (Lock)
        {
            NodeHandle handle = IsHandleInNamespace(continuationPoint.NodeToBrowse);
            Subsystem subsystem = FindSubsystem(handle?.NodeId);
            bool merged = handle?.NodeId == _mergedDataId && BrowsesSourceObjects(continuationPoint);
            if (merged || subsystem is not null)
            {
                int revision = merged ? _revision : subsystem.Revision;
                if (continuationPoint.Data is null)
                {
                    continuationPoint.Index = revision;
                }
                else if (continuationPoint.Index != revision)
                {
                    continuationPoint.Dispose();
                    continuationPoint = null;
                    throw new ServiceResultException(StatusCodes.BadContinuationPointInvalid);
                }
            }

            base.Browse(context, ref continuationPoint, references);
            if (merged && continuationPoint is null && _subsystems.Any(source => !source.Available))
            {
                throw new ServiceResultException(StatusCodes.UncertainNotAllNodesAvailable);
            }
        }
    }

    public override void Read(
        OperationContext context, double maxAge, IList<ReadValueId> nodesToRead,
        IList<DataValue> values, IList<ServiceResult> errors)
    {
        lock (Lock)
        {
            for (int index = 0; index < nodesToRead.Count; index++)
            {
                ReadValueId request = nodesToRead[index];
                if (!request.Processed && FindSubsystem(request.NodeId) is { Available: false })
                {
                    request.Processed = true;
                    values[index] = new DataValue {
                        StatusCode = StatusCodes.BadNoCommunication,
                        ServerTimestamp = _timeService.UtcNow(),
                    };
                    errors[index] = StatusCodes.BadNoCommunication;
                }
            }

            base.Read(context, maxAge, nodesToRead, values, errors);
        }
    }

    public override void Write(OperationContext context, IList<WriteValue> nodesToWrite, IList<ServiceResult> errors)
    {
        lock (Lock)
        {
            for (int index = 0; index < nodesToWrite.Count; index++)
            {
                WriteValue request = nodesToWrite[index];
                if (!request.Processed && FindSubsystem(request.NodeId) is { Available: false })
                {
                    request.Processed = true;
                    errors[index] = StatusCodes.BadNoCommunication;
                }
            }

            base.Write(context, nodesToWrite, errors);
        }
    }

    private bool BrowsesSourceObjects(ContinuationPoint point)
    {
        return point.BrowseDirection != BrowseDirection.Inverse &&
            (point.NodeClassMask == 0 || (point.NodeClassMask & (uint)NodeClass.Object) != 0) &&
            (NodeId.IsNull(point.ReferenceTypeId) || point.ReferenceTypeId == ReferenceTypeIds.Organizes ||
             (point.IncludeSubtypes && Server.TypeTree.IsTypeOf(ReferenceTypeIds.Organizes, point.ReferenceTypeId)));
    }

    private AvailableSourcesBrowser CreateMergedBrowser(
        ISystemContext context, NodeState node, ViewDescription view, NodeId referenceType,
        bool includeSubtypes, BrowseDirection direction, QualifiedName browseName,
        IEnumerable<IReference> additionalReferences, bool internalOnly)
    {
        return new AvailableSourcesBrowser(context, view, referenceType, includeSubtypes, direction,
            browseName, additionalReferences, internalOnly,
            _subsystems.Where(source => !source.Available).Select(source => source.NamespaceIndex).ToHashSet());
    }

    private NodeBrowser CreateSourceBrowser(
        ISystemContext context, NodeState node, ViewDescription view, NodeId referenceType,
        bool includeSubtypes, BrowseDirection direction, QualifiedName browseName,
        IEnumerable<IReference> additionalReferences, bool internalOnly)
    {
        if (!internalOnly && FindSubsystem(node.NodeId) is { Available: false })
        {
            throw new ServiceResultException(StatusCodes.BadCommunicationError);
        }

        return null;
    }

    private Subsystem FindSubsystem(NodeId nodeId)
    {
        return nodeId is null ? null : _subsystems.Find(source =>
            source.NamespaceIndex == nodeId.NamespaceIndex || source.DataId == nodeId);
    }

    private ServiceResult SetAvailability(
        ISystemContext context, MethodState method, IList<object> inputArguments, IList<object> outputArguments)
    {
        if (inputArguments.Count != 3 ||
            inputArguments[0] is not bool subsystem1 ||
            inputArguments[1] is not bool subsystem2 ||
            inputArguments[2] is not bool subsystem3)
        {
            return StatusCodes.BadInvalidArgument;
        }

        lock (Lock)
        {
            SetAvailable(_subsystems[0], subsystem1);
            SetAvailable(_subsystems[1], subsystem2);
            SetAvailable(_subsystems[2], subsystem3);
        }

        return ServiceResult.Good;
    }

    private ServiceResult Reset(
        ISystemContext context, MethodState method, IList<object> inputArguments, IList<object> outputArguments)
    {
        lock (Lock)
        {
            foreach (Subsystem subsystem in _subsystems)
            {
                SetAvailable(subsystem, true);
            }
        }

        return ServiceResult.Good;
    }

    private void SetAvailable(Subsystem subsystem, bool available)
    {
        if (subsystem.Available == available)
        {
            return;
        }

        subsystem.Available = available;
        subsystem.Revision++;
        _revision++;
        subsystem.Status.Value = new StatusCode(available ? StatusCodes.Good : StatusCodes.BadNoCommunication);
        subsystem.Status.Timestamp = _timeService.UtcNow();
        subsystem.Status.ClearChangeMasks(SystemContext, false);
        foreach (BaseVariableState variable in subsystem.Variables)
        {
            variable.StatusCode = available ? StatusCodes.Good : StatusCodes.BadNoCommunication;
            variable.Timestamp = _timeService.UtcNow();
            variable.ClearChangeMasks(SystemContext, false);
        }
    }

    private FolderState CreateFolder(NodeState parent, string identifier, string name)
    {
        var folder = new FolderState(parent) {
            NodeId = new NodeId(identifier, NamespaceIndex),
            BrowseName = new QualifiedName(name, NamespaceIndex),
            DisplayName = name,
            ReferenceTypeId = ReferenceTypeIds.Organizes,
            TypeDefinitionId = ObjectTypeIds.FolderType,
        };
        parent?.AddChild(folder);
        return folder;
    }

    private BaseDataVariableState CreateVariable(
        NodeState parent, string identifier, string name, NodeId dataType, object value, ushort namespaceIndex)
    {
        var variable = new BaseDataVariableState(parent) {
            NodeId = new NodeId(identifier, namespaceIndex),
            BrowseName = new QualifiedName(name, namespaceIndex),
            DisplayName = name,
            ReferenceTypeId = ReferenceTypeIds.HasComponent,
            TypeDefinitionId = VariableTypeIds.BaseDataVariableType,
            DataType = dataType,
            ValueRank = ValueRanks.Scalar,
            AccessLevel = namespaceIndex == NamespaceIndex ? AccessLevels.CurrentRead : AccessLevels.CurrentReadOrWrite,
            UserAccessLevel = namespaceIndex == NamespaceIndex ? AccessLevels.CurrentRead : AccessLevels.CurrentReadOrWrite,
            Value = value,
            StatusCode = StatusCodes.Good,
            Timestamp = _timeService.UtcNow(),
            OnCreateBrowser = CreateSourceBrowser,
        };
        variable.OnSimpleReadValue = ReadSourceValue;
        FindSubsystem(variable.NodeId)?.Variables.Add(variable);
        parent.AddChild(variable);
        return variable;
    }

    private ServiceResult ReadSourceValue(ISystemContext context, NodeState node, ref object value)
    {
        if (FindSubsystem(node.NodeId) is { Available: false })
        {
            value = null;
            return StatusCodes.BadNoCommunication;
        }

        return ServiceResult.Good;
    }

    private MethodState CreateMethod(NodeState parent, string name)
    {
        var method = new MethodState(parent) {
            NodeId = new NodeId(name, NamespaceIndex),
            BrowseName = new QualifiedName(name, NamespaceIndex),
            DisplayName = name,
            ReferenceTypeId = ReferenceTypeIds.HasComponent,
            Executable = true,
            UserExecutable = true,
        };
        parent.AddChild(method);
        return method;
    }

    private sealed class Subsystem
    {
        public ushort NamespaceIndex { get; init; }
        public NodeId DataId { get; init; }
        public BaseDataVariableState Status { get; init; }
        public List<BaseVariableState> Variables { get; } = [];
        public volatile bool Available = true;
        public int Revision { get; set; }
    }

    private sealed class AvailableSourcesBrowser(
        ISystemContext context, ViewDescription view, NodeId referenceType, bool includeSubtypes,
        BrowseDirection direction, QualifiedName browseName, IEnumerable<IReference> additionalReferences,
        bool internalOnly, HashSet<ushort> unavailableNamespaces)
        : NodeBrowser(context, view, referenceType, includeSubtypes, direction, browseName,
            additionalReferences, internalOnly)
    {
        public override IReference Next()
        {
            IReference reference = base.Next();
            while (reference is not null && !reference.TargetId.IsAbsolute &&
                unavailableNamespaces.Contains(reference.TargetId.NamespaceIndex))
            {
                reference = base.Next();
            }

            return reference;
        }
    }
}
