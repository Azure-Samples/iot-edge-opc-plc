# WoT-Con (OPC 10100-1) for OPC PLC

A mock-only, server-side implementation of the **OPC UA Web of Things Connectivity
(WoT-Con) companion specification** ([OPC 10100-1 v1.02](https://reference.opcfoundation.org/specs/OPC-10100-1/v1.02/6.3)).
It exposes a `WoTAssetConnectionManagement` entry point on the OPC PLC server,
accepts W3C [Thing Description](https://www.w3.org/TR/wot-thing-description11/)
JSON-LD uploads over the File API, and materializes each TD's properties as OPC UA
Variables linked by `HasWoTComponent` and its actions as OPC UA Methods linked by
`HasComponent`.

This folder is **mock-only**: there is no real southbound protocol —
materialized Variables carry simulated values from
[`WotMockValueGenerator`](./WotMockValueGenerator.cs) and action handlers return
canned outputs. The server advertises a fixed set of [mock protocol
bindings](#mock-protocol-bindings) (simulator, Modbus TCP, HTTP, OPC UA, and an
always-unreachable test binding) that decide which Thing Descriptions and
endpoints it accepts, but none of them opens a real connection. The goal is to
give consumers (Commander, dashboards, integration tests) a spec-compliant
address space to drive against.

The companion spec is gated behind the `--wotcon` CLI flag and is **off by
default**.

## Spec mapping

| OPC 10100-1 § | Member                                               | Status                         | Source                                                                                                                       | Tests                                                                                                                                                                                          |
| ------------- | ---------------------------------------------------- | ------------------------------ | ---------------------------------------------------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| §6.3.1        | `WoTAssetConnectionManagement` (i=31)                | Implemented                    | [`WotConNodeManager.cs`](./WotConNodeManager.cs)                                                                             | [`WotConTests.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.cs)                                                                                                                        |
| §6.3.1        | `SupportedWoTBindings` (i=37, Optional)              | Implemented (mock bindings)    | [`WotConNodeManager.OptionalMembers.cs`](./WotConNodeManager.OptionalMembers.cs), [`WotConBindings.cs`](./WotConBindings.cs) | [`WotConTests.OptionalMembers.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.OptionalMembers.cs)                                                                                        |
| §6.3.2        | `CreateAsset` (i=32 type / i=34 inst.)               | Implemented                    | [`WotConNodeManager.cs`](./WotConNodeManager.cs)                                                                             | [`WotConTests.CreateAsset.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.CreateAsset.cs)                                                                                                |
| §6.3.3        | `DeleteAsset` (i=29 type / i=35 inst.)               | Implemented                    | [`WotConNodeManager.cs`](./WotConNodeManager.cs)                                                                             | [`WotConTests.DeleteAsset.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.DeleteAsset.cs)                                                                                                |
| §6.3.4        | `DiscoverAssets`                                     | Implemented (TD `base`-driven) | [`WotConNodeManager.OptionalMembers.cs`](./WotConNodeManager.OptionalMembers.cs)                                             | [`WotConTests.DiscoverAssets.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.DiscoverAssets.cs)                                                                                          |
| §6.3.5        | `CreateAssetForEndpoint`                             | Implemented (sample TD)        | [`WotConNodeManager.OptionalMembers.cs`](./WotConNodeManager.OptionalMembers.cs), [`WotConSampleThingDescriptions.cs`](./WotConSampleThingDescriptions.cs) | [`WotConTests.OptionalMembers.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.OptionalMembers.cs)                                                                                        |
| §6.3.6        | `ConnectionTest`                                     | Implemented (by URI scheme)    | [`WotConNodeManager.OptionalMembers.cs`](./WotConNodeManager.OptionalMembers.cs)                                             | [`WotConTests.OptionalMembers.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.OptionalMembers.cs)                                                                                        |
| §6.3.7        | `Configuration` / `License`                          | Implemented (SPDX `MIT`)       | [`WotConNodeManager.OptionalMembers.cs`](./WotConNodeManager.OptionalMembers.cs)                                             | [`WotConTests.OptionalMembers.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.OptionalMembers.cs)                                                                                        |
| §6.3.8        | `IWoTAssetType` (i=42) + Property → Variable mapping | Implemented (primitives)       | [`WotConNodeManager.cs`](./WotConNodeManager.cs), [`ThingDescriptionParser.cs`](./ThingDescriptionParser.cs)                 | [`WotConTests.PropertyMaterialization.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.PropertyMaterialization.cs)                                                                        |
| §6.3.9        | Action → Method mapping                              | Implemented (mock handlers)    | [`WotConNodeManager.cs`](./WotConNodeManager.cs), [`ThingDescriptionParser.cs`](./ThingDescriptionParser.cs)                 | [`WotConTests.ActionMaterialization.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.ActionMaterialization.cs)                                                                            |
| §6.3.10       | Per-asset `WoTAssetFileType` + `CloseAndUpdate`      | Implemented                    | [`WotConNodeManager.cs`](./WotConNodeManager.cs)                                                                             | [`WotConTests.CloseAndUpdate.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.CloseAndUpdate.cs), [`WotConTests.BindingValidation.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.BindingValidation.cs), [`WotConTests.WoTFile.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.WoTFile.cs) |
| §6.3.11       | `HasWoTComponent` reference type                     | Implemented                    | [`Opc.Ua.WotCon.NodeSet2.xml`](./Opc.Ua.WotCon.NodeSet2.xml), [`WotConNodeManager.cs`](./WotConNodeManager.cs)               | [`WotConTests.HasWoTComponent.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.HasWoTComponent.cs)                                                                                        |

## Files

### `src/CompanionSpecs/WotCon/` — hand-written

| File                                                                             | Role                                                                                                                                                                                                                                                                                                   |
| -------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| [`WotConNodeManager.cs`](./WotConNodeManager.cs)                                 | Main `CustomNodeManager2` partial: NodeSet load, `Call` override (NodeId remap for type-method calls), `CreateAsset` / `DeleteAsset` handlers, per-asset `WoTAssetFileState` wiring, `CloseAndUpdate` handler, property / action materialization.                                                      |
| [`WotConNodeManager.OptionalMembers.cs`](./WotConNodeManager.OptionalMembers.cs) | Materializes the optional members of `WoTAssetConnectionManagementType` that the NodeSet importer drops (modelling rule `Optional`): `SupportedWoTBindings`, `Configuration` / `License`, `DiscoverAssets`, `CreateAssetForEndpoint`, `ConnectionTest`. Also hosts `ValidateThingDescriptionBindings`. |
| [`ThingDescriptionParser.cs`](./ThingDescriptionParser.cs)                       | Pure JSON-LD parser. Extracts TD `title`, `base`, properties, actions, and the form `href`s of every property / action / event (plus Thing-level forms); maps JSON Schema primitives to OPC UA built-in types and value ranks.                                                                       |
| [`WotConBindings.cs`](./WotConBindings.cs)                                       | Fixed registry of the mock protocol bindings: binding URI, URI schemes, reachability, sample TD. `SupportedBindings` is surfaced on `SupportedWoTBindings`; scheme lookup drives TD validation, `CreateAssetForEndpoint` and `ConnectionTest`.                                                         |
| [`WotConSampleThingDescriptions.cs`](./WotConSampleThingDescriptions.cs)         | One small sample TD per reachable binding, materialized by `CreateAssetForEndpoint` with `base` = endpoint and `title` = AssetName.                                                                                                                                                                    |
| [`WotMockValueGenerator.cs`](./WotMockValueGenerator.cs)                         | Seeds materialized Variables and computes their per-tick successor (sine / ramp / toggle / rotation). Pure function of type and tick, so a given tick always yields the same value.                                                                                                                    |
| [`WotConNodeManager.Simulation.cs`](./WotConNodeManager.Simulation.cs)           | 1 s simulation timer that advances every live asset's materialized property Variables, under the per-asset `LifecycleLock` so it never writes into a generation being re-materialized or deleted.                                                                                                      |
| [`WotAsset.cs`](./WotAsset.cs)                                                   | Internal runtime model for one managed asset: NodeIds, parsed TD, type-method → instance-method remap table, open file handles, materialized property / action / endpoint NodeIds.                                                                                                                     |

### `src/CompanionSpecs/WotCon/` — generated from the model

Inputs to the [OPC UA Model Compiler](https://github.com/OPCFoundation/UA-ModelCompiler):

| File                                                  | Role                                                                                                                                                                  |
| ----------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| [`WotConnection.xml`](./WotConnection.xml)            | ModelDesign XML — declares the WoT-Con address space (types, instances, methods, references). Kept in sync with `UA-.NETStandard/Libraries/Opc.Ua.WotCon/Design`.     |
| [`WotConnection.csv`](./WotConnection.csv)            | Stable NodeId allocation table (`<BrowseName>,<NumericId>,<NodeClass>`). Re-using the same CSV across regens keeps NodeIds stable for clients.                        |
| [`Build_ModelDesign.bat`](./Build_ModelDesign.bat)    | Regen entry point — pulls `ghcr.io/opcfoundation/ua-modelcompiler:latest`, invokes `compile -version v105`, and prunes generator outputs we don't consume.            |

Outputs consumed at build / runtime:

| File                                                         | Role                                                                                                                                                                                                  |
| ------------------------------------------------------------ | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| [`Opc.Ua.WotCon.NodeSet2.xml`](./Opc.Ua.WotCon.NodeSet2.xml) | The bundled WoT-Con NodeSet2. Loaded by `WotConNodeManager.LoadPredefinedNodes` at startup; also embedded as `<None Update>` in `opc-plc.csproj` so it's copied next to the assembly.                 |
| [`Opc.Ua.WotCon.Classes.cs`](./Opc.Ua.WotCon.Classes.cs)     | Strongly-typed `NodeState` subclasses (e.g. `WoTAssetFileState`, `WoTAssetConnectionManagementState`). `WoTAssetFileState : FileState` is instantiated directly by `WotConNodeManager` per asset.     |
| [`Opc.Ua.WotCon.Constants.cs`](./Opc.Ua.WotCon.Constants.cs) | `Opc.Ua.WotCon.{Methods,Objects,ObjectTypes,Variables,ReferenceTypes,BrowseNames,DataTypes,Namespaces}` constants. Used as compile-time-checked NodeId / BrowseName bindings throughout the partials. |
| [`Opc.Ua.WotCon.NodeIds.csv`](./Opc.Ua.WotCon.NodeIds.csv)   | Flat index of every emitted NodeId. Not loaded at runtime — kept as a diff-friendly review aid for the generated address space.                                                                       |
| [`Opc.Ua.WotCon.DataTypes.cs`](./Opc.Ua.WotCon.DataTypes.cs) | Generated DataType enum / struct definitions. Empty today (the model declares no structured DataTypes) but kept so the next regen doesn't surprise reviewers.                                         |

`PredefinedNodes.{cs,xml,uanodes}`, `NodeIds.permissions.csv`, and
`Types.{bsd,xsd}` are emitted by the compiler but pruned by
`Build_ModelDesign.bat` — they're unused once you load `NodeSet2.xml`
directly, or are empty stubs.

### Regenerating from the model

After editing `WotConnection.xml` or `WotConnection.csv`:

```powershell
cd src/CompanionSpecs/WotCon
.\Build_ModelDesign.bat
```

The script targets `-version v105` (required for OPC UA v1.05 base types
used by the WoT-Con design, e.g. `ua:SemanticVersionString`) instead of the
v104 default of the shared `../../ModelCompiler.cmd`. It also deletes the
per-language `Constants/` folder and the unused PredefinedNodes / permissions /
Types outputs so regens stay minimal.

### `tests/CompanionSpecs/WotCon/`

| File                                                                                                                    | Coverage                                                                                                                           |
| ----------------------------------------------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------- |
| [`WotConTests.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.cs)                                                 | Test fixture base — server setup, namespace constants, helper accessors.                                                           |
| [`WotConTests.Helpers.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.Helpers.cs)                                 | Shared call / browse / file helpers (`CallAsync`, `CreateAssetAndResolveFileAsync`, `TranslateBrowsePathsToNodeIdsAsync`).         |
| [`WotConTests.Discovery.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.Discovery.cs)                             | NodeSet load + namespace registration + management object browseability.                                                           |
| [`WotConTests.CreateAsset.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.CreateAsset.cs)                         | §6.3.2 — return AssetId, browseable, duplicate-name rejection, `IWoTAssetType` interface, per-asset file isolation.                |
| [`WotConTests.DeleteAsset.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.DeleteAsset.cs)                         | §6.3.3 — removes subtree + organizes ref, `Bad_NotFound` on unknown.                                                               |
| [`WotConTests.CloseAndUpdate.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.CloseAndUpdate.cs)                   | §6.3.10 File API round-trip, TD parsing gate, re-upload semantics.                                                                 |
| [`WotConTests.BindingValidation.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.BindingValidation.cs)             | §6.3.1 / §6.3.10.2 — forms / href rules, scheme validation (`Bad_NotSupported`, `Bad_NotFound`), aio-opcua-connector E2E TD shapes. |
| [`WotConTests.WoTFile.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.WoTFile.cs)                                 | Address-space audit of the per-asset `WoTAssetFileType` (full `FileType` layout + `CloseAndUpdate`).                               |
| [`WotConTests.PropertyMaterialization.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.PropertyMaterialization.cs) | §6.3.8 — TD properties → Variables, `readOnly` / `writeOnly`, `unit` → `EngineeringUnits`, re-upload replaces.                     |
| [`WotConTests.ActionMaterialization.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.ActionMaterialization.cs)     | §6.3.9 — TD actions → Methods, names and titles, input/output `Argument` synthesis, mock and invalid calls, re-upload / delete.    |
| [`WotConTests.HasWoTComponent.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.HasWoTComponent.cs)                 | §6.3.11 — materialized properties on `HasWoTComponent`; actions and the per-asset `WoTFile` on plain `HasComponent`.               |
| [`WotConTests.DiscoverAssets.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.DiscoverAssets.cs)                   | §6.3.4 — endpoint surface sourced from TD `base`, dedup, `AssetEndpoint` Property.                                                 |
| [`WotConTests.OptionalMembers.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.OptionalMembers.cs)                 | §6.3.1 / §6.3.5 / §6.3.6 / §6.3.7 — `SupportedWoTBindings`, `CreateAssetForEndpoint` sample TDs and errors, `ConnectionTest` by scheme, `Configuration / License`. |
| [`WotConTests.ValueSimulation.cs`](../../../tests/CompanionSpecs/WotCon/WotConTests.ValueSimulation.cs)                 | Per-tick value drift, `observable: false` stays static, re-uploaded TD generation keeps drifting.                                  |
| [`WotConValueSubscriptionTests.cs`](../../../tests/CompanionSpecs/WotCon/WotConValueSubscriptionTests.cs)               | A subscription on a materialized Variable receives a data-change notification when the simulation ticks.                           |

## Architecture

```text
WoTAssetConnectionManagement   (ns=WotCon;i=31)   <-- standard instance, browseable entry point
  ├─ HasComponent → CreateAsset                  (i=34, instance)        [§6.3.2]
  ├─ HasComponent → DeleteAsset                  (i=35, instance)        [§6.3.3]
  ├─ HasComponent → SupportedWoTBindings         (runtime NodeId)        [§6.3.1, Optional, materialized]
  ├─ HasComponent → DiscoverAssets               (runtime NodeId)        [§6.3.4, Optional, materialized]
  ├─ HasComponent → CreateAssetForEndpoint       (runtime NodeId)        [§6.3.5, Optional, materialized]
  ├─ HasComponent → ConnectionTest               (runtime NodeId)        [§6.3.6, Optional, materialized]
  ├─ HasComponent → Configuration                (runtime NodeId)        [§6.3.7, Optional, materialized]
  │                   └─ HasProperty → License   ("MIT", SPDX)
  └─ Organizes    → <asset> : BaseObjectType     (runtime NodeId, per CreateAsset)
                         ├─ HasInterface     → IWoTAssetType             (ns=WotCon;i=42)         [§6.3.8]
                         ├─ HasProperty      → NodeVersion (model-change tracking, OPC 10000-5 §9.32.2)
                         ├─ HasComponent     → WoTFile : WoTAssetFileType (runtime, per-asset)    [§6.3.10]
                         │                       ├─ HasProperty  → Size, Writable, UserWritable,
                         │                       │                 OpenCount, MimeType,
                         │                       │                 MaxByteStringLength,
                         │                       │                 LastModifiedTime              (OPC 10000-5 §10)
                         │                       ├─ HasComponent → Open, Close, Read, Write,
                         │                       │                 GetPosition, SetPosition       (NS=0)
                         │                       └─ HasComponent → CloseAndUpdate                 (ns=WotCon)
                         ├─ HasComponent     → AssetEndpoint (String, optional, from TD `base`)
                         ├─ HasWoTComponent  → <TD property> : BaseDataVariableType (one per)     [§6.3.8 / §6.3.11]
                         └─ HasComponent     → <TD action>   : MethodState         (one per)      [§6.3.9]
```

**Method-call routing.** Clients may invoke methods either on the materialized
instance NodeIds or on the type-side `<MethodId>` they discovered via NodeSet
import. The `Call` override remaps every known type-method NodeId
(`CreateAsset` i=26, `DeleteAsset` i=27, optional methods i=41 / 49 / 75,
`WoTAssetFileType` inherited methods, and `CloseAndUpdate` i=111) onto the
runtime-allocated instance NodeId for the target object, so both call shapes
work.

## Mock protocol bindings

Per W3C WoT TD 1.1 and the [WoT Binding Templates](https://www.w3.org/TR/wot-binding-templates/),
the protocol a Thing Description uses is the **URI scheme of each form `href`**,
resolved against the TD `base`. `@context` only adds vocabulary (e.g. `modv:`
form terms) and is not consulted. OPC PLC has no real southbound protocol, so it
ships a fixed, always-on registry of mock bindings in
[`WotConBindings.cs`](./WotConBindings.cs). Every binding is advertised on
`SupportedWoTBindings`, and all values stay simulated.

| Binding                | Binding URI (`SupportedWoTBindings`)                      | URI schemes          | Behaviour                    |
| ---------------------- | --------------------------------------------------------- | -------------------- | ---------------------------- |
| `simulator`            | `https://opcfoundation.org/OpcPlc/simulator`              | `opcplc-sim`         | Reachable                    |
| `unreachableSimulator` | `https://opcfoundation.org/OpcPlc/unreachable-simulator`  | `opcplc-unreachable` | Never reachable (test aid)   |
| Modbus TCP             | `https://www.w3.org/2019/wot/modbus`                      | `modbus+tcp`         | Reachable                    |
| HTTP                   | `https://www.w3.org/2019/wot/http`                        | `http`, `https`      | Reachable                    |
| OPC UA (OPC 10101)     | `http://opcfoundation.org/UA/WoT-Binding/`                | `opc.tcp`            | Reachable                    |

Schemes are matched case-insensitively. BACnet and other protocols are not served.

**TD upload (`CloseAndUpdate`, §6.3.10.2).** After the JSON / `title` gate:

| Condition                                                                                                                                                                                                                                                 | Result              |
| --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ------------------- |
| A property, action or event without a non-empty `forms` array, an empty Thing-level `forms` array, a form without a string `href`, a relative `href` without `base`, or a `base` that is not a string holding an absolute URI (including `""` and `null`) | `Bad_DecodingError` |
| The scheme of any `href` (resolved against `base`) or of `base` itself is not served by a binding                                                                                                                                                         | `Bad_NotSupported`  |
| Any of those schemes belongs to `unreachableSimulator` ("asset was not found on the network")                                                                                                                                                             | `Bad_NotFound`      |

A relative `href` inherits the `base` scheme (RFC 3986 §5.2), so `"base":
"modbus+tcp://host:1502/1"` with `"href": "0?quantity=1"` is a Modbus form. A
TD without properties, actions or events is accepted as long as its `base` (if
any) is valid. Optional Thing-level `forms` are checked the same way.
`Bad_NotSupported` takes precedence over `Bad_NotFound`.

**`CreateAssetForEndpoint` (§6.3.5).** The endpoint's scheme selects the
binding, and the server materializes that binding's sample TD from
[`WotConSampleThingDescriptions.cs`](./WotConSampleThingDescriptions.cs) with
`base` = endpoint and `title` = AssetName. The asset immediately exposes the
simulated `temperature`, `counter` and `enabled` variables plus a `reset`
action, lists its endpoint via `DiscoverAssets`, and its TD can be read back
through `WoTFile.Open(Read)` (§6.3.1.1 onboarding flow). A later TD upload
replaces the sample. Errors: endpoint without a scheme → `Bad_InvalidArgument`;
unsupported scheme → `Bad_NotSupported` (no empty-asset fallback);
`opcplc-unreachable` → `Bad_NotFound`; duplicate name → `Bad_BrowseNameDuplicated`.
A rejected call leaves no asset behind.

**`ConnectionTest` (§6.3.6).** Decided by the endpoint's scheme alone, so it
agrees with `CreateAssetForEndpoint` and does not require an existing asset.
The method returns `Good`; the verdict is in the outputs:

| Endpoint                            | `Success` | `Status`              |
| ----------------------------------- | --------- | --------------------- |
| Scheme of a reachable binding       | `true`    | `Simulated`           |
| `opcplc-unreachable://…`            | `false`   | `Unreachable`         |
| Scheme no binding serves            | `false`   | `UnsupportedProtocol` |
| No URI scheme (e.g. `10.0.0.1:502`) | `false`   | `InvalidEndpoint`     |

**`DiscoverAssets` (§6.3.4)** is unchanged: it lists the `AssetEndpoint` of
the currently existing assets.

> **Breaking changes.** TDs whose affordances lack `forms` / `href`, or that use
> a protocol outside the table above, are rejected on upload. `CreateAssetForEndpoint`
> no longer creates an empty asset for an arbitrary endpoint. `ConnectionTest`
> reports a supported endpoint as reachable even before an asset exists, and the
> `UnknownEndpoint` status is gone; use an `opcplc-unreachable://` endpoint to get
> a failing probe.

## Action mapping

Each TD action becomes one Method of the asset. The mapping follows
[OPC 10100-1 v1.02 §6.3.9 Table 15](https://reference.opcfoundation.org/specs/OPC-10100-1/v1.02/6.3.9):

| TD field                      | Method                                                | When the field is missing or invalid |
| ----------------------------- | ----------------------------------------------------- | ------------------------------------ |
| `uav:BrowseName`              | BrowseName                                            | The action key is used               |
| `title`                       | DisplayName                                           | The action key is used               |
| `description`                 | Description                                           | Empty                                |
| `input.title`, `output.title` | Description of `InputArguments` / `OutputArguments`   | Empty                                |
| `input`, `output` properties  | Value of `InputArguments` / `OutputArguments`         | The Property is not created          |
| `uav:ComponentOf`             | Not mapped. The asset always owns the Method          | —                                    |
| Form `href`                   | Not mapped. The server assigns the Method NodeId      | —                                    |

- The server always uses its WoT-Con namespace for the BrowseName. It removes a
  namespace prefix from the TD value (`1:Name` or `nsu=<uri>;Name`), because a
  namespace index in a TD has no meaning on this server.
- A TD that gives two actions the same BrowseName is rejected with
  `Bad_DecodingError`.
- The server checks the number and the data types of the input arguments. It does
  not enforce schema limits such as `minimum`, `maximum` or `required`.
- A call returns canned outputs that do not depend on the inputs. It does not change
  a property and does not contact a device.

> **Breaking changes.** Action Methods are linked by `HasComponent`, not
> `HasWoTComponent`. For a TD that sets `uav:BrowseName` or `title` on an action, the
> Method BrowseName and DisplayName are no longer the action key.

## Design choices worth remembering

- **TD integers map to Int64.** Per [OPC 10100-1 v1.02 §6.3.8 Table 14](https://reference.opcfoundation.org/specs/OPC-10100-1/v1.02/6.3.8),
  `integer` properties and action arguments use OPC UA `Int64` (`i=8`), and arrays of
  `integer` use one-dimensional `Int64` arrays. Mock seeds, simulated updates and action
  outputs use `long` / `long[]`. The Int64 ramp runs from 10,000,000,000 through
  10,000,000,100 inclusive, then wraps, keeping every generated integer above the Int32
  range. Array elements use the same ramp with consecutive tick offsets. This mapping
  does not change unrelated OPC PLC `Int32` nodes or the existing Int32 ramp.
- **Materialized values drift on a 1 s tick.** A timer in
  [`WotConNodeManager.Simulation.cs`](./WotConNodeManager.Simulation.cs) advances every live
  asset's property Variables so OPC UA subscriptions observe data changes rather than a single
  seed. The waveform follows the OPC UA data type — Double sine, Int64 wrapping ramp, Boolean
  toggle, String rotation, DateTime tracking the simulation clock — and arrays apply the same
  progression per element. Values are a pure function of the type and the tick counter, so tick
  0 reproduces the materialization seed and a given tick always yields the same value.
  Variables the TD marks `observable: false` (materialized with
  `MinimumSamplingInterval = -1`) and write-only Variables are skipped, so the address space
  never contradicts the Thing Description. The tick runs under the per-asset `LifecycleLock`
  that `CloseAndUpdate` materialization and `DeleteAsset` teardown already hold, so it can
  never write into a node generation being replaced or removed.
- **Per-asset `WoTAssetFileType` instance, not a singleton.** Each
  `CreateAsset` mints a fresh `FileState` as a `HasComponent` child of the
  asset, so concurrent uploads to different assets don't share a file handle
  table. The previous singleton-`WoTFile` design was retired.
- **TD read-back.** `Open(Read)` snapshots the last successfully applied TD as UTF-8
  at position zero. Repeated `Read` calls advance the handle position and return an
  empty byte string at EOF. An asset without an uploaded TD reads as empty.
  Handles enforce their Read / Write modes; `CloseAndUpdate` requires Write.
  Per §6.3.10 only Read and Write + EraseExisting are accepted; other modes
  (including Append and Read + Write) return `Bad_InvalidArgument`.
- **NodeSet-importer workaround for `Argument` arrays.** The SDK's NodeSet
  importer (1.5.378) drops `InputArguments` / `OutputArguments` from
  `MethodState`s when they're declared via `HasProperty` on the type side.
  We rehydrate them onto the strongly-typed `MethodState.InputArguments` at
  startup and remap type-method NodeIds onto instance NodeIds in the `Call`
  override.
- **TD validation gate = well-formed JSON + non-empty `title` + bindings.** Full
  JSON Schema validation against [Annex A.2](https://www.w3.org/TR/wot-thing-description11/#json-schema-validation)
  is deferred. On top of the JSON / `title` gate, the server enforces the parts
  of the TD model that decide the protocol: mandatory `forms` / `href` on every
  affordance and a supported URI scheme for every resolved `href` and `base`
  (see [Mock protocol bindings](#mock-protocol-bindings)).
- **Re-upload semantics.** `CloseAndUpdate` compares the full JSON document with
  the successfully applied TD. Equal documents (ignoring whitespace and object-member
  ordering) preserve property / action / endpoint NodeIds and existing values.
  Array order and changes to any TD member remain significant. A changed TD drops
  the previous materialized nodes via `DeleteNode` before creating a new generation,
  so clients must rediscover its NodeIds. Read-back returns the latest accepted JSON.
  Rejected uploads do not replace the stored TD. If materialization itself fails
  partway (`Bad_InternalError`), the asset is cleared (no TD nodes, empty stored TD)
  so the next upload always rebuilds from scratch.
- **Model-change events come from the SDK.** Each asset carries a `NodeVersion`, so the
  `AsyncCustomNodeManager` model-change tracking raises a `GeneralModelChangeEvent` from
  `Server`. It reports `NodeAdded` on `CreateAsset` / `CreateAssetForEndpoint` and `NodeDeleted`
  on `DeleteAsset`, and bumps the asset's `NodeVersion` each time. A `CloseAndUpdate` that changes
  the materialized nodes raises one `ReferenceAdded` / `ReferenceDeleted` change on the asset, not
  one event per replaced node. An unchanged TD raises none.
- **Strict duplicate-name policy on `CreateAsset`.** Per §6.3.2, the second
  call with the same `AssetName` returns `Bad_BrowseNameDuplicated`
  (`0x806B0000`). Clients that want re-create semantics call `DeleteAsset`
  first.
- **`HasWoTComponent` vs plain `HasComponent`.** Materialized TD properties
  link from the asset via `HasWoTComponent` (a `HasComponent` subtype declared in
  the NodeSet). §6.3.11 permits only Variables as its target, so the Methods of TD
  actions, the per-asset `WoTFile` and the inherited `CreateFile` use plain
  `HasComponent`. To find both properties and actions, browse `HasComponent` with
  `IncludeSubtypes = true`.
- **Bindings are validated from form hrefs, not `@context`.** §6.3.1 relates
  bindings to TD **Forms**; per W3C WoT TD 1.1 the protocol is the URI scheme of
  each form `href` resolved against `base`, while `@context` binding vocabulary
  only adds protocol options and may be absent (the aio-opcua-connector Modbus
  TD uses `modv:` form terms without the binding URI in `@context`). Resolution
  is reduced to scheme inheritance (a relative reference takes the `base`
  scheme), which avoids .NET `Uri` quirks such as `/path` parsing as `file://`
  on Linux and tolerates the unescaped `?id=nsu=…` hrefs used in OPC 10101.
  Rejection uses `Bad_NotSupported` rather than `Bad_InvalidArgument`: the
  request is well-formed, the server just doesn't speak that protocol.
- **Reachability is per binding, not per registered asset.** `ConnectionTest`
  and `CreateAssetForEndpoint` both derive reachability from the endpoint
  scheme, so a probe before onboarding predicts the onboarding outcome. The
  `unreachableSimulator` binding exists so clients can exercise failure paths
  without a real network.

## Running it

The companion spec is **off by default**. Enable it via `--wotcon`:

```powershell
dotnet run --project src/opc-plc.csproj -- --pn=50000 --autoaccept --wotcon
```

In the Helm chart [`microsoft-opc-plc`](https://msazure.visualstudio.com/One/_git/iotcat?path=/aio-connectors-tooling/distrib/helm/microsoft-opc-plc),
the `--wotcon` flag is passed to the `opcplc-opc-plc-wot-000000` deployment
which the E2E suite drives.

Once running, browse the entry point at:

| NodeId                  | Member                          |
| ----------------------- | ------------------------------- |
| `ns=<WotCon>;i=31`      | `WoTAssetConnectionManagement`  |
| `ns=<WotCon>;i=34`      | `CreateAsset` (instance method) |
| `ns=<WotCon>;i=35`      | `DeleteAsset` (instance method) |

`<WotCon>` is the namespace index for `http://opcfoundation.org/UA/WoT-Con/`,
allocated at startup by the SDK.

## Links

- [OPC 10100-1 v1.02 — WoT Connectivity](https://reference.opcfoundation.org/specs/OPC-10100-1/v1.02/6.3)
- [W3C WoT Thing Description 1.1](https://www.w3.org/TR/wot-thing-description11/)
- [W3C WoT Binding Templates](https://www.w3.org/TR/wot-binding-templates/)
- [OPC 10000-5 `FileType` (§10)](https://reference.opcfoundation.org/Core/Part5/v105/docs/10) — the base type for `WoTAssetFileType`
- [`microsoft-opc-plc` Helm chart](https://msazure.visualstudio.com/One/_git/iotcat?path=/aio-connectors-tooling/distrib/helm/microsoft-opc-plc)

## Deferred — pending Commander support

These items are deliberately out of scope for the current pass. They will be
picked up once OPC UA Commander exercises them end-to-end; until then the
current behaviour (JSON-as-String fallback for nested schemas; anonymous
access for `CreateAsset` / `DeleteAsset`) is sufficient
for mock-mode round-trips and avoids over-engineering ahead of a real
consumer.

### Per-property simulation control via the TD

The simulation shape is chosen from the OPC UA data type alone. Letting a TD
pick the waveform and period per property (e.g. an `oc:simulation` extension
with `kind` / `period`) is deferred until a consumer needs a specific profile;
the fixed 1 s tick already produces the value drift subscriptions require.

### Complex / structured types (stretch)

§6.3.8 Table 14 covers primitives only in v1.02. For TDs that use nested objects:

- Generate a Structured DataType in the WotCon namespace from the JSON Schema
  and expose it via `DataTypeDictionary` so clients can decode it.
- Fall back to JSON-as-String when generation fails (already the current
  behaviour).

This is the largest task and not required for spec conformance — implement
only once Commander uploads TDs exercising it.

### Authorization stubs

Spec lists `Bad_UserAccessDenied` for `CreateAsset` / `DeleteAsset`. Add a
RolePermissions hook (default: allow `Anonymous`) so the deny path is at
least reachable from tests. Defer until Commander has a story for
authenticated asset onboarding.

## Explicitly out of scope

- **Real southbound protocol bindings** — the Modbus, HTTP and OPC UA bindings
  only decide which TDs and endpoints are accepted; no connection is opened and
  all values stay simulated.
- **WoT Event affordances** — v1.02 does not define a mapping; revisit when a
  future revision of OPC 10100-1 ships one. Event `forms` are still validated.
- **OPC 10000-9 Alarms & Conditions for WoT** — same reason.
- **TD authoring / TDD federation** — clients upload finished TDs; we don't
  host a Thing Description Directory.
- **Cross-asset relationships** (e.g. ISA-95 hierarchies). Each asset is an
  independent root under `WoTAssetConnectionManagement`.
