namespace OpcPlc.Aggregation;

using Opc.Ua;
using Opc.Ua.Server;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

/// <summary>Simulates independent source outages behind a stable aggregation endpoint.</summary>
public sealed class AggregationSimulationNodeManager : AsyncCustomNodeManager, IBrowseAsyncNodeManager
{
    private const string NamespaceUri = OpcPlc.Namespaces.OpcPlcAggregation;
    internal static readonly ArrayOf<string> SimulationNamespaces =
        [NamespaceUri, NamespaceUri + "/Subsystem1", NamespaceUri + "/Subsystem2", NamespaceUri + "/Subsystem3"];
    private readonly object _stateLock = new();
    private readonly TimeService _timeService;
    private readonly List<Subsystem> _subsystems = [];
    private readonly List<IDisposable> _simulations = [];
    private NodeId _mergedDataId;
    private bool _stopped;

    public AggregationSimulationNodeManager(
        IServerInternal server, ApplicationConfiguration configuration, TimeService timeService)
        : base(server, configuration, SimulationNamespaces.ToArray())
    {
        _timeService = timeService;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopSimulation();
        }

        base.Dispose(disposing);
    }

    public override async ValueTask DeleteAddressSpaceAsync(CancellationToken cancellationToken)
    {
        StopSimulation();
        await base.DeleteAddressSpaceAsync(cancellationToken).ConfigureAwait(false);
    }

    private void StopSimulation()
    {
        lock (_stateLock)
        {
            _stopped = true;
            foreach (IDisposable simulation in _simulations)
            {
                simulation.Dispose();
            }

            _simulations.Clear();
        }
    }

    public override async ValueTask CreateAddressSpaceAsync(
        IDictionary<NodeId, IList<IReference>> externalReferences, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        FolderState root = CreateFolder(null, "AggregationSimulation", "Aggregation");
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
                    DataTypeIds.StatusCode, StatusCodes.Good, NamespaceIndex),
            };
            _subsystems.Add(subsystem);
            data.OnCreateBrowser = CreateSourceBrowser;

            var deviceType = new BaseObjectTypeState {
                NodeId = new NodeId("DeviceType", subsystem.NamespaceIndex),
                BrowseName = new QualifiedName("DeviceType", subsystem.NamespaceIndex),
                DisplayName = new LocalizedText("en", "DeviceType"),
                SuperTypeId = ObjectTypeIds.BaseObjectType,
                OnCreateBrowser = CreateSourceBrowser,
            };
            await AddPredefinedNodeAsync(SystemContext, deviceType, PredefinedNodeRegistration.TopLevel, cancellationToken).ConfigureAwait(false);
            var device = new BaseObjectState(data) {
                NodeId = new NodeId("Device", subsystem.NamespaceIndex),
                BrowseName = new QualifiedName("Device", subsystem.NamespaceIndex),
                DisplayName = new LocalizedText("en", $"Subsystem {id} device"),
                ReferenceTypeId = ReferenceTypeIds.Organizes,
                TypeDefinitionId = deviceType.NodeId,
                OnCreateBrowser = CreateSourceBrowser,
            };
            data.AddChild(device);
            merged.AddReference(ReferenceTypeIds.Organizes, false, device.NodeId);
            BaseDataVariableState temperature = CreateVariable(device, "Device.Temperature", "Temperature", DataTypeIds.Double,
                20.0 + id, subsystem.NamespaceIndex);
            var unit = new PropertyState(temperature) {
                NodeId = new NodeId("Device.Temperature.Unit", subsystem.NamespaceIndex),
                BrowseName = new QualifiedName("Unit", subsystem.NamespaceIndex),
                DisplayName = new LocalizedText("en", "Unit"),
                ReferenceTypeId = ReferenceTypeIds.HasProperty,
                TypeDefinitionId = VariableTypeIds.PropertyType,
                DataType = DataTypeIds.String,
                ValueRank = ValueRanks.Scalar,
                AccessLevel = AccessLevels.CurrentRead,
                UserAccessLevel = AccessLevels.CurrentRead,
                Value = "degC",
                Timestamp = _timeService.UtcNow(),
                OnCreateBrowser = CreateSourceBrowser,
                OnReadValue = ReadSourceValue,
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
        setAvailability.InputArguments = Reference.ReferenceMethodHandlers.CreateArguments(
            setAvailability, true,
            ("Subsystem1Available", DataTypeIds.Boolean),
            ("Subsystem2Available", DataTypeIds.Boolean),
            ("Subsystem3Available", DataTypeIds.Boolean));
        setAvailability.InputArguments.NodeId = new NodeId("SetAvailability.InputArguments", NamespaceIndex);
        setAvailability.OnCallMethod = SetAvailability;
        CreateMethod(root, "Reset").OnCallMethod = Reset;
        await AddPredefinedNodeAsync(SystemContext, root, PredefinedNodeRegistration.TopLevel, cancellationToken).ConfigureAwait(false);

        foreach (Subsystem subsystem in _subsystems)
        {
            StartSimulation<double>(subsystem, "Device.Temperature", value => value >= 30.0 ? 20.0 : value + 0.25);
            StartSimulation<double>(subsystem, "Device.Pressure", value => value >= 110.0 ? 100.0 : value + 0.5);
            StartSimulation<bool>(subsystem, "Device.Running", value => !value);
        }
    }

    private void StartSimulation<T>(Subsystem subsystem, string identifier, Func<T, T> update)
    {
        var variable = FindPredefinedNode<BaseDataVariableState>(new NodeId(identifier, subsystem.NamespaceIndex));
        _simulations.Add(_timeService.NewTimer((_, _) => {
            lock (_stateLock)
            {
                if (_stopped)
                {
                    return;
                }

                variable.Value = VariantHelper.CastFrom(update(variable.Value.CastTo<T>()));
                variable.Timestamp = _timeService.UtcNow();
            }
            variable.ClearChangeMasks(SystemContext, false);
        }, 1000));
    }

    async ValueTask<ContinuationPoint> IBrowseAsyncNodeManager.BrowseAsync(
        OperationContext context, ContinuationPoint continuationPoint, IList<ReferenceDescription> references,
        CancellationToken cancellationToken)
    {
        lock (_stateLock)
        {
            NodeHandle handle = IsHandleInNamespace(continuationPoint.NodeToBrowse);
            if (continuationPoint.Data is null)
            {
                if (handle?.NodeId == _mergedDataId)
                {
                    for (int index = 0; index < _subsystems.Count; index++)
                    {
                        if (!_subsystems[index].Available)
                        {
                            continuationPoint.Index |= 1 << index;
                        }
                    }
                }
            }
        }
        bool incomplete = continuationPoint.Index != 0 && BrowsesSourceObjects(continuationPoint);
        ContinuationPoint next = await base.BrowseAsync(
            context, continuationPoint, references, cancellationToken).ConfigureAwait(false);
        if (incomplete && next is null)
        {
            references.Add(AggregationMasterNodeManager.IncompleteBrowse);
        }

        return next;
    }

    protected override bool IsReferenceInView(
        ServerSystemContext context, ContinuationPoint continuationPoint, IReference reference)
    {
        if (!reference.TargetId.IsAbsolute)
        {
            for (int index = 0; index < _subsystems.Count; index++)
            {
                if ((continuationPoint.Index & (1 << index)) != 0 &&
                    reference.TargetId.NamespaceIndex == _subsystems[index].NamespaceIndex)
                {
                    return false;
                }
            }
        }

        return base.IsReferenceInView(context, continuationPoint, reference);
    }

    private bool BrowsesSourceObjects(ContinuationPoint point)
    {
        return point.BrowseDirection != BrowseDirection.Inverse &&
            (point.NodeClassMask == 0 || (point.NodeClassMask & (uint)NodeClass.Object) != 0) &&
            (point.ReferenceTypeId.IsNull || point.ReferenceTypeId == ReferenceTypeIds.Organizes ||
             (point.IncludeSubtypes && Server.TypeTree.IsTypeOf(ReferenceTypeIds.Organizes, point.ReferenceTypeId)));
    }

    private AvailableSourcesBrowser CreateMergedBrowser(
        ISystemContext context, NodeState node, ViewDescription view, NodeId referenceType,
        bool includeSubtypes, BrowseDirection direction, QualifiedName browseName,
        IEnumerable<IReference> additionalReferences, bool internalOnly)
    {
        if (context is not ServerSystemContext systemContext ||
            systemContext.OperationContext?.RequestType != RequestType.TranslateBrowsePathsToNodeIds)
        {
            return null;
        }

        lock (_stateLock)
        {
            return new AvailableSourcesBrowser(context, view, referenceType, includeSubtypes, direction,
                browseName, additionalReferences, internalOnly,
                _subsystems.Where(source => !source.Available).Select(source => source.NamespaceIndex).ToHashSet());
        }
    }

    private NodeBrowser CreateSourceBrowser(
        ISystemContext context, NodeState node, ViewDescription view, NodeId referenceType,
        bool includeSubtypes, BrowseDirection direction, QualifiedName browseName,
        IEnumerable<IReference> additionalReferences, bool internalOnly)
    {
        bool translating = context is ServerSystemContext systemContext &&
            systemContext.OperationContext?.RequestType == RequestType.TranslateBrowsePathsToNodeIds;
        lock (_stateLock)
        {
            if (!internalOnly && !translating && FindSubsystem(node.NodeId) is { Available: false })
            {
                throw new ServiceResultException(StatusCodes.BadCommunicationError);
            }
        }

        return null;
    }

    private Subsystem FindSubsystem(NodeId nodeId)
    {
        return nodeId.IsNull ? null : _subsystems.Find(source =>
            source.NamespaceIndex == nodeId.NamespaceIndex || source.DataId == nodeId);
    }

    private ServiceResult SetAvailability(
        ISystemContext context, MethodState method, ArrayOf<Variant> inputArguments, List<Variant> outputArguments)
    {
        if (inputArguments.Count != 3 ||
            !inputArguments[0].TryGetValue(out bool subsystem1) ||
            !inputArguments[1].TryGetValue(out bool subsystem2) ||
            !inputArguments[2].TryGetValue(out bool subsystem3))
        {
            return StatusCodes.BadInvalidArgument;
        }

        lock (_stateLock)
        {
            SetAvailable(_subsystems[0], subsystem1);
            SetAvailable(_subsystems[1], subsystem2);
            SetAvailable(_subsystems[2], subsystem3);
        }

        foreach (Subsystem subsystem in _subsystems)
        {
            subsystem.Status.ClearChangeMasks(SystemContext, false);
            foreach (BaseVariableState variable in subsystem.Variables)
            {
                variable.ClearChangeMasks(SystemContext, false);
            }
        }

        return ServiceResult.Good;
    }

    private ServiceResult Reset(
        ISystemContext context, MethodState method, ArrayOf<Variant> inputArguments, List<Variant> outputArguments)
    {
        return SetAvailability(context, method, [true, true, true], outputArguments);
    }

    private void SetAvailable(Subsystem subsystem, bool available)
    {
        if (subsystem.Available == available)
        {
            return;
        }

        subsystem.UnavailableValues = available ? null : subsystem.Variables.ToDictionary(
            variable => variable.NodeId, variable => new DataValue(
                variable.Value, StatusCodes.UncertainNoCommunicationLastUsableValue, variable.Timestamp));
        subsystem.Status.Value = available ? StatusCodes.Good : StatusCodes.BadNoCommunication;
        subsystem.Status.Timestamp = _timeService.UtcNow();
        foreach (BaseVariableState variable in subsystem.Variables)
        {
            variable.UpdateChangeMasks(NodeStateChangeMasks.Value);
        }
    }

    private FolderState CreateFolder(NodeState parent, string identifier, string name)
    {
        var folder = new FolderState(parent) {
            NodeId = new NodeId(identifier, NamespaceIndex),
            BrowseName = new QualifiedName(name, NamespaceIndex),
            DisplayName = new LocalizedText("en", name),
            ReferenceTypeId = ReferenceTypeIds.Organizes,
            TypeDefinitionId = ObjectTypeIds.FolderType,
        };
        parent?.AddChild(folder);
        return folder;
    }

    private AggregationVariableState CreateVariable(
        NodeState parent, string identifier, string name, NodeId dataType, Variant value, ushort namespaceIndex)
    {
        var variable = new AggregationVariableState(parent, _stateLock) {
            NodeId = new NodeId(identifier, namespaceIndex),
            BrowseName = new QualifiedName(name, namespaceIndex),
            DisplayName = new LocalizedText("en", name),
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
        variable.OnReadValue = ReadSourceValue;
        variable.OnSimpleWriteValue = WriteSourceValue;
        FindSubsystem(variable.NodeId)?.Variables.Add(variable);
        parent.AddChild(variable);
        return variable;
    }

    private ServiceResult ReadSourceValue(
        ISystemContext context, NodeState node, NumericRange indexRange, QualifiedName dataEncoding,
        ref Variant value, ref StatusCode statusCode, ref DateTimeUtc sourceTimestamp)
    {
        lock (_stateLock)
        {
            IReadOnlyDictionary<NodeId, DataValue> snapshot = FindSubsystem(node.NodeId)?.UnavailableValues;
            if (snapshot is not null)
            {
                DataValue cached = snapshot[node.NodeId];
                value = cached.WrappedValue;
                statusCode = cached.StatusCode;
                sourceTimestamp = cached.SourceTimestamp;
            }
            else
            {
                var variable = (BaseVariableState)node;
                value = variable.Value;
                statusCode = variable.StatusCode;
                sourceTimestamp = variable.Timestamp;
            }
        }

        ServiceResult result = BaseVariableState.ApplyIndexRangeAndDataEncoding(
            context, indexRange, dataEncoding, ref value);
        if (ServiceResult.IsGood(result) &&
            ((BaseVariableState)node).CopyPolicy is VariableCopyPolicy.CopyOnRead or VariableCopyPolicy.Always)
        {
            value = CoreUtils.Clone(value);
        }

        return result;
    }

    private ServiceResult WriteSourceValue(ISystemContext context, NodeState node, ref Variant value)
    {
        return FindSubsystem(node.NodeId) is { Available: false }
            ? StatusCodes.BadNoCommunication : ServiceResult.Good;
    }

    private MethodState CreateMethod(NodeState parent, string name)
    {
        var method = new MethodState(parent) {
            NodeId = new NodeId(name, NamespaceIndex),
            BrowseName = new QualifiedName(name, NamespaceIndex),
            DisplayName = new LocalizedText("en", name),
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
        public IReadOnlyDictionary<NodeId, DataValue> UnavailableValues;
        public bool Available => UnavailableValues is null;
    }

    private sealed class AggregationVariableState(NodeState parent, object stateLock) : BaseDataVariableState(parent)
    {
        protected override ServiceResult WriteValueAttribute(
            ISystemContext context, NumericRange indexRange, Variant value, StatusCode statusCode,
            DateTimeUtc sourceTimestamp)
        {
            lock (stateLock)
            {
                return base.WriteValueAttribute(context, indexRange, value, statusCode, sourceTimestamp);
            }
        }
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
