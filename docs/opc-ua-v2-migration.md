# OPC UA 2.0 migration

Status as of **2026-12-17**: OPC PLC uses exact **2.0.4** SDK packages.
Debug and Release builds use the same public SDK packages, including the model generator.
The PLC's Debug configuration and debugger image remain available, but SDK binaries are Release-built.
Test clients now use native runtime type loading and managed
sessions instead of the Reflection.Emit package and raw sessions. Historical head `f8e90ec` includes
client modernization, Boiler1 project removal, and main integration, but predates the public-package
Debug configuration described here. Recorded main-integration Release and
Debug suites each passed **908 tests, 0 failed, 0 skipped**; the earlier 903-test results predate main
integration. A hosted run passed Linux build/tests and image validation for the published
head. Review fixes described below are local follow-up changes, not covered by that hosted run.

### Official SDK 2.0.4 adoption

All seven central pins, including the model generator, and the standalone sample client use
`[2.0.4]`. The [2.0.4 release notes](https://github.com/OPCFoundation/UA-.NETStandard/releases/tag/2.0.4)
list no API breaks since 2.0.3. The applicable [migration guides at review time](https://github.com/OPCFoundation/UA-.NETStandard/tree/d9582cbc26eecb7a2c83adf20549836d535f61e3/docs/migrate)
are `2.0.x` and `2.0.3`.

- **Event history:** a filter with both valid and invalid select clauses can have a good overall
  status. Unlike subscriptions, HistoryRead cannot return per-clause errors. The PLC now checks
  `HasSelectClauseErrors` as well as `Status`, matching the SDK's `AsyncCustomNodeManager` check
  before dispatch. Both mixed and wholly invalid filters must return `BadEventFilterInvalid`
  without a continuation point.
- **Authentication and endpoints:** the SDK now scopes user lockouts by account and client.
  The PLC uses the SDK's defaults. The change to anonymous token advertisement on WSS does not
  apply to the PLC's `opc.tcp` endpoints. Anonymous access and `--daa` are unchanged.
- **Migration checks:** the 2.0.4 migration analyzer was run without its compatibility shims.
  Compiler diagnostics cover obsolete APIs, including `UA0031`, separately. The async factories,
  managed clients, GDS `ApplyChanges` calls, model-change tracking and separate simulation clock
  described below remain applicable.
- **Future 2.1 work:** the [2.1 guide](https://github.com/OPCFoundation/UA-.NETStandard/tree/d9582cbc26eecb7a2c83adf20549836d535f61e3/docs/migrate/2.1)
  changes the server and node-manager contracts. Revisit `ReverseConnectServer`, configuration
  and diagnostics managers, WoT-Con `CallAsync`, historian overrides, and variable and method
  callbacks when targeting 2.1. These are supported 2.0.4 APIs, not 2.0.4 migration failures.

Validation on Windows with .NET SDK 11.0.101:

- Debug and Release builds: zero warnings or errors. No migration diagnostics from the 26 analyzer
  rules on the application, tests or standalone sample, including informational diagnostics.
- Release with all 11 direct and transitive OPC Foundation packages restored from NuGet.org into
  an empty cache: **1,277 passed, 0 failed, 2 skipped** (existing pending-key layout cases).
- Standalone consumer against the locally built package: **8 passed**. The configured package
  mirror did not list 2.0.4 on a cold restore. A temporary NuGet configuration mapped
  `OPCFoundation.*` to the official NuGet.org v2 feed and kept dependency auditing enabled.

### Official SDK 2.0.3 adoption

All seven central SDK pins and the standalone sample client use stable `2.0.3`, following the
[upstream 2.0.3 migration guidance](https://github.com/OPCFoundation/UA-.NETStandard/tree/release/2.0/docs/migrate/2.0.3)
and the [2.0.3 release notes](https://github.com/OPCFoundation/UA-.NETStandard/releases/tag/2.0.3).

- **Synchronous node-manager API (`UA0031`):** no changes needed. Every OPC PLC manager already
  derives from `AsyncCustomNodeManager` and is registered through `IAsyncNodeManagerFactory`, and
  none uses `CustomNodeManager2`, `INodeManager*`, `INodeManagerFactory`, `AddSyncNodeManager`,
  `IMasterNodeManager.NodeManagers` or the SDK factories that became async-only. Namespace indexes
  are unchanged because all factories were already asynchronous. The SDK reports `UA0031` through
  `[Obsolete]`, so the warning-free build verifies this.
- **Predefined-node registration:** calls to the obsolete
  `AddPredefinedNodeAsync(context, node, ct)` pass `PredefinedNodeRegistration.TopLevel`, which is
  what the obsolete overload did. A test override moved to the registration overload, which the
  SDK also calls for every child node. The aggregation simulation (#615) and static reference cases
  (#614), merged from `preview` after the upgrade, were migrated the same way (two aggregation
  calls); their 25 tests pass on 2.0.3 with the fail-closed permission checks and browse limits.
- **History continuation points:** historian raw and event reads use
  `OperationContext.RestoreHistoryContinuationPoint` / `SaveHistoryContinuationPoint` instead of the
  context-free `ISessionContinuationPoints.RestoreHistory` / `SaveHistory`, so points are bound to
  their HistoryRead request.
- **Namespace metadata workaround removed:** 2.0.3's `NamespaceMetadataRegistry` recognizes untyped
  `NamespaceMetadataType` objects from plain NodeSet imports, so it no longer adds an empty duplicate
  under `Server/Namespaces`. The 2.0.2 `NamespaceMetadataImport` helper is deleted and the six
  NodeSet loaders use `UANodeSet.Import` again. The `NamespaceMetadataTests` regression tests pass
  unchanged, and user `--nodeset` files are now covered too. The PLC-namespace version override in
  `PlcServer.PublishNamespaceMetadataAsync` stays: those namespaces have no NodeSet metadata, and
  the `opcplc` executable emits no `ModelDependency` attributes for the SDK to read.
- The other SDK issues reported during the 2.0.2 adoption are also fixed in 2.0.3: NodeSet linking
  no longer keeps both a typed slot child and the generic imported child, the Onboarding model
  declares the GDS version (no more `MODELGEN012` in the test project), and `UA0021` no longer
  reports members named `CertificateValidator`. None needed an OPC PLC change.
- **Anonymous access (behavior preserved):** hosted 2.0.3 servers make anonymous sessions read-only
  unless configured otherwise. OPC PLC sets `OpcUaServerOptions.AnonymousAccess = Unrestricted`
  in `PlcServerHost`, so anonymous clients can still write and call methods; `--daa` still
  disables anonymous authentication. Without it, 105 existing tests failed with
  `BadUserAccessDenied`.
- 2.0.3 also adds per-client resource limits, fail-closed permission checks and classic
  subscriptions on the V2 engine. No other OPC PLC change was needed for them; the full suite
  passes with the defaults.
- Restore: the configured package proxy did not yet list 2.0.3 (released 2026-12-04), so local
  restores used a session-only config with `https://www.nuget.org/api/v2/` as the package source
  and the proxy as `auditSources`. Auditing stayed enabled and no persistent feed settings changed.

Architecture alignment with 2.0.x (follows the upstream
[migration guides](https://github.com/OPCFoundation/UA-.NETStandard/tree/master/docs/migrate)):

- **Async startup and disposal:** `Program.Main` awaits `OpcPlcServer.StartAsync` instead of blocking
  on it. `PlcServer` and `WotConNodeManager` clean up in `DisposeAsyncCore`. `StandardServer.DisposeAsync`
  never calls `Dispose(bool)`, and `AsyncCustomNodeManager.Dispose(bool)` must not block, so cleanup in
  `Dispose(bool)` was skipped or blocked a thread. Chaos stop is awaited in `OnServerStoppingAsync`.
- **WoT-Con model-change events:** assets get a `NodeVersion` (`EnableModelChangeTrackingFor`), the
  Part 5 §9.32.2 precondition for model-change events. The SDK's `ModelChangeAggregator` /
  `EmitModelChange` and the automatic `DeleteNodeAsync` emission replace the hand-built
  `GeneralModelChangeEvent`, and the asset's `NodeVersion` is bumped on every change. The event
  shape is unchanged: source `Server`, one change for the asset, `AffectedType` `BaseObjectType`.
  A TD upload deletes its replaced nodes with `emitModelChange: false` and reports one aggregated
  `ReferenceAdded`/`ReferenceDeleted` change on the asset, not one event per node. A rollback of an
  unannounced asset emits nothing.
- **Single simulation clock:** WoT-Con timestamps, `LastModifiedTime` and seed values, plus
  deterministic alarm `Time`/`EnableTime`/`ActiveTime`, read `TimeService` like the other simulators.
  Before, they read the wall clock while their timers ran on `TimeService`. The deterministic-alarm
  model reads the clock through the `SystemHandle` backend. The SDK's own `TimeProvider` is left on the
  system clock on purpose: 2.0.3 uses it for request deadlines (`RequestManager`) and session
  admission, and tests move `TimeService` forward by whole timer periods, which would expire pending
  Publish requests. The AlarmCondition, Reference and SimpleEvents samples keep their wall-clock
  `System.Threading.Timer` loops unchanged.

Validation results (Windows, .NET SDK 10.0.404):

- Release and Debug solution builds: zero warnings and errors.
- `dotnet test tests\opc-plc-tests.csproj -c Release --no-build --no-restore --blame-hang-timeout 10m`:
  **1,230 passed, 0 failed, 2 skipped** with the architecture alignment above, on a clean
  `--no-incremental` build (1,229 before the new WoT-Con upload model-change test; 1,204 before
  merging `preview`; the skips are the existing pending-key layout cases). Before the
  `AnonymousAccess` setting, 112 failed (105 with `BadUserAccessDenied`).
- Debug, historian, WoT-Con, Boiler2, simulator nodes, deterministic alarms, reference model,
  namespace metadata, user authentication and server event tests: **421 passed, 0 failed**. After
  the architecture alignment, the Debug WoT-Con, deterministic alarm, alarm model, server lifecycle,
  server event and readiness tests: **169 passed, 0 failed**.
- `tools\scripts\test-package.ps1` standalone consumer against the locally built package:
  **8 passed**.

### Official SDK 2.0.2 adoption

All seven central SDK pins and the standalone sample client use stable `2.0.2`, following the
[upstream 2.0.x migration guidance](https://github.com/OPCFoundation/UA-.NETStandard/tree/master/docs/migrate/2.0.x).

- Hosted node managers are constructed through `IAsyncNodeManagerFactory` registrations passed to
  `MasterNodeManager`. Factory namespace declarations retain the existing registration order,
  including DI at namespace index 2 and PLC application nodes at index 3.
- Runtime lifecycle tests use `LifecycleChange` / `ApplyAsync` and await retirement after removal.
- Source-generated logging uses the public `Logger` property without a duplicate backing field.
  The application logging builder enables the SDK's classified-data redaction pipeline.
- Classic-subscription regression tests construct subscriptions with an explicit telemetry context
  instead of the obsolete `ISession.DefaultSubscription` template and explicitly enable publishing;
  they continue testing the classic API.
- Alarm source updates use a domain lock separate from manager-handle lookup. SDK event delivery can
  await permission lookup on another thread, so sharing those locks deadlocks subscribed simulations.
  The existing authenticated and anonymous server-event responsiveness tests cover this regression.
- Generated DI support placeholders and WoT asset endpoints now preserve missing declared values as
  null Variants. Equivalence tests require those nulls instead of the former empty ByteString and
  typed-null String exceptions; the obsolete exception-helper tests are removed.
- Certificate-startup logging assertions use the SDK event name, not a pooled log-state object's
  formatted text after the log call has returned.
- **Intentional CLI change:** `--rcms` / `--reverseconnectmaxsessioncount` and
  `OpcApplicationConfiguration.ReverseConnectMaxSessionCount` are removed. SDK 2.0.2 ignores its obsolete
  per-client limit. Reverse-connect URLs and timing options remain supported; `--msec` /
  `--maxsessioncount` continues to cap total server sessions.
- NodeSet2 imports type their `NamespaceMetadataType` objects as `NamespaceMetadataState`, with each
  property in its generated slot (`NamespaceMetadataImport`; removed again with SDK 2.0.3, which
  fixes this in the SDK). The SDK's namespace metadata publisher
  and registry only recognize typed metadata; a generic import made them add a second, empty object
  under `Server/Namespaces` for DI, IA, Machinery, Pumps, WoT-Con and Boiler, so clients could read a
  null `NamespaceVersion`. NodeIds and values are unchanged; this behavior already existed with 2.0.1.
  The PLC's own namespaces (the application namespace and every `http://microsoft.com/Opc/OpcPlc/` URI)
  have no NodeSet metadata, so `PlcServer.PublishNamespaceMetadataAsync` fills their empty
  `NamespaceVersion` and `NamespacePublicationDate` with the PLC version and commit date after the SDK
  publishes them; NodeSet-provided values such as Boiler's `1.00` are kept. User-supplied `--nodeset`
  files keep the generic import, and the SDK's own Diagnostics namespace keeps the SDK's values.
- The upstream migration analyzer (2.0.2, all 26 rules) reports no actionable findings for the
  application, tests or standalone sample. Its single `UA0021` hit flags a property name whose type is
  already the new `ICertificateValidatorEx`. The test project's informational `MODELGEN012` comes from
  `Opc.Ua.Gds.dll` declaring the GDS model twice (once without a version, via its Onboarding model);
  the generator keeps the versioned producer, so generated code is unaffected.

Release and Debug solution builds pass with zero warnings and errors. Audited restores use this
machine's configured NuGet proxy because direct `api.nuget.org` TLS negotiation fails; no persistent
feed settings or warning policy were changed:

```powershell
dotnet restore opcplc.sln --source https://packagefeedproxy.microsoft.io/nuget/v3/index.json `
  -p:Configuration=Release -p:NuGetAudit=true -p:NuGetAuditMode=all
dotnet build opcplc.sln -c Release --no-restore
dotnet restore opcplc.sln --source https://packagefeedproxy.microsoft.io/nuget/v3/index.json `
  -p:Configuration=Debug -p:NuGetAudit=true -p:NuGetAuditMode=all
dotnet build opcplc.sln -c Debug --no-restore
```

Validation results:

- `dotnet test tests\opc-plc-tests.csproj -c Release --no-build --no-restore --blame-hang-timeout 3m`:
  **1,143 passed, 0 failed, 2 skipped** after merging `preview` and adding the namespace-metadata
  fixes (previously 1,117 before the merge). The skips are the existing SDK Directory pending-key layout
  check on FlatDirectory and KubernetesSecret stores, where that layout does not apply. On a heavily
  loaded machine use `--blame-hang-timeout 10m`: `BoilerTests` fires 1-second timers thousands of
  times, and each tick of the working-set node queries process information, so a 3-minute
  inactivity window can elapse without a real hang.
- The `NamespaceMetadataTests` NodeSet cases fail without the typed import (each NodeSet namespace has two
  metadata objects), and the PLC namespace cases fail without the version override (null version); all
  pass with the fixes (13 cases, in both Release and Debug). In Debug, the NodeSet cases plus
  generated-model equivalence, Pumps, WoT-Con, Boiler2 and stacklight coverage passed **359 of 359**.
- Final follow-up changes to alarm teardown and the lock-isolation regression case were verified
  with **284 passed, 0 failed, 0 skipped** in each of Release and Debug, covering generated-model
  equivalence, classic subscriptions, alarm locking, fault injection, reverse-connect CLI and
  hosted certificate startup.
- The standalone sample consumer passed **8 tests** against the exact locally built Release
  package using an isolated package cache. The initial proxy-only restore failed with `NU1102`
  because the proxy advertised only SDK `2.0.1`, even with HTTP caching disabled. Adding the official
  `https://www.nuget.org/api/v2/` source to the temporary consumer configuration resolved `2.0.2`;
  an explicit proxy `auditSources` entry kept dependency auditing enabled. No repository or
  machine-wide NuGet configuration was changed.

### Official SDK 2.0.1 adoption

All seven central SDK pins and the standalone sample client use stable `2.0.1`.
The official release includes
[OPCFoundation/UA-.NETStandard#4726](https://github.com/OPCFoundation/UA-.NETStandard/pull/4726),
and the `2.0.1` tag contains its scoped certificate-store resolution repair.
Focused Release qualification passed all 29 GDS, pending-key, and preview-compatibility regressions
against the official packages, including certificate rotation and restart persistence with Kubernetes
Secret storage. The five certificate-update failures recorded for `2.0.0` no longer reproduce.
The complete Release suite passed all 1,086 tests with zero failures and zero skips.
OPC PLC is bumped to `2.16.0-preview.4` to preserve the published `preview.3` package identity.

### Official SDK 2.0.0 adoption

- All seven central SDK package pins and the standalone sample client use stable `2.0.0`.
- Indexed analog writes validate the slice without replacing it with a merged value; the SDK now
  performs the cache merge. Direct model tests register the Range type hierarchy for write validation.
- The SDK rejects undefined enumeration values before invoking write handlers. The stacklight
  all-lamps-off test uses the defined IA `Other` value (`3`) instead of undefined value `99`.
- Release builds of the solution and standalone sample passed with zero warnings and errors.
  The full working-tree suite passed 1,081 of 1,086 tests. The five certificate-update failures also
  reproduce with preview-6; the uncommitted certificate regression tests are excluded from this release.
- Kubernetes Secret certificate storage remains required. GDS updates with custom stores have a known
  SDK limitation: upstream PR [#4726](https://github.com/OPCFoundation/UA-.NETStandard/pull/4726)
  repairs scoped store resolution but is not included in `2.0.0`. Keep the regression coverage and
  requalify an official SDK package containing that fix; do not bypass certificate validation.
- Local solution validation used `-p:NoWarn=NU1507` solely for this machine's multiple configured feeds;
  no repository warning policy was changed.

## Constraints

- Preserve CLI behavior, application identity, namespace URIs and NodeIds, simulations, authentication,
  certificate persistence, reverse connect, and deployment modes. Document intentional behavior changes.
- Use native SDK APIs, not compatibility shims. The SDK-facing C# surface changes, including plugin
  registration and value types; this is not a binary-compatible replacement for the 1.5 SDK.
- Change SDK source only after a minimal reproduction demonstrates a stack bug. Record expected and
  actual behavior and a regression test before proposing an upstream fix.
- Keep identity, encoding, method-signature, security, and throughput assertions strict. Update only
  specifically verified model-baseline differences; do not suppress failures or dependency auditing.
- Keep credentials, PKI, caches, and generated validation artifacts out of source control.

## Build and test

### Value and simulation lifecycle corrections

- User-defined numeric scalar values are converted to the configured UA DataType, rather than
  publishing JSON's `Int64` or `Double` representation under a different declared type. Out-of-range,
  fractional integer and malformed numeric values are rejected and reported by the nodes-file loader.
  Decimal/exponent JSON tokens are parsed directly into the target numeric type without a `Double`
  intermediate. Floating-point overflow and non-finite values are rejected. Scalar conversion also
  applies to scalar values with rank `Any` or `ScalarOrOneDimension`; arrays retain their array shape.
  Node identifier parsing is unchanged.
  Existing clients must expect `UInt32` and `Int32` for the corresponding sample nodes, not `Int64`.
- Publisher identifiers are derived from the created variable's NodeId. Numeric, string and GUID
  identifiers retain the application namespace in generated `pn.json`.
- Fast ByteString simulation publishes a fresh immutable payload each tick. Earlier sampled or queued
  values must not change retrospectively, and default `StatusValue` subscriptions detect the update.
- Boiler heater methods and simulation ticks serialize compound updates using a plugin-owned lock,
  not a lock on SDK node state. Heater commands publish a replacement structure, timestamp and change
  notification without waiting for the next simulation tick.
- `TimeService` owns timers it creates. Server shutdown disables simulation, drains active callbacks,
  and disposes these timers before disposing the host. New timers cannot be created during teardown;
  queued asynchronous Boiler2 callbacks are also drained before restart. Restart explicitly opens
  a new timer generation after the old one has drained. Subclasses that
  override timer creation remain responsible for their own timer ownership and callback draining.
  Disposing or closing an owned timer retires its registration once disposal and in-flight callbacks
  have completed, so repeated timer reconfiguration does not retain retired timers until shutdown.
  Callback senders are the same owned `ITimer` handles returned by the factory; closing or disposing
  the sender follows the same ownership and draining rules.

### Preview release lane

The migration targets `preview`, initially branched from the existing migration baseline
`840e1b6`. After the initial migration merged, main's historian feature was ported deliberately
to the native 2.0 APIs described below.
Stable development continues on `main` independently.
Port stable fixes and features to preview deliberately; merge the qualified migration back into
main before publishing a stable `2.16.0`.

The preview lane published `2.16.0-preview.N` versions. The migration is now merged back into main,
which publishes stable versions starting at `2.16.0`. Versioning follows main's `version.json`
(`major.minor` with an automatically incrementing patch, see [AGENTS.md](../AGENTS.md)).

The repository contains no publishing code. Container images and the NuGet package are published by
an internal Microsoft pipeline. The standalone sample still validates the exact locally built Release
package in an isolated package cache with public nuget.org dependencies; this is a migration check,
not publication.

Configure this variable in the Azure DevOps pipeline's **Variables** settings if needed:

| Variable | Purpose | Required |
| --- | --- | --- |
| `BUILD_REGISTRY` | ACR resource name, shared with main's image configuration | Optional; existing registry defaults apply |

Dependency restoration uses public SDK package IDs in both configurations.
The former `PreviewNuGetPublishFeed` pipeline variable and any feed-publishing permissions are
no longer required by these templates; remove unused external configuration separately.
Restrict queue permissions to release maintainers
and protect registry resources using ADO permissions. Configure PR validation and branch
protection for `preview` in GitHub/ADO.
PR validation and branch-trigger settings may be managed by the existing ADO pipeline definition.
The existing stable triggers and publishing behavior are not changed by these templates.

Preview images use the same public repository routing as stable images. The default `industrialiot`
registry publishes them to the MCR-onboarded `public/iotedge/opc-plc` repository; a non-production
registry selected by `BUILD_REGISTRY` (an ACR resource name, not a login-server URL) uses
`iotedge/opc-plc` at the registry root. Preview images use full `2.16.0-preview.<number>` tags (with
`-debug` for Debug images) and do not update stable aliases such as `latest`. Before releasing a
new preview, manually change
`version.json` to the next number (for example,
`2.16.0-preview.2`) and commit that change. Automatic image publication can overwrite the
current version's image tags until the version is bumped; a fixed tag does not identify an
immutable commit. Use the package version printed in the build when overriding
`OpcPlcPackageVersion` for a standalone consumer.

For stable promotion, merge preview into main, set a stable version, verify the main/release public
release ref specifications in `version.json`, and revalidate. Never publish
a preview artifact under a rewritten stable version. Any NuGet publication must be performed
outside this checked-in pipeline, using an approved destination and externally configured credentials.
If a package is published separately, its version is immutable and must be bumped for the next release.

#### Manual NuGet publication

Use [publish-package.ps1](../tools/scripts/publish-package.ps1) for an explicitly approved publication
outside the pipeline. Prefer the exact validated build artifact. If rebuilding locally, check out the
intended build commit with a clean working tree and run `dotnet build src\opc-plc.csproj -c Release`.
Do not pull or rebuild implicitly during publication: a fixed preview version can identify different
commits, and an older package with the same filename may still be present.

From the repository root, validate the package without uploading:

```powershell
$publication = @{
  PackagePath = '.\src\bin\Release\Microsoft.IoTEdge.OpcPlc.2.16.0-preview.1.nupkg'
  ExpectedVersion = '2.16.0-preview.1'
  ExpectedCommit = '74adb57fc825b27e6a3bbedc0732b239bef82436' # Replace with the intended build commit.
}
.\tools\scripts\publish-package.ps1 @publication
```

Review the package path, nuspec version, repository commit, SHA256 and destination. The default feed is
`https://pkgs.dev.azure.com/msazure/One/_packaging/aio-brokers/nuget/v3/index.json`.
After approval, pass the reviewed hash as `-ExpectedSha256` and add `-Push`; the script also prompts
for confirmation. `-Push -WhatIf` previews publication without running NuGet.

No persistent `NuGet.Config` changes or stored credentials are needed by this script. Azure Artifacts
authentication must already be configured, or available through the
[Azure Artifacts Credential Provider](https://learn.microsoft.com/azure/devops/artifacts/nuget/dotnet-exe).
The `--interactive` push option permits sign-in; `--api-key az` is only a required placeholder, not a
credential. The account must have permission to publish to the feed. Only the `.nupkg` is uploaded;
symbol packages are excluded, and duplicate-version or authentication failures are reported as errors.

Use the .NET 11 SDK and run commands from the repository root. Nerdbank.GitVersioning needs full Git
history. [Directory.Packages.props](../Directory.Packages.props) pins all seven direct OPC runtime
and analyzer packages; the validated dependency graphs contain only `2.0.2` OPC packages.

The ordinary Release packages are public on nuget.org and need no GitHub Packages token.
Both Release and Debug container restores enable `NuGetAudit=true` and `NuGetAuditMode=all`
to audit direct and transitive dependencies.
This Release workflow selects the official feed without changing persistent NuGet settings:

```powershell
dotnet restore opcplc.sln --source https://api.nuget.org/v3/index.json `
  -p:Configuration=Release -p:NuGetAudit=true -p:NuGetAuditMode=all
dotnet build opcplc.sln -c Release --no-restore
dotnet test tests/opc-plc-tests.csproj -c Release --no-build --no-restore
```

Debug uses those same public package IDs and versions, not the SDK's `.Debug` packages.
This preserves Debug compilation of the PLC and tests without requiring authenticated dependency feeds.
For stepping into Debug-built SDK code, use the explicit local-source mode described below.

```powershell
dotnet restore opcplc.sln --source https://api.nuget.org/v3/index.json `
  -p:Configuration=Debug -p:NuGetAudit=true -p:NuGetAuditMode=all
dotnet build opcplc.sln -c Debug --no-restore
dotnet test tests/opc-plc-tests.csproj -c Debug --no-build --no-restore
```

Restore again whenever switching build configuration or package/local-source mode so the shared
restore assets match the intended build.

There is no root NuGet configuration. Ordinary build/test commands perform an implicit restore using
the environment's configured sources. Multiple inherited sources without source mapping can cause
`NU1507` under central package management. Use approved source mapping or a single permitted source,
not warning suppression. An Azure Artifacts feed or package proxy must expose the entire pinned SDK
set; successful nuget.org restore does not establish availability through another feed or satisfy
the hosted supply-chain policy. Do not disable that policy to make restore pass.

### Historian integration from main

Main commit `5674286` (historian feature #552) is integrated without reverting the 2.0 migration:

- Keep the opt-in `--historian` / `--hn` interface, existing NodeIds, seeded Int32 archive,
  ten-second updates, 2,000-sample retention, raw range/bounds semantics and 100-value page limit.
- Replace synchronous plugin registration and node-manager history hooks with cancellation-aware
  native async APIs. Use the generated historical configuration factory and optional-child helpers
  instead of legacy construction that leaves mandatory children uninitialized.
- Preserve the custom history route through `HasHistorianProvider`, so startup reconciliation
  retains history advertisement only for the nodes backed by this archive.
- Use immutable `DataValue`, `Variant`, `DateTimeUtc`, `ArrayOf` and `ByteString` APIs.
  Timestamp filtering returns copies; an absent sample uses `DataValue.IsNull`, while a missing
  bound is an explicit null-valued sample with `BadBoundNotFound`.
- Store disposable typed cursors in the session's native continuation-point store. Keep session
  ownership, release semantics and request matching, including timestamp selection.
- Retain the preview channel and preview-only public release refs; do not import main's
  stable `2.15.10` version. Preview release numbers are now fixed and manually incremented.

For raw history reads, use `Source`, `Server` or `Both` timestamps. The pinned SDK rejects
`Neither` with `BadTimestampsToReturnInvalid`; this is tested rather than bypassed.
The existing 28 historian tests are retained and nine migration regression cases cover cancellation,
timestamp/archive immutability, missing bounds and continuation timestamp mismatches.

Local merge qualification against the pinned public packages passed:

| Command | Result |
| --- | --- |
| `dotnet restore opcplc.sln --source https://packagefeedproxy.microsoft.io/nuget/v3/index.json -p:Configuration=Release -p:NuGetAudit=true -p:NuGetAuditMode=all` | Passed |
| `dotnet build opcplc.sln -c Release --no-restore -v minimal` | Passed; 0 warnings/errors |
| `dotnet test tests/opc-plc-tests.csproj -c Release --no-build --no-restore --filter "FullyQualifiedName~OpcPlc.Tests.Historian"` | 37 passed; 0 failed/skipped |
| `dotnet test tests/opc-plc-tests.csproj -c Release --no-build --no-restore` | 989 passed; 0 failed/skipped |
| `dotnet restore opcplc.sln --source https://packagefeedproxy.microsoft.io/nuget/v3/index.json -p:Configuration=Debug -p:NuGetAudit=true -p:NuGetAuditMode=all` | Passed |
| `dotnet build opcplc.sln -c Debug --no-restore -v minimal` | Passed; 0 warnings/errors |
| `dotnet test tests/opc-plc-tests.csproj -c Debug --no-build --no-restore --filter "FullyQualifiedName~OpcPlc.Tests.Historian"` | 37 passed; 0 failed/skipped |

Run the integration suites serially: their server fixtures share TCP port 50001.
No full Debug suite, hosted pipeline or container qualification was run for this merge.

### Local SDK debugging

Package mode is the default. [Directory.Build.targets](../Directory.Build.targets) retains an explicit
source-mode switch for debugging a compatible SDK checkout; the default location is the sibling
`../UA-.NETStandard` directory. Runtime projects and the source generator must come from the same
checkout. To select another location:

```powershell
dotnet test tests/opc-plc-tests.csproj -c Release `
  -p:UseLocalOpcUaStack=true -p:OpcUaSourceRoot=C:\src\UA-.NETStandard `
  -p:GeneratePackageOnBuild=false -p:NuGetAudit=true -p:NuGetAuditMode=all
```

Source mode disables package generation and substitutes SDK project references. Restore and rebuild
when switching modes; do not reuse `--no-restore` results from a different SDK graph. A successful
source-mode run is not evidence that the selected NuGet packages work.

## Architecture

- Native async node managers await plugin `AddToAddressSpaceAsync` registration in order. The
  `OnAddressSpaceReady` hook runs after SDK runtime codecs are available.
- Production loads NodeSet2 XML and uses server-scoped runtime codecs. OPC boundaries use `Variant`,
  `ArrayOf<T>`, `ByteString`, and typed accessors. Simulation state and mocked time remain separate
  from transport and node registration.
- [RuntimeModelIds.cs](../src/RuntimeModelIds.cs) contains only the identifiers needed by runtime
  bindings. Tests compare them with generated reference models and retained NodeSet identities.
- Model generation is test-only and runs in the test assembly for Boiler2, DI, WoT and SimpleEvents.
  The separate BoilerModel1 project has been removed. Boiler1 tests use discovered runtime structures
  and retained CSV/NodeSet declarations instead of generated CLR types. Its production NodeSet and
  authored model files remain unchanged. Retained generated source is test baseline data, not compiled
  into either the application or a separate model assembly.
- [PlcServerHost](../src/PlcServerHost.cs) and the configuration provider manage startup, background
  faults, cancellation, restart, and disposal. Authentication and certificate stores use supported
  injected providers and the SDK's certificate ownership contracts.
- The [application project](../src/opc-plc.csproj) declares ten runtime assets: eight NodeSet2 files,
  the stacklight HTML, and the node configuration JSON. The
  [package target](../src/Microsoft.IoTEdge.OpcPlc.targets) preserves their relative paths for consumer
  build and publish without repacking them. Test models, scripts, loose generated C#, and PKI are not
  runtime assets.

### Certificate identity, cancellation, and ownership

New application certificates retain a valid `CN=OpcPlc` distinguished name for preview-6 issuance.
Before configuration creation, the factory resolves persisted identities using the legacy simple
program-name selector and pins the selected certificate's full subject and thumbprint. This preserves
existing identities with additional O/OU/DC attributes without passing an invalid simple name to the
SDK certificate factory. FlatDirectory and KubernetesSecret private-key lookups enforce every supplied
selector, including application URI; URI fallback cannot select an unrelated keypair from a mixed PEM
store. Both stores retain restart and private-key signing regression coverage.

The configuration provider shares one initialization operation. Cancelling a caller cancels only that
waiter; disposing the provider cancels the underlying operation, awaits termination, and disposes the
application and its certificate manager. Cancellation flows through configuration creation, certificate
discovery/management, CSR writes, and diagnostic store reads. PEM enumeration and thumbprint searches
propagate cancellation rather than returning partial success or logging cancellation as a bad
certificate; partially accumulated owning collections are disposed.

Hosted callers let the provider own the application and certificate manager. A successful direct
`OpcUaAppConfigFactory.ConfigureAsync` caller owns the returned configuration's concrete
`Opc.Ua.CertificateManager` and must dispose it after use. Failed or cancelled direct initialization
disposes the internally created application and manager before propagating the error. Owning certificate
collections and entries must also be disposed; retained entries remain usable after manager disposal
until their own references are released.

### Preview-6 compatibility

The [configuration factory](../src/Configuration/OpcUaAppConfigFactory.cs) sets
`MaxChannelCount = MaxSessionCount + 3`. Balanced resource isolation reserves one bootstrap and one
reconnect channel; the shared pool must still hold all sessions plus an ordinary reconnect channel.
Session counts must be between 1 and `int.MaxValue - 3`; invalid values fail before certificate-store
side effects. The SDK isolation policy remains enabled.

The model baseline no longer permits 29 identifiers to be absent when preview 6 exports them. Their
numeric and expanded NodeIds must match the retained CSVs. Tests also require exact retained method
child sets and signatures, rather than allowing synthetic empty argument properties. Negative tests
reject undeclared argument properties, including empty arrays and namespace-qualified names.

### Upstream fixes

The pinned preview-6 package provenance was verified against source commit
[`d5092e9207816ba26aa18841032e148d19ace6a7`](https://github.com/OPCFoundation/UA-.NETStandard/commit/d5092e9207816ba26aa18841032e148d19ace6a7).
Its ancestry includes the fixes contributed during this migration:

| Merged PR | Behavior repaired |
| --- | --- |
| [#4544](https://github.com/OPCFoundation/UA-.NETStandard/pull/4544) | Mandatory node initialization and copied-child ownership |
| [#4546](https://github.com/OPCFoundation/UA-.NETStandard/pull/4546) | Scoped certificate-store resolution, key lifecycle, CSR, and trust-list consumers |
| [#4547](https://github.com/OPCFoundation/UA-.NETStandard/pull/4547) | Partial runtime type loading and imported structure metadata |
| [#4548](https://github.com/OPCFoundation/UA-.NETStandard/pull/4548) | Draining queued publish messages without an idle delay |
| [#4549](https://github.com/OPCFoundation/UA-.NETStandard/pull/4549) | Client transport connection-failure normalization |

No SDK source was modified to accommodate preview 6. Package ancestry establishes inclusion of the
merged fixes; the PLC regression suite supplies separate behavioral evidence.

### Connector preview-1 regressions

The PLC-side fixes below were introduced during the 2.0 migration and are covered by the current
OPC UA SDK 2.0.1 package qualification:

- Boiler #2's `Switch(On)` could return `BadTooManyArguments` because its imported argument property
  was browsable but was not bound to `MethodState.InputArguments`. Explicit NodeSet parent/child
  linking now binds the authored argument metadata and preserves reference types such as `Organizes`,
  without changing the method signature or NodeIds.
- `CreateSigningRequest(regeneratePrivateKey: true)` could return `BadNotSupported` with custom stores.
  The SDK's default pending-key store supports only `Directory`. PLC now injects durable pending-key
  storage for `Directory`, `FlatDirectory`, and `KubernetesSecret`, isolated from active certificates.
  Matching reads do not consume keys; claims are serialized and rollback restoration does not replace
  a newer pending key. Directory stores retain the SDK-compatible directory layout, allowing existing
  SDK-persisted pending keys to be read. All three modes enforce a 24-hour lifetime using persisted
  creation metadata, without extending it on repeat saves or rollback restoration.
  The older 1.5 SDK retained regenerated keys only in process memory; the durable implementation
  preserves them across a restart between CSR creation and certificate delivery.

See the [GDS storage notes](../README.md) for pending-directory/secret naming and Kubernetes permissions.
Pending-key tests cover persistence across store reopening, key matching, scope isolation, one-time
consumption, conditional restoration, expiry boundaries and restart age preservation, active-key
preservation, explicit Kubernetes RBAC errors, cancellation, and rejection of public-only certificates.
Wire tests cover regenerated FlatDirectory CSRs, authorization, Boiler method calls, namespace
indexes, type/discovery metadata, write paths, and unknown-path translation.

Custom-store certificate delivery and rotation are covered by the SDK 2.0.1 regression tests, including
certificate application and restart persistence for Directory, FlatDirectory, and Kubernetes Secret
stores. Kubernetes pending CSR keys share reserved data entries in the existing own-certificate Secret,
so they do not require a separately created Secret. Read-modify-write mutations are serialized across
store instances sharing the same Kubernetes client and Secret, preserving both active and pending
entries during concurrent in-process writes. This does not provide a distributed lock for multiple
PLC processes sharing an identity. The connector's mixed-validity SubPath result still
requires an AIO connector rerun with the original request payload; local method/path tests do not
replace that validation.

Focused package-mode validation:

```powershell
dotnet test tests\opc-plc-tests.csproj -c Release -p:UseLocalOpcUaStack=false --filter "FullyQualifiedName~PreviewCompatibilityTests|FullyQualifiedName~Boiler2Tests|FullyQualifiedName~Boiler2DeviceHealthEventsTests|FullyQualifiedName~PlcPendingCertificateKeyStoreTests|FullyQualifiedName~ServerPushClient_CreateSigningRequest|FullyQualifiedName~GdsPushConfigurationTests"
```

### Main integration (2026-10-05)

Merged `main` through `776a6c7122983056596d793900555a7c0f4d4e4d` (2.15.9), retaining this branch's
2.16.0 version and exact preview-6 package pins. The CodeQL action update is retained. The merge was
reviewed against the pinned stack's
[session/subscription migration guide](https://github.com/OPCFoundation/UA-.NETStandard/blob/d5092e9207816ba26aa18841032e148d19ace6a7/docs/migrate/2.0.x/sessions-subscriptions.md)
and its `StandardServer` implementation.

- Boiler2 now queues overlapping timer callbacks with `WaitAsync` instead of skipping ticks. Callback
  exceptions remain logged, the lock is released in `finally`, and queued callbacks check the stopped
  flag before touching simulation state. The incoming contention regression retains its temperature
  assertions and uses the existing typed read helper.
- The 1.5.378 `OnRequestComplete` override is intentionally omitted: in preview 6, disposing
  `OperationContext` completes the request, and `RequestManager.RequestCompleted` is obsolete. The
  existing `OnRequestValidatedAsync` hook remains. `CurrentInstance` already uses a non-blocking volatile
  read, so the incoming accessor replacements are unnecessary.
- The incoming server-event regressions remain, covering username and anonymous secure sessions,
  discovery, reads, event/data publishing, and a held server semaphore. They use the managed-session
  fixture, native `ArrayOf<EndpointDescription>` and explicit `QualifiedName` values. The guide explicitly
  supports the classic subscription surface alongside V2; these targeted regressions retain it, while
  shared monitoring/throughput helpers continue to use native V2 APIs.
- Secure endpoint selection preserves cancellation and existing session-factory call sites. Probe
  failures are awaited rather than treated as success, and bounded teardown disposes the managed
  session before stopping the server, including when close fails.

### Client modernization

The tests reference `OPCFoundation.NetStandard.Opc.Ua.Client` directly, in both build configurations
and local-source mode. `Client.ComplexTypes` is no longer a dependency. Boiler tests use the
`DefaultComplexTypeSystemFactory` from `Client` and the shared runtime codecs in `Core.Schema`;
the CLR namespace remains `Opc.Ua.Client.ComplexTypes`. Namespace loading is awaited and its loader
disposed. Boiler1 tests now read and write `IStructure` directly; no generated Boiler1 codec is registered.
Independent byte-layout assertions and retained schema checks cover identifiers, fields and encodings.

The shared fixture creates `ManagedSession` with its client telemetry and returns `ISession`.
Managed sessions add automatic reconnection and use the SDK's current subscription engine; connection
security settings and notification/fault assertions are unchanged. Session creation accepts cancellation,
and shared teardown awaits session disposal before stopping the server. Throughput subscription cleanup
is also asynchronous. The lifecycle regression keeps the same managed client across a server restart.

The test-only reconnect policy retains the SDK defaults but stops retrying `BadIdentityTokenInvalid`,
`BadIdentityTokenRejected`, and `BadUserAccessDenied`. The fixture supplies fixed credentials, so retrying
those failures only delayed negative-authentication tests by five minutes per attempt. A deadline now
guards that test without replacing the expected service exception with cancellation.

Other stack packages remain necessary, including `Gds.Client` for push-configuration tests and `Server`
for the generated model's fluent node builders. Generated models remain test-only; production already
uses runtime NodeSets, async node managers, and DI hosting.

### Test-helper cleanup

Shared reads use typed `Variant` conversions, with explicit null rejection for value types. Method helpers
pass and return `Variant` collections directly. Boiler2 and notification tests use typed scalar/enum
accessors; event dictionaries retain native array wrappers with explicit time, severity and byte-string
conversions instead of legacy boxing mode.

Shared monitoring and throughput tests use the native V2 `ISubscriptionManager` and notification-handler
APIs. Setup waits for monitored items to be created, with a deadline and immediate status-error checks.
Publishing intervals, priority, minimum lifetime, queue sizes and throughput assertions are preserved.
Subscriptions are disposed asynchronously, and payload pooling must remain disabled while these tests
retain notification values. Dedicated low-level classic-subscription tests and heterogeneous object-valued
comparisons remain separate coverage; this is not a blanket rewrite of all test representations.

### Boiler1 project removal

The solution now contains only the server and test projects. Combining Boiler1 and Boiler2 generator
inputs was checked and rejected by the pinned generator with `MODELGEN003` (duplicate `Boilers`
symbol in their shared model URI). Instead, Boiler1 tests use the existing runtime codec path. The 220
model checks and five live Boiler1 tests remain, with Boiler1-specific generated API checks replaced by
retained CSV/NodeSet, runtime encoding-ID, exact binary-layout and XML/JSON round-trip checks.

Retained initializer/default XML is inspected without a Boiler1 codec so its name-only enum `On` stays
intact. The preview-6 runtime decoder otherwise resolves that name-only XML to zero/`Off`; this limitation
is recorded rather than accepted as the expected default. Live heater values and binary/round-trip enum
values remain checked numerically, and production initializes its heater explicitly. No SDK source or
production model was changed to remove the test project.

## Validation

The following are local results for preview 6, not hosted pipeline results:

| Check | Verified result |
| --- | --- |
| Audited cold restore before client modernization | Fresh external package/fallback directories from nuget.org; 7 application, 12 test, and 8 reference-model OPC dependencies, all exactly preview 6 |
| Release and Debug builds before Debug package selection | All three projects build successfully using ordinary SDK packages |
| Debug-package audited cold restore before client modernization | External cache and mapped GitHub/general feeds; 7 application, 12 test, and 8 reference-model OPC dependencies, all `.Debug` at exact preview 6 |
| Debug-package regressions before client modernization | All three projects build; 367 model, boiler, security, and certificate-store tests passed, 0 failed, 0 skipped |
| Configuration selection before Boiler1 project removal | Default/explicit Debug, explicit Release and local-source mode evaluated across all three projects; audited Release restore/build passes with no `.Debug` dependencies |
| Capacity and live boiler checks | 15 passed |
| Generated model equivalence | 220 passed, including five identifier tables |
| Full Release suite after compatibility fixes | 902 passed, 0 failed, 0 skipped; reported duration 7m 2s |
| Simplified CI commands before Debug package selection | Normal implicit-restore Release/Debug builds and 15 focused tests passed |
| Inspected OPC PLC NuGet archive | Ten runtime assets and exact preview-6 dependencies |
| Native complex-type loader | Release restore/build and all 5 Boiler tests passed without `Client.ComplexTypes` |
| Managed-session initial checks | 10 fault-injection, data-monitoring and throughput tests passed with unchanged assertions |
| Managed identity policy and lifecycle | 13 lifecycle/fault tests passed; rejected identities fail promptly and automatic reconnect remains enabled |
| Release full suite after Boiler1 project removal, before main integration | 903 passed, 0 failed, 0 skipped; 10m 12s; exit code 0 |
| Debug full confirmation after Boiler1 project removal, before main integration | 903 passed, 0 failed, 0 skipped; 10m 32s; exit code 0 |
| Main integration focused regressions | 22 passed, including queued Boiler2 callbacks and both authentication variants of the server-event regressions |
| Release full suite after main integration, before review fixes | 908 passed, 0 failed, 0 skipped; 9m 9s; exit code 0 |
| Debug full suite after main integration, before review fixes | 908 passed, 0 failed, 0 skipped; 10m 51s; exit code 0 |
| Current package graphs | 7 application and 11 test OPC dependencies at exact preview 6; matching configuration only, no `Client.ComplexTypes` or BoilerModel1 project/assembly reference |
| Release NuGet consumer at the `8daebfd` working-tree checkpoint | External standalone sample, audited isolated restore, build and publish; 3 tests pass from build output and 3 from published output, exit codes 0; not rerun for review fixes |
| Package asset propagation | Automatic package-target import and SHA-256 equality for all 10 runtime assets in both build and publish output; no source-project references |
| Approved Debug mirror | 11 upstream Debug packages mirrored unchanged; SHA-512 equality verified after downloading from Azure Artifacts |
| Cold restore from Azure Artifacts before Boiler1 project removal | Audited empty-cache Debug restore of all three projects passed using only the approved mirror, followed by a successful Debug build |
| Debug Linux/amd64 image with mirrored feed | Build and publish passed with a BuildKit token secret; runs as UID 1654; no token in final image metadata; image not pushed |

Recorded main-integration restores kept auditing enabled and builds treated warnings as errors. Those runs
used a command-scoped workstation proxy; Debug reused the previously verified external package cache,
so this is not a new cold-restore result or proof of hosted feed availability. The resolved graphs contained
7 application and 11 test SDK packages, all exact preview 6 and matching the build configuration.
During earlier client
modernization, a generated-version file lock interrupted the first Debug build before tests; a serialized
MSBuild retry passed. The added
managed reconnect regression accounts for the change from 902 to 903 tests. In the client-modernization runs, rejected
credentials completed in about three seconds and restart recovery in about 17 seconds.
Main integration adds one Boiler2 contention case and four server-event cases, bringing the total to 908.

The first Debug full run after project removal had one failure in the unchanged event-monitoring test
(eight notifications instead of six). Its focused rerun with all model/Boiler1 checks passed 226/226,
followed by the full 903/903 confirmation above. The initial failure is retained in the evidence;
no timing thresholds, notification assertions or tests were weakened or skipped.

### Published-head hosted evidence

A recorded Azure Pipelines run passed Linux build/tests and Release/Debug image validation without
publishing for `f8e90ec`. CodeQL and CLA checks also passed. This supersedes the earlier Debug restore
failure; mirrored-feed CI wiring is already committed and published. Image build/UID validation
does not establish runtime health, interoperability, ARM64 support, or qualification of the local
review fixes.

### Local review-fix validation, 2026-10-07

The local follow-up to `f8e90ec` was validated with matching, already-restored Release assets:

- `dotnet build opcplc.sln -c Release --no-restore`: passed with zero warnings and errors.
- `dotnet test tests\opc-plc-tests.csproj -c Release --no-build --no-restore --filter 'FullyQualifiedName~CertificateStoreMigrationTests|FullyQualifiedName~DiSecurityMigrationTests|FullyQualifiedName~OpcUaAppConfigFactoryTests|FullyQualifiedName~KubernetesSecretCertificateStoreTests'`:
  158 passed, zero failed/skipped.
- Full Release suite using `dotnet test tests\opc-plc-tests.csproj -c Release --no-build --no-restore`,
  with TRX logging to the external session-results directory: **923 passed, zero failed/skipped**;
  reported duration **14m 35s**, exit code 0. Evidence: `pr535-fixes-release.trx`.
- IDE diagnostics for modified C# files reported no errors; `git diff --check` passed.

The 15 additional cases cover mixed PEM identity/URI matching, existing richer-DN provider identities,
stalled initialization and in-flight PEM cancellation, direct-factory failure/cancellation cleanup,
and unchanged empty-thumbprint lookup semantics. Focused cases overlap with the full suite.
One earlier full-suite attempt was stopped to finish the empty-thumbprint regression; it is not counted
as validation. No tests, thresholds or assertions were weakened or skipped.

No new restore, Debug run, container run, independent cross-version client run, or clean package-consumer
run was performed for these uncommitted fixes. Historical and published-head results remain separate.

### Historical validation artifacts

Focused tests overlap with the full suite and are not additive. Replacing 28 obsolete allowance
tests with eight stricter cases and adding eight capacity cases changed the suite count; no runtime
tests were skipped. The simplified CI commands were checked after the full-suite run; the full suite
was not repeated for that CI-only cleanup. An earlier canceled run is not counted as validation.

Local evidence is under the ignored `tests/TestResults/stack-v2-migration/` directory:

- `20260930-preview6-capacity-reserved.trx`
- `20260930-preview6-identifiers.trx`
- `20260930-preview6-model-compatibility.trx`
- `20260930-preview6-release-full.trx` and `.log`
- `20260930-simplified-ci-focused.trx`
- `20260930-preview6-debug-packages-focused.trx`
- `20260930-native-complex-types.trx`
- `20260930-managed-client-policy.trx` and `.log`
- `20260930-native-client-release-full.trx` and `.log`
- `20260930-native-client-debug-full.trx` and `.log`
- `20260930-package-consumer-build.trx` and `.log`
- `20260930-package-consumer-publish.trx` and `.log`
- `20260930-optional-cleanup-release-full.trx` and `.log`
- `20260930-optional-cleanup-debug-full.trx` and `.log`
- Debug image validation log (retained externally)
- `20261001-runtime-boiler-model-equivalence.trx` and `.log`
- `20261001-symbolic-enum-default-limitation.trx`
- `20261001-no-boiler-project-release-full.trx` and `.log`
- `20261001-no-boiler-project-debug-full.trx` and `.log` (initial event-count failure)
- `20261001-no-boiler-project-debug-focused.trx` and `.log`
- `20261001-no-boiler-project-debug-confirmation.trx` and `.log`
- `20261005-main-merge-focused.trx` and `.log`
- `20261005-main-merge-release-full.trx` and `.log`
- `20261005-main-merge-debug-full.trx` and `.log`

Earlier SDK checkpoints passed independent 1.5.378.176-client interoperability and Linux/amd64
non-root image checks. Those results do not qualify the current preview-6 binaries or Docker changes.
Superseded experiments, earlier failure details, and older evidence paths remain in this document's
Git history rather than serving as current setup instructions.

## CI and containers

[CI](../.github/workflows/build.yml) uses normal build/test commands with implicit restore and
retains warnings as errors and build-time package generation.
Full-history checkouts support versioning. Debug and Release use the same public SDK packages.
Dependency restore requires no Debug-specific feed, token, or authentication task.
The repository has no NuGet publication stage. Production CI must still pass its supply-chain checks.

The [Release Dockerfile](../Dockerfile.release) and [Debug Dockerfile](../Dockerfile.debug) restore
with matching architecture, configuration, self-contained, and runtime-patch settings before publishing
with `--no-restore`. They do not copy the test-only models. Both restore the ordinary public SDK
packages without package-source credentials or BuildKit secrets. The Debug image still compiles the
PLC in Debug and installs the debugger; it does not supply Debug-built SDK binaries.
[.dockerignore](../.dockerignore) excludes host build outputs, test artifacts, and PKI.

```powershell
docker build -f Dockerfile.release -t opcplc-local:release .
docker build -f Dockerfile.debug -t opcplc-local:debug .
```

Historical Debug-package and authenticated-image results describe the earlier configuration,
not qualification of the current public-package Debug build.

Release container images are built and published by an internal Microsoft pipeline.

## Package consumer

The [sample project](../samples/OpcUaUnitTests.csproj) is a standalone NUnit consumer, not part of the
server solution. It deliberately references the packed server, with no repository project references or
generated test-model assembly. The following PowerShell workflow runs from the repository root and
uses the version from the generated NuGet manifest, since repository versioning supplies the package version.

```powershell
$consumer = Join-Path ([IO.Path]::GetTempPath()) ("opcplc-consumer-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $consumer | Out-Null
Copy-Item samples/OpcUaUnitTests.csproj,samples/OpcPlcBase.cs,samples/OpcUaUnitTests.cs $consumer
Copy-Item samples/nuget.config.sample "$consumer/NuGet.Config"
dotnet pack src/opc-plc.csproj -c Release -o "$consumer/packages" `
  -p:UseLocalOpcUaStack=false -p:GeneratePackageOnBuild=false -p:NuGetAudit=true -p:NuGetAuditMode=all
$package = Get-ChildItem "$consumer/packages/Microsoft.IoTEdge.OpcPlc.*.nupkg" | Select-Object -First 1
$archive = [IO.Compression.ZipFile]::OpenRead($package.FullName)
try {
  $entry = $archive.Entries | Where-Object FullName -Like '*.nuspec'
  $reader = [IO.StreamReader]::new($entry.Open())
  try { [xml]$manifest = $reader.ReadToEnd() } finally { $reader.Dispose() }
  $version = $manifest.package.metadata.version
} finally { $archive.Dispose() }
dotnet restore "$consumer/OpcUaUnitTests.csproj" --configfile "$consumer/NuGet.Config" `
  --packages "$consumer/cache" -p:OpcPlcPackageVersion=$version -p:NuGetAudit=true -p:NuGetAuditMode=all
dotnet test "$consumer/OpcUaUnitTests.csproj" -c Release --no-restore -p:OpcPlcPackageVersion=$version
dotnet publish "$consumer/OpcUaUnitTests.csproj" -c Release --no-restore `
  -p:OpcPlcPackageVersion=$version -o "$consumer/publish"
Push-Location "$consumer/publish"
try { dotnet vstest OpcUaUnitTests.dll } finally { Pop-Location }
```

Check each command succeeds before continuing. The sample defaults to TCP port 51234; passing 0 explicitly
selects an available port. Both modes have package-consumer coverage. The sample owns temporary client/server
certificate stores and asynchronous shutdown. It accepts otherwise-untrusted certificates only for its
isolated test connection; this is not production PKI qualification. The tests verify SignAndEncrypt,
method calls, write/read-back, discovered runtime structures, restart and all ten packaged asset paths.

Local qualification used the freshly packed `2.16.0-g8daebfd7be` Release package from the working tree,
an external consumer directory and an initially empty dependency cache. The public proxy lacked SDK
preview 6, so the eight previously verified Release SDK NuGet archives were staged in the temporary
local feed. Other dependencies restored from the proxy with auditing enabled. No machine, repository
or pipeline feed settings changed. This validates package consumption, not live upstream availability;
Debug feed configuration was deferred during that consumer check and is now addressed separately above.
Both build and published
outputs passed 3 tests with no failures/skips; all ten asset hashes matched the package archive.

## Remaining qualification

- [x] Publish mirrored-feed CI changes and rerun hosted validation: a hosted run passed for
  `f8e90ec`, superseding the earlier Debug restore failure.
- [ ] Commit/push the local review fixes when authorized, then rerun hosted checks, Debug validation,
  and clean package-consumer qualification against those fixes.
- [ ] Exercise current Release/Debug Linux images, including ARM64. The Debug Linux/amd64 build and
  UID check now pass, but these checks alone do not prove server health or production security.
- [ ] Repeat independent 1.5.x-client interoperability against the current binaries, including
  cross-version GDS and X509 user authentication. Include trust/revocation rejection, invalid
  credentials, same-session ApplyChanges, and persistent container PKI, not only auto-accepted certs.
- [x] Validate the Release package in a clean Windows consumer, including automatic imports,
  dependencies, build/publish assets and execution of the updated sample from both output directories.
- [ ] Complete deployment and representative performance qualification. Preserve the previous
  deployable image and securely back up configuration and PKI for rollback. Deploy from fresh
  package/publish outputs, not a recursively copied, previously used build directory.
