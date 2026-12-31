---
page_type: sample
description: "Industrial IoT - Sample OPC UA server that generates random data and anomalies."
languages:
- csharp
products:
- azure
- azure-iot-hub
urlFragment: azure-iot-sample-opc-ua-server
---

# OPC PLC server
Implements an OPC-UA server with different nodes generating random data, anomalies and configuration of user defined nodes.

[![Deploy to Azure](https://aka.ms/deploytoazurebutton)](https://portal.azure.com/#create/Microsoft.Template/uri/https%3A%2F%2Fraw.githubusercontent.com%2FAzure-Samples%2Fiot-edge-opc-plc%2Fmain%2Ftools%2Ftemplates%2Fazuredeploy.opcplc.aci.json)

* After deployment, the OPC PLC server will be available at `opc.tcp://<NAME>.<REGION>.azurecontainer.io:50000`
* See [region limits](https://docs.microsoft.com/en-us/azure/container-instances/container-instances-region-availability#availability---general)

## Disclaimer
The OPC PLC is a sample server. Although it undergoes regular vulnerability scans and prompt patching, we do not recommend deploying it in a production environment due to potential security risks.

## Features
The following nodes are part of the PLC simulation:
- Alternating boolean
- Random signed 32-bit integer
- Random unsigned 32-bit integer
- Sine wave with a spike anomaly
- Sine wave with a dip anomaly
- Value showing a positive trend
- Value showing a negative trend
- Value having periodical good, bad and uncertain statuses (slow changing - 10 s by default)
- Value having periodical good, bad and uncertain statuses (fast changing - 1 s by default)

By default everything is enabled, use command line options to disable certain anomaly or data generation features.
Additionally to those nodes with simulated data, a JSON configuration file allows nodes to be created as specified. Finally, the simulation supports a number of nodes of specific types that can change at a configurable rate.

## Getting Started
### Prerequisites
The implementation is based on .NET Core so it is cross-platform. The recommended hosting environment is Docker.

### Quickstart
A Docker container of the component is hosted in the Microsoft Container Registry (MCR) and can be pulled by:
~~~console
docker pull mcr.microsoft.com/iotedge/opc-plc:<version>
~~~

Replace `<version>` with the version of the [latest release](https://github.com/Azure-Samples/iot-edge-opc-plc/releases/latest), or use `latest`.
The tags of the container match the release tags of this repository and the containers are available for Linux (amd64 and arm64).

Sample start command for Docker:
~~~console
docker run --rm -it -p 50000:50000 -p 8080:8080 --name opcplc mcr.microsoft.com/iotedge/opc-plc:latest --pn=50000 --autoaccept --sph --sn=5 --sr=10 --st=uint --fn=5 --fr=1 --ft=uint --gn=5
~~~

Sample start command for Windows:
~~~console
dotnet opcplc.dll --pn=50000 --at X509Store --autoaccept --sph --sn=5 --sr=10 --st=uint --fn=5 --fr=1 --ft=uint --gn=5
~~~

Note: Make sure that your OPC UA client uses security policy `Basic256Sha256` and message security mode `Sign & Encrypt` to connect.

### Startup and readiness

The HTTP server starts before OPC UA initialization on `--wp` / `--webport` (default `8080`),
even without the stacklight or Publisher configuration options. Use `--wp=0` to disable HTTP.

- `GET /ready` returns **503** while starting, restarting or stopping, and **200** only after
  the OPC UA server and simulation have started.
- `GET /healthz` returns **200** while the HTTP server is responding. This is a liveness
  signal, not an OPC UA readiness check.

The OPC UA listener on `--pn` (default `50000`) is opened only after the address space has
been built and the server has entered the Running state, so clients connecting earlier get a
refused connection (and retry) instead of `BadServerHalted`. A TCP probe on that port therefore
shows that OPC UA sessions are accepted, but not that the simulation has started; prefer `/ready`.
Scripts without HTTP access can wait for the `PLC simulation started` log line.

Configure the following probes on the container in your Kubernetes Deployment or Helm
chart (adjust the port if using `--wp`, and the startup budget for larger node sets):

```yaml
startupProbe:
  httpGet:
    path: /ready
    port: 8080
  periodSeconds: 2
  failureThreshold: 150
readinessProbe:
  httpGet:
    path: /ready
    port: 8080
  periodSeconds: 2
  failureThreshold: 1
livenessProbe:
  httpGet:
    path: /healthz
    port: 8080
  periodSeconds: 10
```

The startup probe allows up to five minutes for initialization without restarting a
healthy but slow-starting process. Only mark a container ready after `/ready` succeeds.
For local checks, use `curl --fail http://localhost:8080/ready`.

Startup logs report elapsed milliseconds for OPC UA initialization
(configuration, certificates and address space), simulation, and DI address-space creation (which precedes Fast
node creation). Compare identical configurations on the same hardware when investigating
stack-version regressions. Certificate validation remains enabled.
In SDK-2 hosted startup, the SDK validates the application certificate once; PLC
completes certificate reporting afterward. Certificate store contents are logged in the
background after the server has started, so slow stores (for example Kubernetes secrets)
do not delay readiness. Standalone configuration still validates
its certificate before returning.

### Faster Release startup

Release publishes with an explicit runtime identifier use ReadyToRun to precompile the
application and its dependencies, including the OPC UA stack. This reduces startup JIT
work without postponing address-space creation or skipping certificate validation.
The Release Dockerfile and RID-specific SDK container publishes use this configuration.
Self-contained Release publishes, including the Release Dockerfile, additionally use composite
ReadyToRun, which precompiles the application together with the bundled .NET runtime. This
removes most remaining startup JIT work (about 20% faster to Running on one CPU) at the cost
of a larger image (about 60 MB). Opt out with `-p:PublishReadyToRunComposite=false`.
Debug builds and normal builds without a runtime identifier are unchanged.

For a local Release deployment:

```console
dotnet publish src/opc-plc.csproj -c Release -r linux-x64 --self-contained true -o publish
```

Use the runtime identifier for your deployment architecture (for example, `linux-arm64`).
ReadyToRun increases publish time and artifact size in exchange for faster startup.
Do not set `DOTNET_ReadyToRun=0` in the deployed environment: it disables native images,
including those supplied by the runtime. To opt out at publish time, pass
`-p:PublishReadyToRun=false`.

For startup comparisons, measure process launch to `Server - Enter Running state.`,
not port availability. Keep the runtime, architecture, CPU allocation, certificate
store and node configuration identical, and alternate baseline and optimized runs.
Measure fresh-certificate startup separately from restarts with existing certificates.

An SDK-2 comparison on the same .NET 10 runtime, pinned to one CPU, produced the
following medians (five alternating measured runs after one warm-up per build).
All builds used framework-dependent `linux-x64` Release publishes and the same existing
directory certificate stores and sample nodes file. Node options were
`--sn=25 --sr=10 --fn=100 --veryfastrate=1000 --gn=5 --ses --alm --wotcon --hb --pumps`.

| Build | Process launch to Running | MasterNodeManager.Startup to Fast nodes |
|---|---:|---:|
| Unmodified `main` (`d8e1ea6`, SDK 1.5) | 2.935 s | 0.670 s |
| Unmodified `preview` (`5794839`, SDK 2.0.1) | 4.505 s | 2.296 s |
| SDK-2 preview with ReadyToRun and one certificate check | 2.099 s | 0.534 s |

These are local restart measurements, not Kubernetes or fresh-certificate guarantees.
The SDK-2 preview measurement uses the same SDK version and address space as the
unmodified preview; it does not disable certificate validation or defer node creation.
Process launch to simulation startup was also lower: 2.133 s for optimized preview,
versus 4.548 s for unmodified preview and 2.944 s for main.

## User node configuration via JSON configuration file
If the module (application) is started with the argument `--nodesfile` then the specified JSON configuration file is loaded.
Configuration is read using .NET's built-in `System.Text.Json` serializer. Property names are case-insensitive;
comments and trailing commas are accepted. Each node requires a non-null `NodeId`. Omitted `DataType`,
`ValueRank`, and `AccessLevel` default to `Int32`, `-1`, and `CurrentReadOrWrite`, respectively.
String node identifiers are preserved verbatim, including date-like strings. Scalar date values are
converted only for nodes with `DataType` set to `DateTime`. File parsing and recursive node registration
observe startup cancellation.
Numeric scalar values are converted to their configured DataType without rounding integer JSON tokens.
Fractional integers, out-of-range values, and non-finite floating-point values are rejected and logged.
Scalar conversion also applies to scalar values with `ValueRank` set to `Any` (`-2`) or
`ScalarOrOneDimension` (`-3`); one-dimensional arrays at these ranks use the configured array type.
Nodes defined in the JSON file will be published by the server. This enables another OPC-UA client application to set the state/value of the node. Please note that nodes specified in the JSON file are NOT part of the simulation. They remain visible in an unchanged state until an OPC UA client changes their status.

The following command shows how to use a configuration file on Windows:
~~~console
dotnet opcplc.dll --at X509Store --nodesfile nodesfile.json
~~~
Here's a sample node configuration file:
~~~json
{
  "Folder": "MyTelemetry",
  "FolderList": [
    {
      "Folder": "Directory",
      "NodeList": [
        {
          "NodeId": "ChildNode"
        },
      ]
    }
  ],
  "NodeList": [
    {
      "NodeId": 1023,
      "Name": "ActualSpeed",
      "Description": "Rotational speed"
    },
    {
      "NodeId": "aRMS"
    },
    {
      "NodeId": "1025",
      "Name": "DKW",
      "DataType": "Float",
      "ValueRank": -1,
      "AccessLevel": "CurrentReadOrWrite",
      "Description": "Diagnostic characteristic value"
    }
  ]
}
~~~
- Folder: Defines the name of the folder under which the user specified nodes should be created. This folder is created below the root of the OPC UA server.
- FolderList: Defines the list of child folders, which will be published by the emulated server. (Optional)
- NodeList: Defines the list of nodes, which will be published by the emulated server. Nodes specified in the list can be browsed and changed by OPC UA applications. This enables developers to easily implement and test OPC UA client applications.
- NodeId: Specifies the identifier of the node and is required. This value can be a decimal or string value. Every other JSON type is converted to a string identifier.
- Name: The display name of the tag. If not set it will be set to the NodeId. (Optional)
- DataType: The OPC UA valid type. It specifies one of types defined by BuiltInType. If an invalid type is specified or if it is omitted it defaults to 'Int32'. (Optional)
- ValueRank: As defined by type ValueRanks. If omitted it will be set to the value '-1' (Scalar). (Optional)
- AccessLevel: Specifies one of access levels defined by type AccessLevels. If an invalid access level is specified or if it is omitted it defaults to 'CurrentReadOrWrite'. (Optional)
- Description: Description of the node. If not set it will be set to the NodeId. (Optional)

## Slow and fast changing nodes
A number of changing nodes can be simulated with the following options. The nodes are categorized into slow and fast only for convenience.
- sn: Number of slow nodes (default 1)
- sr: Rate in seconds at which to change the slow nodes (uint, default every 10 s)
- st: Data type for slow nodes (UInt|Double|Bool|UIntArray, case insensitive)
- stl: lower bound of data type of slow nodes (UInt|Double types only, defaults to minimium value of the type in C# with exception of Double where it defaults to 0.0)
- stu: upper bound of data type of slow nodes (UInt|Double types only, defaults to maximum value of the type in C#)
- str: randomization of slow nodes value (UInt|Double types only, defaults to false)
- sts: step or increment size of slow nodes value (UInt|Double types only, defaults to 1)
- fn: Number of fast nodes (default 1)
- fr: Rate in seconds at which to change the fast nodes (uint, default every 1 s)
- vfr: Rate in milliseconds at which to change the fast nodes (uint, default every 1000 ms)
- ft: Data type for fast nodes (UInt|Double|Bool|UIntArray, case insensitive)
- ftl: lower bound of data type of fast nodes (UInt|Double types only, defaults to minimium value of the type in C# with exception of Double where it defaults to 0.0)
- ftu: upper bound of data type of fast nodes (UInt|Double types only, defaults to maximum value of the type in C#)
- ftr: randomization of fast nodes value (UInt|Double types only, defaults to false)
- fts: step or increment size of fast nodes value (UInt|Double types only, defaults to 1)

### Data types
- UInt: Increases by 1
- Double: Increases by 0.1
- Bool: Alternates
- UIntArray: 32 values that increase by 1

## OPC Publisher file (pn.json)
The options `--sph` and `--sp` show and dump an OPC Publisher configuration file (default name: `pn.json`) that matches the configuration. In addition, a web server hosts the file on a configurable port (`--wp`, default 8080): e.g. http://localhost:8080/pn.json
Additionally, you can set the configuration file name via the option `--spf`.

## Complex type (Boiler #1)
Adds a simple boiler to the address space.

Features:
- BoilerStatus is a complex type that shows: Temperature, Pressure and HeaterState
- Method to turn heater on/off
- When the heater is on, the bottom temperature increases by 1 degree/s, the top temperature is always 5 degrees less than the bottom one
- The `Pressure` field in `BoilerStatus` is 100000 plus the bottom temperature.
- The separate `Pressure` component uses `BoilerPressureVariableType`. Its value increases
  from 100000 to 160000 in steps of 1000 and then resets. Its `MaxPressure` property is 200000.

## Boiler #2 derived from the Device Information (DI) companion spec
Adds a configurable boiler that exposes DI properties such as AssetId (ITagNameplate, IVendorNameplate) and DeviceHealth.

The `Burner` component uses `BurnerType`. `FlameDetected` shows the heater state.
`Output` shows the heat demand as a percentage. It is zero when the heater is off.

Features:
- Configure and expose: BaseTemperature, TargetTemperature, TemperatureChangeSpeed, CurrentTemperature, HeaterState, Overheated, OverheatThresholdTemperature
- Method to switch heater on/off
- The MaintenanceInterval and OverheatInterval both emit events

Simulation details:
- When the heater is off, the CurrentTemperature falls to the BaseTemperature and the heater is switched on
- When the heater is on, the CurrentTemperature raises to the TargetTemperature and the heater is switched off
- Emits a "MaintenanceRequiredAlarmType" event when DeviceHealth is MAINTENANCE_REQUIRED
- The OverheatInterval increases the temperature to 10 degrees above the OverheatThresholdTemperature, the heater is switched off and:
  - Emits a "CheckFunctionAlarmType" event when DeviceHealth is CHECK_FUNCTION
  - Emits a "FailureAlarmType" event when DeviceHealth is FAILURE
  - Emits an "OffSpecAlarmType" event when DeviceHealth is OFF_SPEC

DeviceHealth (DeviceHealthEnumeration) details:
- NORMAL: BaseTemperature <= CurrentTemperature <= TargetTemperature
- CHECK_FUNCTION: TargetTemperature < CurrentTemperature < OverheatThresholdTemperature
- FAILURE: Temperature >= OverheatThresholdTemperature
- OFF_SPEC: CurrentTemperature < BaseTemperature or CurrentTemperature > OverheatThresholdTemperature + 5
- MAINTENANCE_REQUIRED: Triggered by MaintenanceInterval

| Temperature                        | DeviceHealth   |
| ---------------------------------- | -------------- |
| < BaseTemperature                  | OFF_SPEC       |
| >= BaseTemperature                 | NORMAL         |
| <= TargetTemperature               | NORMAL         |
| > TargetTemperature                | CHECK_FUNCTION |
| >= OverheatThresholdTemperature    | FAILURE        |
| > OverheatThresholdTemperature + 5 | OFF_SPEC       |


## Simple Events
The option `--ses` enables simple events from the [quickstart sample](https://github.com/OPCFoundation/UA-.NETStandard-Samples/tree/master/Workshop/SimpleEvents) from OPC Foundation.

Simple Events defines four new event types. _SystemCycleStatusEventType_ is inherited from the [_SystemEventType_](https://reference.opcfoundation.org/v104/Core/ObjectTypes/SystemEventType/) and
_SystemCycleStartedEventType_, _SystemCycleAbortedEventType_, _SystemCycleFinishedEventType_ from _SystemCycleStatusEventType_.

Every 3000 ms a new _SystemCycleStartedEventState_ is triggered. (The other event types are not used.)
Two _messages_ are generated with a counter "The system cycle '\{counter}' has started." for each event, one has severity 1 and the other one severity 2.

A structure of type _CycleStepDataType_ is added to _SystemCycleStartedEventState_ event. The values in that
structure is hard coded to Name: Step 1 and Duration: 1000.


## Alarms and Condition
The option `--alm` enables Alarm and Condition [quickstart sample](https://github.com/OPCFoundation/UA-.NETStandard-Samples/tree/master/Workshop/AlarmCondition) from OPC Foundation.

It creates a hierarchical folder structure from _Server_, starting with _Green_ and _Yellow_. The leaf nodes
_SouthMotor_, _WestTank_, _EastTank_ and _NorthMotor_ are sources for the alarms.

The alarms are of different types:
- Bronze - [TripAlarmType](https://reference.opcfoundation.org/v104/Core/ObjectTypes/TripAlarmType/)
- Gold - [ExclusiveDeviationAlarmType](https://reference.opcfoundation.org/v104/Core/ObjectTypes/ExclusiveDeviationAlarmType/)
- Silver - [NonExclusiveLevelAlarmType](https://reference.opcfoundation.org/v104/Core/ObjectTypes/NonExclusiveLevelAlarmType/)
- OnlineState - [DialogConditionType](https://reference.opcfoundation.org/v104/Core/ObjectTypes/DialogConditionType/)

All these alarms will update on a regular interval. It is also possible to _Acknowledge_, _Confirm_ and add _Comment_ to them.

This simulation also emits two types of system events: [_SystemEventType_](https://reference.opcfoundation.org/v104/Core/ObjectTypes/SystemEventType/)
 and [_AuditEventType_](https://reference.opcfoundation.org/v104/Core/ObjectTypes/AuditEventType/), every 1000 ms.

## Deterministic Alarms testing
The option `--dalm=<file>` enables deterministic testing of Alarms and Conditions.

More information about this feature can be found [here](deterministic-alarms.md).

## Reference cases

The option `--referencecases` adds `HasMissingTarget`, `HasOrganizesCycle`, and `HasDuplicateBrowseNames` under **Objects > ReferenceCases**, in the namespace `http://microsoft.com/Opc/OpcPlc/`. It is disabled by default.

The nodes have fixed identifiers, metadata, and read-only values. `HasMissingTarget` contains a reference to a missing node; direct requests for that node return `BadNodeIdUnknown`. The other folders contain an `Organizes` cycle and two objects with the same BrowseName.

## Heartbeats

The option `--hb` (or `--heartbeats`) adds client-managed heartbeat values to the OPC UA address space. The feature is disabled by default.

The `heartbeats` folder is located directly under **Objects** and contains two readable and writable scalar `UInt32` variables, both initialized to `0`:

- `connectionKeepalive`
- `datasetWriteCounter`

OPC UA clients can write these values to publish a connection keepalive and dataset write counter.

## Stacklight

### Address space and simulation (`--sl`)
The option `--sl` (or `--stacklight`) adds a stacklight to the OPC UA address space using proper OPC UA Industrial Automation (IA) companion specification type definitions. The stacklight is **DI-discoverable**: the `StacklightType` (from the IA spec) implements `IDeviceHealthType` from the DI companion spec.

The `Stacklight` object (typed as `StacklightType`) is located under the DI `DeviceSet` folder, so you can browse to it at **Objects → DeviceSet → Stacklight**. It contains:
- A writable `StacklightMode` property (data type: `StacklightOperationMode`) that controls which lamp is currently active (`0` = Red, `1` = Yellow, `2` = Green). **To change the active color, write the corresponding value to `StacklightMode`** — the lamp switches immediately.
- Three lamp elements (`Lamp_Red`, `Lamp_Yellow`, `Lamp_Green`), each typed as `StackElementLightType` and connected via `HasOrderedComponent` references. Each lamp exposes:
  - `SignalOn` (Boolean) — indicates if the lamp is currently switched on.
  - `SignalColor` (data type: `SignalColor`) — the colour of the lamp.
  - `SignalMode` (data type: `SignalModeLight`) — the lamp behaviour when on (Continuous, Blinking, etc.).
  - `NumberInList` (UInteger) — the lamp's position in the stack (1, 2, 3).

A timer fires once per second and updates the lamp `SignalOn` states to mirror the current `StacklightMode` value, allowing OPC UA clients to subscribe to and visualize stacklight transitions. Writing a new value to `StacklightMode` immediately switches the active lamp.

A simple HTML viewer is also available at `/stacklight.html` on the OPC PLC web endpoint.

## Pumps

### Address space and simulation (`--pu`)
The option `--pu` (or `--pumps`) adds two pumps to the OPC UA address space using the full OPC UA Pumps companion specification (which in turn loads the DI and Machinery companion specifications). The pumps are **DI-discoverable** and **type-discoverable**: each pump is an instance of `PumpType` and carries a DI `Identification` object, so it is reachable via the standard device topology.

The pump objects (`Pump1`, `Pump2`) are located under the DI `DeviceSet` folder, so you can browse to them at **Objects → DeviceSet → Pump1 / Pump2**. Each pump exposes four top-level nodes:
- An `Identification` object (typed as `PumpIdentificationType`) exposing the DI nameplate properties `Manufacturer`, `Model` and `SerialNumber`.
- A `DeviceHealth` variable (data type: `DeviceHealthEnumeration`).
- A `Configuration` functional group (typed as `ConfigurationGroupType`) with the `Design`, `Implementation` and `SystemRequirements` sub-groups. `SystemRequirements` is populated with the static requirement members defined by `SystemRequirementsType` (imported directly from the Pumps NodeSet, e.g. `CompressionRatio`, `Fluid`, `MaximumOutletPressure`, `WorkingTemperature`, ...). The simulated pump variables also live here:
  - Telemetry variables `FlowRate`, `Pressure`, `RotationalSpeed`, `MotorTemperature`, all of type `Double`.
  - `PumpType`-conformant variables in the Pumps namespace (`VolumeFlowRate`, `RatedDifferentialPressure`, `MaximumOutletPressure`, `MaximumInletPressure`), all of type `Double`, so they are surfaced as datapoints by type-based asset discovery. `MaximumOutletPressure` and `MaximumInletPressure` reuse the members already imported from the NodeSet rather than being duplicated.
- An `Events` folder that acts as the event notifier and declares (via `GeneratesEvent`) that it generates the custom `PumpEventType`


A timer fires once per second and updates the simulated variables under `SystemRequirements` with new random values, and each pump raises a custom `PumpEventType` event — carrying the current `PumpId`, `FlowRate` and `Pressure` — sourced from the pump's `Events` folder. OPC UA clients can subscribe to the pump's `Events` folder to receive these events.

## Aggregation

The option `--aggregation` adds three in-memory subsystems under **Objects > Aggregation**, in the namespace `http://microsoft.com/Opc/OpcPlc/Aggregation`. It is disabled by default.

`Temperature` and `Pressure` vary once per second, and `Running` toggles. `StaticValue` changes only through client writes.

- `Sources` contains each subsystem's `ConnectionStatus` and `Data`. The nodes under `Data` use the namespace `http://microsoft.com/Opc/OpcPlc/Aggregation/Subsystem<N>`.
- `MergedData` exposes the available devices. An incomplete Browse reports `UncertainNotAllNodesAvailable` on its final page.
- `SetAvailability` takes three Boolean arguments, one per subsystem, and applies them atomically. `true` makes a subsystem available.
- `Reset` restores availability for all subsystems without resetting their values.

During outages, source Values retain their last-good data and source timestamps with `UncertainNoCommunicationLastUsableValue`. Metadata remains available. Availability changes preserve NodeIds and do not generate model-change events.

## WoT-Con (OPC 10100-1)

### Address space and simulation (`--wotcon`)

The option `--wotcon` enables a **mock-only** implementation of the [OPC UA Web of Things Connectivity (WoT-Con) companion specification, v1.02](https://reference.opcfoundation.org/specs/OPC-10100-1/v1.02/6.3). It is **off by default**.

When enabled, the server exposes a `WoTAssetConnectionManagement` entry point that accepts W3C [Thing Description](https://www.w3.org/TR/wot-thing-description11/) JSON-LD uploads over the OPC UA File API and materializes each TD's properties / actions as OPC UA Variables / Methods linked by `HasWoTComponent`. There is no real southbound protocol — materialized values are driven by a mock simulation that advances once per second (sine, ramp, toggle or rotation depending on the data type), and action handlers return canned outputs. Variables the TD marks `observable: false` keep their seed value.

The server advertises a fixed set of mock protocol bindings on `SupportedWoTBindings`: OPC PLC simulator (`opcplc-sim://`), an always-unreachable test binding (`opcplc-unreachable://`), Modbus TCP (`modbus+tcp://`), HTTP (`http://`, `https://`) and OPC UA (`opc.tcp://`). Uploaded TDs must declare `forms` with an `href` on every property, action and event, and each `href` (resolved against `base`) must use one of these schemes. `CreateAssetForEndpoint` materializes a sample TD for the endpoint's binding, and `ConnectionTest` reports reachability from the endpoint's scheme.

Browseable entry points (namespace `http://opcfoundation.org/UA/WoT-Con/`):

- `WoTAssetConnectionManagement` — top-level management object
- `CreateAsset` — uploads a TD and materializes a new asset
- `DeleteAsset` — removes a previously created asset
- `DiscoverAssets`, `CreateAssetForEndpoint`, `ConnectionTest`, `Configuration` / `License`, `SupportedWoTBindings` — optional members from the spec

See [`src/CompanionSpecs/WotCon/README.md`](src/CompanionSpecs/WotCon/README.md) for the full spec-mapping table, architecture diagram, design notes, and the list of deferred items.

## Chaos mode
Randomly injects errors, closes subscriptions or sessions, expires subscriptions and more. You can use it to test the resiliency of OPC UA clients. To enable start the server with the option `--chaos=True`.

## Reverse connect
The server can establish the TCP connection towards the client (*ReverseHello*, see [OPC UA Part 6](https://reference.opcfoundation.org/Core/Part6/v105/docs/7.1.3)) instead of waiting for the client to connect. This is useful when the server sits behind a firewall or NAT that does not allow inbound connections.

Reverse connect is disabled by default and is enabled by specifying one or more client endpoint URLs:

```bash
dotnet opcplc.dll --pn=50000 --autoaccept --rcc=opc.tcp://client:65300
```

Multiple clients are supported as a comma separated list:

```bash
dotnet opcplc.dll --pn=50000 --autoaccept --rcc=opc.tcp://client1:65300,opc.tcp://client2:65300
```

The timing can be tuned with `--rci` (interval between connection attempts), `--rctm` (timeout waiting for a response) and `--rcrt` (delay before retrying after the client rejected the connection).
The `--rcms` / `--reverseconnectmaxsessioncount` option was removed because SDK 2.0.2 no longer supports per-client reverse-connect session limits. Use `--msec` / `--maxsessioncount` to limit total server sessions.

Notes:
- The client must be configured to accept reverse connections on the given endpoint URL and both applications must trust each other's certificate. Use `--autoaccept` and `--trustowncert` for testing.
- The server keeps sending *ReverseHello* messages at the configured interval. If the client answers with `BadTcpMessageTypeInvalid`, i.e. it does not support or does not want reverse connections, the connection is marked as rejected and retried after `--rcrt`.
- Because the client fetches the server certificate and then closes the channel, the first session can take up to one `--rci` interval to be established.
- The regular server endpoint stays available, so clients can still connect to the server in the usual way.

## Historical Access

Enable one Int32 historian variable and one historical event notifier with `--historian` (alias `--hn`). It is disabled by default.

```bash
dotnet opcplc.dll --pn=50000 --autoaccept --historian
```

The variable is under `OpcPlc/Telemetry/Historian`, in namespace `http://microsoft.com/Opc/OpcPlc/`:

| NodeId identifier | Data type | Sample values |
| --- | --- | --- |
| `s=HistorianInt32` | Int32 | 0, 1, 2, ... |

The implementation adapts the OPC Foundation TestData sample's seeded archive and session-owned history-reader pattern.
The node starts with 1,001 samples spaced ten seconds apart, ending at startup time. Simulation adds a sample every ten
seconds, updates the current value, and retains the newest 2,000 samples in memory. Restarting the server resets history.
The node exposes `Historizing`, history-read access, and historical configuration with sampling interval and archive start.

Use `HistoryRead` with `ReadRawModifiedDetails` and explicitly set `IsReadModified=false`.
Raw reads support forward/reverse ranges, optional bounds, `Source` / `Server` / `Both` timestamps, and continuation points.
The 2.0 SDK rejects `Neither` timestamps for raw history reads. Without bounds,
the ending timestamp is excluded, except when start and end are equal. Empty ranges return `Good_NoData`.
Responses contain at most 100 values per node, or the smaller requested `NumValuesPerNode`. Continue with the returned
token and unchanged request parameters in the same session; release unused tokens with `releaseContinuationPoints=true`.

History is read-only. Modified, processed/aggregate, at-time history, and `HistoryUpdate`, are not implemented.

### Historical events

The object `s=HistorianEvents` in the same folder is an event notifier with `SubscribeToEvents` and `HistoryRead`.
It starts with 1,001 `BaseEventType` events spaced ten seconds apart, ending at startup time. Simulation reports a new
event every ten seconds to subscribers of the notifier, and retains the newest 2,000 events in memory. Each event has
`SourceNode` and `SourceName` of the notifier, `Severity` 500, and the `Message` `Historian event <n>`, where `<n>`
increases by one per event. Restarting the server resets history.

Use `HistoryRead` with `ReadEventDetails` and an `EventFilter` with at least one select clause. Where clauses are
supported. Time ranges, direction, counts, `Good_NoData`, page size (at most 100 events), and continuation points work
as for raw data reads.

## Other features
- Node with special characters in name and NodeId
- Node with long ID (3950 bytes)
- Nodes with large values (10/50 kB string, 100 kB StringArray, 200 kB ByteArray)
- Nodes for testing all datatypes, arrays, methods, permissions, etc. The ReferenceNodeManager of the [OPC UA .NET reference stack](https://github.com/OPCFoundation/UA-.NETStandard) is used for this purpose.
- Limit the number of updates of Slow and Fast nodes. Update the values of the `SlowNumberOfUpdates` and `FastNumberOfUpdates` configuration nodes in the `OpcPlc/SimulatorConfiguration` folder to:
  - `< 0` (default): Slow and Fast nodes are updated indefinitely
  - `0`: Slow and Fast nodes are not updated
  - `> 0`: Slow and Fast nodes are updated the given number of times, then they stop being updated (the value of the configuration node is decremented at every update).
- Nodes with deterministic random GUIDs as node IDs: `--gn=<number_of_nodes>`
- Nodes of type NodeId and ExpandedNodeId with IdType:
  - String
  - Numeric
  - GUID
  - Opaque
- Nodes with 1 kB (ByteString) values: `--vf1k`. The first byte cycles from 0 to 255 in a configurable rate in ms: `--vf1kr`. The values are deterministic but scrambled to ensure that they are not efficiently compressed.
- Load binary *.PredefinedNodes.uanodes file(s) compiled from an XML NodeSet: `--unf=<PredefinedNodes_uanodes>`
- Load *.NodeSet2.xml file(s): `--ns2=<NodeSet2_xml>`
- Node that shows working set memory consumption in MB: Root/Objects/OpcPlc/Telemetry/Special/WorkingSetMB

## OPC UA Methods
| Name                 | Description                                    | Prerequisite                                   |
| -------------------- | ---------------------------------------------- | ---------------------------------------------- |
| ResetTrend           | Reset the trend values to their baseline value | Generate positive or negative trends activated |
| ResetStepUp          | Resets the StepUp counter to 0                 | Generate data activated                        |
| StopStepUp           | Stops the StepUp counter                       | Generate data activated                        |
| StartStepUp          | Starts the StepUp counter                      | Generate data activated                        |
| StopUpdateSlowNodes  | Stops the increase of value of slow nodes      | slow nodes activated                           |
| StopUpdateFastNodes  | Stops the increase of value of fast nodes      | fast nodes activated                           |
| StartUpdateSlowNodes | Start the increase of value of slow nodes      | slow nodes activated                           |
| StartUpdateFastNodes | Start the increase of value of fast nodes      | fast nodes activated                           |

## NuGet
The build generates a `Microsoft.IoTEdge.OpcPlc` NuGet package for embedding the server, for example in
integration tests. It is not published to nuget.org.

The runnable .NET 11 NUnit sample is [samples/OpcUaUnitTests.csproj](samples/OpcUaUnitTests.csproj), using
[samples/OpcPlcBase.cs](samples/OpcPlcBase.cs) and [samples/OpcUaUnitTests.cs](samples/OpcUaUnitTests.cs).
It starts and stops its own server asynchronously, uses isolated temporary PKI, and tests secure reads,
writes, runtime types, restart, and packaged assets. Set `OpcPlcPackageVersion` to the exact version
produced by your build. [samples/nuget.config.sample](samples/nuget.config.sample) supplies a local
`packages` source alongside nuget.org.

See the [clean package-consumer workflow](docs/opc-ua-v2-migration.md#package-consumer) for running the
sample outside the repository against the actual package and its published output. Certificate
auto-acceptance in this isolated sample is for tests only, not production trust configuration.

## Build
Pull requests and pushes to `main` are built and tested by [GitHub Actions](.github/workflows/build.yml).
The `NuGet package age` check fails if a restored package version was published less than 7 days ago (packages owned by Microsoft on nuget.org are exempt). Re-run it after the time it reports.
Release container images (MCR) and the NuGet package are published by an internal Microsoft pipeline; this repository contains no publishing configuration or credentials.

To build and test locally:
~~~powershell
dotnet build opcplc.sln -c Release
dotnet test tests/opc-plc-tests.csproj -c Release
~~~

To build a container image yourself, use the provided Dockerfiles from the root of the repository (requires the full git history for versioning).
For a release build:
~~~powershell
docker build -f Dockerfile.release -t iotedge/opc-plc .
~~~

For a debug build:
~~~powershell
docker build -f Dockerfile.debug -t iotedge/opc-plc:debug .
~~~

## Notes
X.509 certificates:

* Running on Windows natively, you cannot use an application certificate store of type `Directory`, since the access to the private key will fail. Use the option `--at X509Store` in this case.
* Running as Linux Docker container, you can map the certificate stores to the host file system by using the Docker run option `-v <hostpkidirectory>:/app/pki`. This will make the certificate persistent over starts.
* Running as Linux Docker container using an X509Store for the application certificate, you need to use the Docker run option `-v x509certstores:/root/.dotnet/corefx/cryptography/x509stores` and the application option `--at X509Store`
* When running in kubernetes context with certificates mounted as files, use option `--at FlatDirectory`. This enables the OPC UA server to consume both public key and private key certificates directly from the /app/pki/own/ path without expecting the `certs` and `private` subdirectories. Furthermore, certificates of type .crt and .key are accepted.
* When running in kubernetes context and you want the certificate stores persisted as Kubernetes Secrets, use `--at KubernetesSecret`. Each configured store path is sanitized into its own secret name, for example `pki/own` becomes `pki-own` and `pki/trusted` becomes `pki-trusted`. Secret entries stay flat and are differentiated by file extension: certificates use `.der` or PEM-based `.crt`, private keys can use `.pfx` and, for the application certificate store, PEM-based `.pem` or `.key`, and CRLs use `.crl`. Use `--ksns <namespace>` to pin the namespace, or let the server auto-detect it in-cluster.
  Certificate enumeration returns each thumbprint once, even when it appears under several Secret keys. PEM entries
  are read by the OPC UA SDK reader, which examines at most 99 certificate blocks per entry.
  Deleting a certificate removes all its copies, including deployment-seeded PEM entries.
  PEM deletion removes only matching certificate blocks, preserving other content (including inline keys and
  unrecognized blocks); a deletion that would change how the remaining content is read is refused.
  Companion `.pfx`, `.pem`, and `.key` entries (extension case is ignored) are removed only when they belong to
  the deleted certificate. A `.pfx` is judged by the certificates it holds private keys for, ignoring chain
  certificates; a password-protected one is removed only if it is the store's own `<THUMBPRINT>.pfx`. A `.pem` or
  `.key` key is kept while a surviving certificate with the same entry basename uses it. Unreadable or encrypted
  material is otherwise preserved; warnings identify entries requiring manual cleanup.
  As with the SDK directory store, deletion is permanent: when a failed GDS push is rolled back, the deleted
  certificate is added back as `<THUMBPRINT>.der`, but deleted seeded entries and private keys are not restored.
  For Secrets of type `kubernetes.io/tls`, deleted `tls.crt` or `tls.key` entries are retained as empty values
  because Kubernetes requires both keys and does not allow changing the Secret type. Secret identity and metadata
  are preserved. Empty values do not provide a usable TLS identity; use an `Opaque` Secret for general certificate stores.

GDS push service support:

* OPC PLC exposes the standard OPC UA Server Configuration methods used by GDS push (for example `CreateSigningRequest`, `GetRejectedList`, `UpdateCertificate`, and `ApplyChanges`).
* Access to these methods follows OPC UA security requirements: use a secure endpoint (`Sign & Encrypt`) and administrator credentials. There are no built-in credentials: an admin account only exists when you supply one with `--au` / `--ac`.
* GDS push supports `Directory`, `FlatDirectory`, and `KubernetesSecret` certificate store modes.
  SDK 2.0.1 supports custom-store certificate update and rotation as described in the
  [migration notes](docs/opc-ua-v2-migration.md#connector-preview-1-regressions).
* Regenerating a CSR key requires a nonce of at least 32 bytes. PLC supplies durable pending-key
  storage for all three store modes, isolated from active application certificates.
  `Directory` retains the SDK-compatible `pending/<scope-hash>` subdirectory,
  `FlatDirectory` uses a sibling directory named `<own-path>.pending-<scope-hash>`, and
  `KubernetesSecret` stores the pending key and its creation time as separate, scoped data entries
  in the existing own-certificate Secret. The pending entries are not exposed as application
  certificates. Preserve this storage across restarts and allow the PLC to list and update the
  existing Secret; no additional Secret `create` permission is needed. A denied Secret read or write is
  logged and reported to the OPC UA client as `BadUserAccessDenied`.
  `UpdateCertificate` stages the signed certificate without consuming the key; successful activation
  through `ApplyChanges` consumes it. Unused regenerated keys expire after 24 hours and are deleted
  on the next pending-key access. Reopening the store, saving the same pending key again, or restoring
  a claimed key after a failed activation does not extend its original lifetime. A new key replaces
  the previous pending key for the same certificate group and type and starts a new lifetime.
  Older Directory/FlatDirectory pending entries without creation metadata begin their 24-hour
  lifetime on first access. Outstanding CSRs from previews that used a separate Kubernetes pending
  Secret must be regenerated after upgrading; those legacy Secrets are not migrated or deleted.

Short example (C# with OPC Foundation GDS client), assuming the server was started with
`--au myadmin --ac <your-password>`:

~~~csharp
using Opc.Ua;
using Opc.Ua.Gds.Client;
using System.Text;

var client = new ServerPushConfigurationClient(appConfig)
{
  AdminCredentials = new UserIdentity(new UserNameIdentityToken
  {
    UserName = "myadmin",
    DecryptedPassword = Encoding.UTF8.GetBytes("<your-password>")
  })
};

await client.ConnectAsync("opc.tcp://localhost:50000");

byte[] csr = await client.CreateSigningRequestAsync(
  client.DefaultApplicationGroup,
  client.ApplicationCertificateType,
  subjectName: null,
  regeneratePrivateKey: false,
  nonce: [1, 2, 3, 4]);

// Submit CSR to your CA / GDS workflow, then call UpdateCertificateAsync(...)
// with the returned certificate chain and finally:
await client.ApplyChangesAsync();
await client.DisconnectAsync();
~~~

CLI start example for FlatDirectory mode:

~~~powershell
dotnet opcplc.dll --at FlatDirectory --ap pki/own --tp pki/trusted --ip pki/issuer --rp pki/rejected
~~~

CLI start example for KubernetesSecret mode:

~~~powershell
dotnet opcplc.dll --at KubernetesSecret --ksns opcplc --ap pki/own --tp pki/trusted --ip pki/issuer --rp pki/rejected --tup pki/trusted-user --uip pki/issuer-user
~~~

User authentication:

* Anonymous and X.509 certificate authentication are enabled by default. Username/password authentication is **disabled** by default and there are no built-in credentials.
* Anonymous sessions have the same access as before OPC UA SDK 2.0.3: they can read, write and call methods. OPC PLC opts out of the SDK 2.0.3 hosting default that makes anonymous sessions read-only. Use `--daa` to disable anonymous access entirely.
* To enable it, supply your own accounts: `--au`/`--ac` for the admin user (granted the SecurityAdmin/ConfigureAdmin roles, required for GDS push) and/or `--du`/`--dc` for a non-privileged user. Each username must be supplied together with its password.
* The server refuses to start if all authentication mechanisms are disabled, i.e. `--daa` and `--dca` are set and no username/password credentials were supplied.
* `--dua` suppresses username/password authentication even when credentials are configured.

User certificate-based authentication:

* The OPC PLC server supports X.509 certificate-based user authentication in addition to anonymous and username/password authentication.
* Use `--tup` or `--trustedusercertstorepath` to specify the path where trusted user certificates are stored (default: `pki/trusted-user`).
* Use `--uip` or `--userissuercertstorepath` to specify the path where issuer certificates for user certificate chain validation are stored (default: `pki/issuer-user`).
* Add trusted user certificates using `--tuf` or `--addtrustedusercertfile` (file path) or `--tub` or `--addtrustedusercertbase64` (base64 string). Multiple certificates can be provided as comma-separated values.
* Add user issuer certificates using `--uif` or `--adduserissuercertfile` (file path) or `--uib` or `--adduserissuercertbase64` (base64 string). Multiple certificates can be provided as comma-separated values.

Creating a user certificate with OpenSSL:

To create a self-signed user certificate for testing purposes, use the following OpenSSL commands:

~~~powershell
# Generate a self-signed certificate with private key in .der format
openssl req -x509 -newkey rsa:2048 -keyout user.pem -out user.der  -outform der -sha256 -days 365 -nodes `
	-subj "/CN=test user" `
	-addext "keyUsage=critical, nonRepudiation, digitalSignature, keyEncipherment, dataEncipherment, keyCertSign" `
	-addext "extendedKeyUsage = critical, clientAuth" `
	-addext "basicConstraints=CA:FALSE"

# Create a PFX file (optional, for client use)
openssl pkcs12 -export -inkey user.pem -in user.der -out user.pfx -password pass:TestP@ssw0rd123
~~~

After generating the certificate, add the public key to the trusted user certificate store:
~~~powershell
dotnet opcplc.dll --tuf user.der
~~~

Alternatively, you can manually copy the certificate to the trusted user certificate store directory:
~~~powershell
# Create the directory if it doesn't exist
mkdir -p pki/trusted-user/certs

# Copy the certificate file
cp user.der pki/trusted-user/certs/
~~~

For Docker, mount the PKI directory and copy the certificate:
~~~powershell
# Copy certificate to your local PKI directory
mkdir -p ./pki/trusted-user/certs
cp user.der ./pki/trusted-user/certs/

# Run the container with the PKI directory mounted
docker run --rm -it -p 50000:50000 -v $(pwd)/pki:/app/pki mcr.microsoft.com/iotedge/opc-plc:latest
~~~

Client configuration for user certificate authentication:

When connecting to the OPC PLC server using certificate-based user authentication, OPC UA clients must provide both the public certificate and private key. The format depends on the client implementation:

* **Separate files**: Some clients require the public certificate (`.der` or `.crt` file) and private key (`.pem` or `.key` file) as separate files.
* **PFX/PKCS#12 format**: Other clients accept a single `.pfx` (or `.p12`) file that contains both the public certificate and private key, along with the password used to protect the private key.

Note: Only the public certificate (`.der` or `.crt`) needs to be added to the server's trusted user certificate store using the `--tuf` option. The private key remains with the client and is used to prove the user's identity during session establishment.

Disabling certificate authentication:

* Certificate authentication can be disabled using the `--dca` or `--disablecertauth` flag.

## Resources
- [The OPC Foundation OPC UA .NET reference stack](https://github.com/OPCFoundation/UA-.NETStandard)

## Command-line reference
```
Usage: dotnet opcplc.dll [<options>]

OPC UA PLC for different data simulation scenarios.
To exit the application, press CTRL-C while it's running.

Use the following format to specify a list of strings:
"<string 1>,<string 2>,...,<string n>"
or if one string contains commas:
""<string 1>","<string 2>",...,"<string n>""

Options:
      --lf, --logfile=VALUE  the filename of the logfile to use.
                               Default: './hostname-port-plc.log'
      --lt, --logflushtimespan=VALUE
                             the timespan in seconds when the logfile should be
                               flushed.
                               Default: 00:00:30 sec
      --ll, --loglevel=VALUE the loglevel to use (allowed: critical, error,
                               warn, info, debug, trace).
                               Default: info
      --sc, --simulationcyclecount=VALUE
                             count of cycles in one simulation phase.
                               Default: 50 cycles
      --ct, --cycletime=VALUE
                             length of one cycle time in milliseconds.
                               Default: 100 ms
      --ei, --eventinstances=VALUE
                             number of event instances.
                               Default: 0
      --er, --eventrate=VALUE
                             rate in milliseconds to send events.
                               Default: 1000
      --pn, --portnum=VALUE  the server port of the OPC server endpoint.
                               Default: 50000
      --op, --path=VALUE     the endpoint URL path part of the OPC server
                               endpoint.
                               Default: ''
      --ph, --plchostname=VALUE
                             the fully-qualified hostname of the PLC.
                               Default: hostname
      --ol, --opcmaxstringlen=VALUE
                             the max length of a string OPC can transmit/
                               receive.
                               Default: 4194304
      --otlpee, --otlpendpoint=VALUE
                             the endpoint URI to which the OTLP exporter is
                               going to send information.
                               Default: ''
      --otlpei, --otlpexportinterval=VALUE
                             the interval for exporting OTLP information in
                               seconds.
                               Default: 60
      --otlpep, --otlpexportprotocol=VALUE
                             the protocol for exporting OTLP information.
                               (allowed values: grpc, protobuf).
                               Default: grpc
      --otlpub, --otlpublishmetrics=VALUE
                             how to handle metrics for publish requests.
                               (allowed values: disable=Always disabled, enable=
                               Always enabled, auto=Auto-disable when sessions >
                                40 or monitored items > 500).
                               Default: auto
      --lr, --ldsreginterval=VALUE
                             the LDS(-ME) registration interval in ms. If 0,
                               then the registration is disabled.
                               Default: 0
      --aa, --autoaccept     all certs are trusted when a connection is
                               established.
                               Default: False
      --rcc, --reverseconnectclients=VALUE
                             enable reverse connect (ReverseHello) and dial out
                               to the given client endpoint URLs, e.g. 'opc.tcp:
                               //client:65300' (comma separated values).
                               Default: reverse connect is disabled
      --rci, --reverseconnectinterval=VALUE
                             the interval in ms between reverse connect
                               attempts.
                               Default: 15000
      --rctm, --reverseconnecttimeout=VALUE
                             the timeout in ms to wait for a response to a
                               reverse connect attempt.
                               Default: 30000
      --rcrt, --reverseconnectrejecttimeout=VALUE
                             the timeout in ms before retrying a reverse
                               connection that the client rejected.
                               Default: 60000
      --rsha1, --rejectsha1  reject SHA1 signed certificates.
                               Default: False
      --mks, --mincertkeysize=VALUE
                             the minimum certificate key size allowed.
                               Default: 2048
      --drurs, --dontrejectunknownrevocationstatus
                             Don't reject chain validation with CA certs with
                               unknown revocation status, e.g. when the CRL is
                               not available or the OCSP provider is offline.
                               Default: False
      --ut, --unsecuretransport
                             enables the unsecured transport.
                               Default: False
      --to, --trustowncert   the own certificate is put into the trusted
                               certificate store automatically.
                               Default: False
      --msec, --maxsessioncount=VALUE
                             maximum number of parallel sessions.
                               Default: 100
      --mset, --maxsessiontimeout=VALUE
                             maximum time that a session can remain open
                               without communication in milliseconds.
                               Default: 3600000
      --msuc, --maxsubscriptioncount=VALUE
                             maximum number of subscriptions.
                               Default: 100
      --mqrc, --maxqueuedrequestcount=VALUE
                             maximum number of requests that will be queued
                               waiting for a thread.
                               Default: 2000
      --at, --appcertstoretype=VALUE
                             the own application cert store type.
                               (allowed values: Directory, X509Store,
                               FlatDirectory, KubernetesSecret)
                               Default: 'Directory'
      --ap, --appcertstorepath=VALUE
                             the path where the own application cert should be
                               stored.
                               Default (depends on store type):
                               X509Store: 'CurrentUser\UA_MachineDefault'
                               Directory: 'pki\own'
                               FlatDirectory: 'pki\own'
                               KubernetesSecret: 'pki\own' (mapped to a
                               sanitized Kubernetes secret name)
      --ksns, --kubernetessecretnamespace=VALUE
                             the namespace used for KubernetesSecret
                               certificate stores.
                               Default: auto-detect in cluster, otherwise
                               'default'
      --kcfg, --kuberneteskubeconfig=VALUE
                             the kubeconfig file used for KubernetesSecret
                               certificate stores when not running in cluster.
      --tp, --trustedcertstorepath=VALUE
                             the path of the trusted cert store.
                               Default 'pki\trusted'
      --rp, --rejectedcertstorepath=VALUE
                             the path of the rejected cert store.
                               Default 'pki\rejected'
      --ip, --issuercertstorepath=VALUE
                             the path of the trusted issuer cert store.
                               Default 'pki\issuer'
      --tup, --trustedusercertstorepath=VALUE
                             the path of the trusted user cert store.
                               Default 'pki\trusted-user'
      --uip, --userissuercertstorepath=VALUE
                             the path of the user issuer cert store.
                               Default 'pki\issuer-user'
      --csr                  show data to create a certificate signing request.
                               Default 'False'
      --ab, --applicationcertbase64=VALUE
                             update/set this application's certificate with the
                               certificate passed in as base64 string.
      --af, --applicationcertfile=VALUE
                             update/set this application's certificate with the
                               specified file.
      --pb, --privatekeybase64=VALUE
                             initial provisioning of the application
                               certificate (with a PEM or PFX format) requires
                               a private key passed in as base64 string.
      --pk, --privatekeyfile=VALUE
                             initial provisioning of the application
                               certificate (with a PEM or PFX format) requires
                               a private key passed in as file.
      --cp, --certpassword=VALUE
                             the optional password for the PEM or PFX or the
                               installed application certificate.
      --tb, --addtrustedcertbase64=VALUE
                             adds the certificate to the application's trusted
                               cert store passed in as base64 string (comma
                               separated values).
      --tf, --addtrustedcertfile=VALUE
                             adds the certificate file(s) to the application's
                               trusted cert store passed in as base64 string (
                               multiple comma separated filenames supported).
      --ib, --addissuercertbase64=VALUE
                             adds the specified issuer certificate to the
                               application's trusted issuer cert store passed
                               in as base64 string (comma separated values).
      --if, --addissuercertfile=VALUE
                             adds the specified issuer certificate file(s) to
                               the application's trusted issuer cert store (
                               multiple comma separated filenames supported).
      --tub, --addtrustedusercertbase64=VALUE
                             adds the certificate to the application's trusted
                               user cert store passed in as base64 string (
                               comma separated values).
      --tuf, --addtrustedusercertfile=VALUE
                             adds the certificate file(s) to the application's
                               trusted user cert store (multiple comma
                               separated filenames supported).
      --uib, --adduserissuercertbase64=VALUE
                             adds the specified issuer certificate to the
                               application's user issuer cert store passed in
                               as base64 string (comma separated values).
      --uif, --adduserissuercertfile=VALUE
                             adds the specified issuer certificate file(s) to
                               the application's user issuer cert store (
                               multiple comma separated filenames supported).
      --rb, --updatecrlbase64=VALUE
                             update the CRL passed in as base64 string to the
                               corresponding cert store (trusted or trusted
                               issuer).
      --uc, --updatecrlfile=VALUE
                             update the CRL passed in as file to the
                               corresponding cert store (trusted or trusted
                               issuer).
      --rc, --removecert=VALUE
                             remove cert(s) with the given thumbprint(s) (comma
                               separated values).
      --daa, --disableanonymousauth
                             flag to disable anonymous authentication.
                               Default: False
      --dua, --disableusernamepasswordauth
                             flag to disable username/password authentication,
                               even when credentials are configured.
                               Default: username/password authentication is
                               only offered when credentials are supplied via
                               adminuser/adminpassword or defaultuser/
                               defaultpassword.
      --dca, --disablecertauth
                             flag to disable certificate authentication.
                               Default: False
      --au, --adminuser=VALUE
                             the username of the admin user, which is permitted
                               to configure the server (e.g. GDS push).
                               Requires 'adminpassword'.
                               Default: not set, no admin user exists.
      --ac, --adminpassword=VALUE
                             the password of the admin user. Requires
                               'adminuser'.
                               Default: not set.
      --du, --defaultuser=VALUE
                             the username of the default, non-privileged user.
                               Requires 'defaultpassword'.
                               Default: not set.
      --dc, --defaultpassword=VALUE
                             the password of the default user. Requires
                               'defaultuser'.
                               Default: not set.
      --alm, --alarms        add alarm simulation to address space.
                               Default: False
      --ses, --simpleevents  add simple events simulation to address space.
                               Default: False
      --wotcon               add WoT-Con (Web of Things Connectivity) companion
                               spec to address space.
                               Default: False
      --aggregation          add aggregation simulation to address space.
                               Default: False
      --dalm, --deterministicalarms=VALUE
                             add deterministic alarm simulation to address
                               space.
                               Provide a script file for controlling
                               deterministic alarms.
      --sp, --showpnjson     show OPC Publisher configuration file using IP
                               address as EndpointUrl.
                               Default: False
      --sph, --showpnjsonph  show OPC Publisher configuration file using
                               plchostname as EndpointUrl.
                               Default: False
      --spf, --showpnfname=VALUE
                             filename of the OPC Publisher configuration file
                               to write when using options sp/sph.
                               Default: pn.json
      --wp, --webport=VALUE  web server port for health endpoints, stacklight and
                               OPC Publisher configuration file (0 disables
                               HTTP).
                               Default: 8080
      --cdn, --certdnsnames=VALUE
                             add additional DNS names or IP addresses to this
                               application's certificate (comma separated
                               values; no spaces allowed).
                               Default: DNS hostname
      --chaos                run the server in Chaos mode. Randomly injects
                               errors, closes sessions and subscriptions etc.
                               Default: False
  -h, --help                 show this message and exit
      --b2ts, --boiler2tempspeed=VALUE
                             Boiler #2 temperature change speed in degrees per
                               second.
                               Default: 1
      --b2bt, --boiler2basetemp=VALUE
                             Boiler #2 base temperature to reach when not
                               heating.
                               Default: 10
      --b2tt, --boiler2targettemp=VALUE
                             Boiler #2 target temperature to reach when heating.
                               Default: 80
      --b2mi, --boiler2maintinterval=VALUE
                             Boiler #2 required maintenance interval in seconds.
                               Default: 300
      --b2oi, --boiler2overheatinterval=VALUE
                             Boiler #2 overheat interval in seconds.
                               Default: 120
      --nv, --nodatavalues   do not generate data values.
                               Default: False
      --gn, --guidnodes=VALUE
                             number of nodes with deterministic GUID IDs.
                               Default: 1
      --hn, --historian     enable one historical-access node (Int32) and one
                               historical event notifier.
                               Default: disabled
      --nd, --nodips         do not generate dip data.
                               Default: False
      --fn, --fastnodes=VALUE
                             number of fast nodes.
                               Default: 1
      --fr, --fastrate=VALUE rate in seconds to change fast nodes.
                               Default: 1
      --ft, --fasttype=VALUE data type of fast nodes (UInt|Double|Bool|
                               UIntArray).
                               Default: UInt
      --ftl, --fasttypelowerbound=VALUE
                             lower bound of data type of fast nodes.
                               Default: min value of node type.
      --ftu, --fasttypeupperbound=VALUE
                             upper bound of data type of fast nodes.
                               Default: max value of node type.
      --ftr, --fasttyperandomization=VALUE
                             randomization of fast nodes value.
                               Default: False
      --fts, --fasttypestepsize=VALUE
                             step or increment size of fast nodes value.
                               Default: 1
      --fsi, --fastnodesamplinginterval=VALUE
                             rate in milliseconds for pn.json client to sample
                               fast nodes.
                               Default: 0
      --vfr, --veryfastrate=VALUE
                             rate in milliseconds to change fast nodes.
                               Default: 1000
      --hb, --heartbeats     add heartbeat nodes to the address space.
                               Default: False
      --nn, --nonegtrend     do not generate negative trend data.
                               Default: False
      --ns2, --nodeset2file=VALUE
                             the *.NodeSet2.xml file that contains the nodes to
                               be created in the OPC UA address space (multiple
                               comma separated filenames supported).
      --np, --nopostrend     do not generate positive trend data.
                               Default: False
      --pu, --pumps          add pump simulation (2 pumps based on the OPC UA
                               Pumps companion spec) to address space.
                               Default: False
      --referencecases       add static reference cases to address space.
                               Default: False
      --sn, --slownodes=VALUE
                             number of slow nodes.
                               Default: 1
      --sr, --slowrate=VALUE rate in seconds to change slow nodes.
                               Default: 10
      --st, --slowtype=VALUE data type of slow nodes (UInt|Double|Bool|
                               UIntArray).
                               Default: UInt
      --stl, --slowtypelowerbound=VALUE
                             lower bound of data type of slow nodes.
                               Default: min value of node type.
      --stu, --slowtypeupperbound=VALUE
                             upper bound of data type of slow nodes.
                               Default: max value of node type.
      --str, --slowtyperandomization=VALUE
                             randomization of slow nodes value.
                               Default: False
      --sts, --slowtypestepsize=VALUE
                             step or increment size of slow nodes value.
                               Default: 1
      --ssi, --slownodesamplinginterval=VALUE
                             rate in milliseconds for pn.json client to sample
                               slow nodes.
                               Default: 0
      --ns, --nospikes       do not generate spike data.
                               Default: False
      --sl, --stacklight     add stacklight simulation to address space.
                               Default: False
      --unf, --uanodesfile=VALUE
                             the binary *.PredefinedNodes.uanodes file that
                               contains the nodes to be created in the OPC UA
                               address space (multiple comma separated
                               filenames supported), use ModelCompiler.cmd <
                               ModelDesign> to compile.
      --nf, --nodesfile=VALUE
                             the filename that contains the list of nodes to be
                               created in the OPC UA address space.
      --vfbs, --veryfastbsnodes=VALUE
                             number of very fast ByteString nodes.
                               Default: 1
      --vfbss, --veryfastbssize=VALUE
                             size in bytes to change very fast ByteString nodes
                               (min. 1).
                               Default: 1024
      --vfbsr, --veryfastbsrate=VALUE
                             rate in ms to change very fast ByteString nodes.
                               Default: 1000
```
