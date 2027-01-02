> [!WARNING]
> This is an implementation plan for a future release. It is not documentation of shipped DataLinq behavior.

# DataLinq 0.10 Implementation Roadmap

**Status:** Accepted.

**Target release:** 0.10.

**Last reviewed:** 2027-01-02 ([#269](https://github.com/bazer/DataLinq/issues/269), runtime targets and five pre-W8 fixes).

**Runtime decision for 0.10.** All seven packages, including the CLI, move to .NET 10 LTS and .NET 11. Applications on .NET 8 or 9 must remain on 0.9.x until retargeted. The [pre-W8 integration step](Implementation%20Order%20and%20Integration%20Plan.md#runtime-and-dependency-upgrade-before-w8) supersedes earlier target lists. Preserve W0–W7 captures and the published 0.9.2 baseline as historical evidence.

**Prerequisite:** DataLinq 0.9.2 is published and its backend-neutral read, scalar/provider-value, UUID, Memory preview, and SQL mutable-lifecycle boundaries remain the baseline.

**Execution checkpoint, 2026-09-17:** the detailed async design and W0-P1–P6 plan remain accepted. [W0 evidence](W0%20Baseline%20Evidence.md) is captured and sealed from clean `7e36614b`: 5,855 passing full-matrix tests, all 90 strict .NET 10 benchmark rows, package/API/generated-source baselines, and the [I/O map](W0%20IO%20Execution%20Map.md). **W0-F1 remains open:** the SQLite ownership race and exact transaction error have been reproduced, and a tested correction is submitted upstream, but DataLinq's official dependency is unchanged. The user's [limited W1 exception](SQLite%20Pool%20Ownership%20Investigation.md#accepted-limited-w1-exception) permits internal contracts and controllable-provider tests while SQLite integration and release approval remain blocked. The published compatibility baseline remains fixed at 0.9.2.

## Release Thesis

**Historical checkpoint, 2026-09-29:** [W1 is closed](W1%20Closeout.md), [W2 is closed](W2%20Closeout.md), and [W3 is closed](W3%20Closeout.md). The user confirmed reviewer acceptance and authorized merge-commit integration of [PR #230](https://github.com/bazer/DataLinq/pull/230) into `v0.10`. Review fixes through `2988aeac` pass all 4,971 Release quick-plan tests and twelve required CI checks, with clean .NET 8/9/10 builds. Earlier package/full-matrix evidence retains its original commit identity. Performance investigation, optimization and acceptance remain deferred until after feature implementation; official SQLite package adoption, affected reruns, W0-F1 and release acceptance remain separate obligations.

**Historical checkpoint, 2026-11-01:** W4 is integrated through PR #251. [W5](W5%20Startup%20Schema%20Validation.md) is implemented for review in PR #254 against `v0.10`. Candidate `0.10.0-w5.9479fe97` passes 9,532 full-plan and 5,437 quick-plan tests, packed/deployed consumers on actual .NET 8/9/10 and all eight constrained-runtime smoke executions. Raw ApiCompat findings remain the 13 accepted W3 diagnostics. The strict platform report still fails on audited pre-existing friend-metadata token matches; SQLite WASM0001 warnings and native mode-2 platform limits remain explicit. See [exact evidence and dispositions](../../../../test-infra/api-compatibility/w5/README.md). This is implementation handoff, not reviewer acceptance, merge or final release certification.

> Make DataLinq a first-class component in modern hosted .NET applications through native asynchronous and cancelable execution, explicit dependency-injection and unit-of-work lifetimes, opt-in startup schema validation, and first-class testing support using isolated SQLite-in-memory fixtures and transactional seeding.

The release is successful when an ordinary ASP.NET Core or Generic Host application can register DataLinq, perform supported reads and writes through honest async APIs, propagate cancellation to the provider, validate schema at startup under an explicit policy, and test application behavior without constructing invalid runtime mocks or pretending that Memory proves SQL-provider semantics.

## Scope Policy

Development follows the accepted [branch, PR and benchmark workflow](Branch%20PR%20and%20Benchmark%20Workflow.md): a protected `v0.10` integration branch, small feature PRs except for the agreed single-PR W2 and W3 workflows, and a separately identified development performance line on the website. The 2026-09-28 decision moves further performance investigation, optimization and acceptance to the end of feature implementation; it preserves existing evidence and required correctness/CI checks.

W0-F1 follow-up, 2026-09-17: the [SQLite pool ownership investigation](SQLite%20Pool%20Ownership%20Investigation.md) reproduces the driver race and records the tested correction submitted in [dotnet/efcore#39009](https://github.com/dotnet/efcore/pull/39009). DataLinq's dependency is unchanged. The user's accepted limited exception permits W1 internal contracts and controllable-provider tests while SQLite integration, W0-F1 closeout and release approval remain blocked pending verified package adoption.

The W1 foundations through [automatic recovery rollback](W1%20Automatic%20Recovery%20Rollback.md) are merged. The subsequent [helper lifetime/draining slice](W1%20Helper%20Lifetime%20and%20Draining.md) adds internal callback orchestration, private completion ownership and closure/draining of tracked work. The [W1 completion audit](W1%20Completion%20Audit.md) preserves the full remaining scope, including completion/initialization handoff, mutation/capture, relation coordination, metadata/root contracts and performance evidence. The [eager read follow-through](W1%20Eager%20Read%20Failure%20Reporting.md) adds failure observation before ownership release and independent command/reader cleanup. The [managed async completion slice](W1%20Managed%20Async%20Completion.md) connects completion and helper recovery to existing cache/mutable finalization. Native/public wiring and the separate release gates remain open.

Every workstream in this document is required. There is no stretch-goal section and no automatic rule that completed work creates room for another feature.

Adding scope requires all of the following before implementation:

1. an explicit roadmap change
2. an owner and dependency placement in the [implementation order](Implementation%20Order%20and%20Integration%20Plan.md)
3. focused and release-level exit evidence in the [release evidence plan](Release%20Evidence%20and%20Closeout%20Implementation%20Plan.md)
4. an updated non-goal boundary where the addition changes a later program

## Required Workstreams

### A10: Native Async And Cancellation

Durable design source: [Async and Lazy Loading](../../query-and-runtime/Async%20and%20Lazy%20Loading.md).

Accepted public API decisions and open signature questions: [Async Public API Decisions](Async%20Public%20API%20Decisions.md).

Consolidated receiver/signature inventory, concrete audit questions, and pending consumer/backend checks: [Async Signature Inventory and Compatibility Matrix](Async%20Signature%20Inventory%20and%20Compatibility%20Matrix.md). This is a planning artifact, not an implemented API baseline.

Required contract:

- provider async APIs for SQLite, MySQL, and MariaDB, with native asynchronous I/O only where the underlying provider genuinely supports it and explicit SQLite limitations where it does not
- async execution for supported query terminals, sequence/scalar materialization, explicit relation loads, mutations, and transaction operations
- optional `CancellationToken` parameters at meaningful public async I/O boundaries, propagated to database commands and any required lazy initialization
- synchronous, I/O-free `Transaction()` creation; sync or async execution chosen per operation, with separate sync/async disposal
- generated `<PropertyName>Async()` single-reference methods with optional tokens; collection relation handles remain synchronous and use async execution terminals, without generated collection-loading methods
- relation async execution on `IImmutableRelation<T>` with overridable shared async defaults, deliberate concrete/test-helper visibility, and no silent synchronous database fallback; retain its `IEnumerable<T>` surface
- generated single-reference methods callable on public model bases, with overridable implementations and focused name/inheritance collision diagnostics rather than an automatic expansion of generated model interfaces
- required single-reference navigation returns a row or fails in both sync and async paths; optional missing targets remain nullable and duplicate targets fail cardinality checks, with explicit migration evidence for the synchronous behavior correction
- public `ValueTask`/`ValueTask<T>` for key lookup, direct single-reference loading, query/relation terminals, relation collection accessors, and disposal; `Task`/`Task<T>` for prepared scalar/row execution, mutations, transaction completion/callbacks, and other non-LINQ awaitable operations; direct `IAsyncEnumerable<T>` for prepared sequences
- the approved 0.10 breaking rename from keyed `AsEnumerable()` to `AsKeyValuePairs()`, allowing standard LINQ `AsEnumerable()` to yield rows; migration notes must cover binary/source compatibility, inferred element types, and loading timing
- explicit async row enumeration via `AsAsyncEnumerable()` without dual enumerable-interface inheritance; local predicate delegates and `ValueTask` collection accessors under AAPI-12
- no database I/O at sequence/enumerator construction; ordinary parameters captured at enumerator construction, prepared arguments at `ExecuteAsync(...)`, and materializing-terminal parameters before first suspension; sequential repeat enumeration without a permanent result cache
- async views may buffer; explicit materializers finish and close owned readers before success, and method/enumerator cancellation tokens are both honored, including during buffered iteration
- deterministic disposal of enumeration-owned resources on all exits without completing a caller-owned transaction; reject another execution while a transaction reader is active and preserve validated later relation source transitions
- verify framework async LINQ on .NET 10 and 11 with packed consumers. The 8/9 fallback in AAPI-13 is obsolete for this release.
- cancellation distinguished from timeout, provider failure, rollback failure, and uncertain commit outcome
- ordinary argument/lifecycle validation before pre-cancellation; otherwise-valid execution honors pre-cancellation even on cache hits and unused commit, without changing prior transaction work or poisoning an otherwise usable transaction; completed success is not retroactively canceled
- failed/interrupted first-use initialization makes the wrapper unusable without automatic reset/replay; canceled reads require successful cleanup and provider trust for reuse, while interrupted writes/post-write hydration poison the transaction and short local consistency finalization completes without cancellation checkpoints
- confirmed database commit/rollback remains distinct from local finalization and resource cleanup; uncertain completion blocks unsafe reuse/retry, and structured cause/outcome/recovery/secondary-failure information preserves ordinary provider exception types
- explicit rollback honors caller cancellation; internal recovery uses an independent configurable 30-second starting rollback budget subject to provider verification, with no total-disposal deadline or unsafe abandonment of active work; throwing disposal retains documented C# scope-exit limitations
- mutation identity/values captured before first suspension, exclusive pending mutable input use, exactly-once synchronous local editing delegates, and finite multi-model enumeration/capture before writes; preserve supported snapshot semantics and document escaped-reference/async-void limits
- task-returning `CommitAsync` callback families with transaction-only and token-aware forms, helper-owned completion, explicit token delivery, no callback replay, and results delivered after commit/finalization/cleanup; transaction-bound deferred results must be materialized inside the callback
- one active transaction execution across sync/async paths, held through resource/finalization/cleanup lifetime, with private internal ownership, rejected caller disposal while active, and safe recovery without commit for unfinished callback work
- existing relation-load coordination with independent waiter cancellation, invalidation-safe row/index/relation publication, complete-result versus individual-row cache rules, and transaction/database isolation; independent database-root operations remain eligible for concurrency
- query extensions in `DataLinq.Linq` with explicit static invocation for ambiguous imports, validated `IQueryable<T>` execution, supported terminal/predicate/default/numeric-selector overloads, and standard async LINQ for additional local collection construction; preserve existing translation limits
- sync/async parity for query results, conversion, cache behavior, invalidation, logging, metrics, and transaction terminal states
- synchronous execution retained as real synchronous implementations rather than sync-over-async wrappers; the enumeration rename and required-reference correction above are the specifically approved compatibility exceptions

Acceptance summary:

- representative sync and async operations produce the same values and telemetry shape
- cancellation before dispatch, during provider execution, and during multi-step DataLinq orchestration has deterministic behavior
- no provider call that offers a native async equivalent is accidentally routed through `Task.Run`
- no async API captures mutable query invocation values after the existing snapshot boundary
- sequence return types, repeat-enumeration behavior, combined tokens, early disposal, and active-reader/source lifetimes follow AAPI-17 through AAPI-20
- initialization, cancellation, completion, cleanup, and structured failure behavior follow AAPI-21 through AAPI-26; exact signatures, configuration, and provider feasibility still require W1/W2/W3 evidence
- mutation input/delegate/collection and callback behavior follows AAPI-27 through AAPI-33, including ownership release, overload binding, and preserved entity relation transitions after completion
- concurrency/cache behavior follows AAPI-34 through AAPI-41, proven with deterministic execution/admission/invalidation/publication races and measured against W0; accepted design does not substitute for provider or runtime evidence
- query-surface behavior follows AAPI-42 through AAPI-48, with packed .NET 10 and 11 consumers exercising EF Core and framework async LINQ
- key/generated/relation behavior follows AAPI-49 through AAPI-55: existing lookup families and typed normalization, one async collection primitive with acyclic defaults, concrete/custom compatibility, invariant async reference capability alongside synchronous covariance, and shared navigation state with explicit failures/diagnostics; consumer/runtime evidence remains required
- lower-level execution/ownership follows AAPI-56 through AAPI-61: mirrored async families with verified provider capability, explicit reader/current-row and borrowed-resource lifetimes, raw/managed adapter safety without raw mutation tracking, consuming synchronous attachment, and owning-root async disposal
- failure access/configuration follows AAPI-62/AAPI-63: typed immutable exception/transaction snapshots and positive finite provider-scoped RecoveryRollbackTimeout, with no automatic retry or total-disposal deadline
- metadata/existence behavior follows AAPI-64 through AAPI-67: distinct probes, async metadata Option/cancellation semantics, complete runtime validation with captured configuration, and fresh reads of the effective existing database without creation/repair or atomic-DDL promises
- mutation/callback inventory follows AAPI-68 through AAPI-72: existing families and finite collection insertion, generated helper ownership, narrow nullable Save behavior, unchanged-update async reads, and untyped provider callbacks
- navigation guidance follows AAPI-73: retain explicit async-loaded results and materialized DTO boundaries without a strict sync-I/O mode or guarantees about later synchronous cache access
- Memory/capability behavior follows AAPI-74 through AAPI-78: existing query subset, narrow FindAsync lookup, no navigation/prepared-source expansion, legitimate immediate completion and cooperative cancellation, and explicit missing capability without fallback or public SupportsAsync flags; existing collection doubles retain their own compatibility coverage
- provider/evidence policy follows AAPI-79 through AAPI-81: SQLite operation-level blocking/locking/cancellation limits, MySQL/MariaDB connection and operation outcomes, separate timeout/recovery settings, and backend/packed-consumer evidence
- helper boundaries follow AAPI-82 through AAPI-90: synchronous construction/preparation with documented SQLite setup, explicit journal-mode/provisioning execution without automatic creation/repair or atomicity/replay guarantees, complete fluent reads and private builder snapshots, disabled mutation exclusions, public canonical cache lookup, and synchronous maintenance/callbacks
- diagnostic/configuration behavior follows AAPI-91 through AAPI-99: immutable typed failure snapshots and direct access, independent classification/outcome/recovery, ordered secondary exceptions, preserved constructors and provider settings defaults, bounded pre-setup capture, DLG004 and retained synchronous MariaDB constructor probing
- AAPI-100 through AAPI-102 resolve inventory G01–G03: raw model readers on the existing class hierarchy, public provider-transaction async completion with legacy defaults and managed ownership boundaries, fixed diagnostic enum values with Unknown = 0, and DataLinq execution-options placement
- AAPI-103 through AAPI-105 settle generic query Min/Max declarations, the direct local relation predicate/numeric overload list, and provider-interface inherited async-disposal defaults with public virtual base/concrete dispatch
- AAPI-106 through AAPI-111 settle core runtime-validation supporting types, complete results/failure policy, comparison scope/empty schemas, bounded per-command timeout, framework async LINQ and locked 0.9.2 compatibility coverage including Memory
- OAPI-8/OAPI-9 and the discussed OAPI-7 design policies are resolved through E06. OAPI-7 remains an implementation/manifest/verification gate. The [W0 baseline and evidence plan](W0%20Baseline%20and%20Evidence%20Plan.md) is accepted, including .NET 10 benchmark baselines/candidates; the tooling and baseline capture are complete, but W0-F1 blocks handoff as recorded in the [evidence index](W0%20Baseline%20Evidence.md)

Explicit non-goals:

- awaitable entities
- new automatic lazy-loading mechanisms or new hidden property I/O; existing synchronous navigation behavior is retained
- async APIs that wrap synchronous calls where native provider async exists; the documented SQLite driver limitation remains explicit
- general backend plugin APIs
- relation query composition, retained in the unscheduled [Relation-Scoped Queries](../../query-and-runtime/Relation-Scoped%20Queries.md) backlog proposal
- asynchronous editing delegates, async-stream mutation inputs, bulk execution, and automatic mutation dependency ordering
- a database-wide execution lock, general shared-task/load-coalescing system, automatic invalidation retry loop, or hard deadline for draining active provider work

### H10: Dependency Injection, Hosting, And Unit Of Work

Durable design source: [Dependency Injection and Hosting Integration](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md).

Required contract:

- common DI/unit-of-work integration in `DataLinq`, provider registration in the existing provider packages, and W5 hosted startup validation in `DataLinq`, organized under extension namespaces as accepted in [H10-1](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#h10-1-integration-in-existing-packages); no new DI/hosting integration packages
- service registration for generated database models and current providers
- unnamed and keyed registrations under [H10-4](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#h10-4-registration-configuration-and-keyed-instances), identified by model/key, supporting different providers or different servers for the same model; all read/database/factory services share that selection, with explicit default aliases and errors for duplicate or missing targets
- explicit provider selection in code, construction recipes resolved lazily, validated immutable settings captured at first resolution, optional host logging, and configuration required only by configuration-based setup; no live database replacement on options reload
- [H10-9](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#h10-9-registration-surface-options-precedence-and-factory-ownership) registration/options surface: typed settings per registration, defaults/binding/code precedence, explicit connection-source replacement and ambiguity diagnostics, always-container-owned factories, and application-owned existing instances unless explicitly transferred
- shared singleton `Database<TDatabase>`, provider-owned `ReadOnlyAccess<TDatabase>`, and existing generated `TDatabase` read root under [H10-2](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#h10-2-shared-singleton-read-services), with no per-request/per-scope read-facade construction; transactions and units of work remain explicitly created per operation
- read access separated from explicit mutable unit-of-work ownership
- [H10-8](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#h10-8-session-owner-and-factory-contracts) participant/owner/factory contracts: a separate session interface, owner inheritance with completion/disposal, synchronous logical `Create`, owned `Execute`/`ExecuteAsync`, existing transaction operation families, and session-aware generated model helpers
- preserve existing source overload resolution under H10-8's [generated helper source compatibility gate](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#generated-helper-source-compatibility), in addition to API/binary compatibility; typed-transaction forwarding overloads remain a candidate solution until verified against the complete generated surface
- include H10-8's [participant prepared execution](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#prepared-execution-through-participants) for scalar/row and sequence results, synchronously and asynchronously, through a narrow API whose exact shape remains open pending verification; retain the separate participant interface and existing backend capability limits
- explicit owner-controlled transaction creation/completion/cleanup under [H10-3](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#h10-3-explicit-composable-units-of-work), with participant rollback requests and no mandatory extra `Begin()` step
- [explicit rollback intent and optional results](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#explicit-rollback-intent-and-optional-results): `RequestRollback` is the sole application-level veto, return values do not control transaction state, and existing integrity/cancellation/recovery checks remain mandatory; general owning helpers and generated services accept ordinary/custom/native/no-value returns
- [synchronous rollback-request admission](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#rollback-request-admission): normal return guarantees the veto, including during active commands/readers; admitted work may finish, new execution is rejected, and invalid lifetimes throw. Coordinate request/completion admission and preserve the first reason and owner-only recovery
- recommended native typed success/rollback results and an explicitly selected result-aware convenience may report actual rollback after cleanup without changing existing `CommitAsync` semantics or inferring a veto from a returned case
- generated-service authoring/wiring under [H10-7](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#h10-7-generated-service-authoring-and-wiring): explicit constructor factory, private business method, matching sync/async owning/participating wrappers, database-bound keyed/default service registration, and explicit singleton/scoped/transient application-service lifetimes
- optional nullable/no-value result conveniences under [H10-6](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#h10-6-nullable-and-no-value-results), with non-null rollback reasons and guarded `TryUnwrap`; ordinary returns need no wrapper, and invalid-result inspection does not independently poison the transaction; exact small API spelling remains for review
- distinct result case types and typed storage prepared for later C# union integration without requiring .NET 11 or replacing ThrowAway elsewhere in W4
- documented singleton/scoped/transient ownership for provider state, generated roots, connections, transactions, units of work, and hosted services
- Generic Host logging integration using the required Microsoft.Extensions dependencies, without an ASP.NET Core dependency; future ASP.NET-dependent helpers require a separate package
- deterministic shutdown/disposal under [H10-5](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#h10-5-resource-ownership-and-shutdown): container ownership for constructed/factory-created databases, application ownership for existing instances unless explicitly transferred, and one disposal owner across concrete/base/keyed/default aliases
- prerequisite [alias registration proof](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#alias-registration-proof) before dependent wiring: demonstrate a supported container mechanism and document supported identity/ownership/lifetime combinations; explicitly amend/restrict combinations that cannot meet the guarantees
- explicit existing-instance transfer under [H10-10](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#h10-10-existing-instance-ownership-handoff) on successful first activation; the application retains ownership until handoff, including never-resolved registrations and activation failure, and container ownership persists afterward

Acceptance summary:

- an ASP.NET Core test host and a worker-style Generic Host can resolve read services and execute one explicit unit of work
- repeated resolutions and independent scopes share the existing database/read-access/generated-root instances; child scope disposal leaves those services available
- same-model keyed targets retain separate database/read-root/cache identities and correctly bound factories; defaults alias existing instances without additional construction or disposal ownership
- registration/container construction performs no provider creation; first resolution captures configuration, and subsequent configuration changes do not mutate or replace the database
- provider settings are isolated per registration; explicit code overrides bound settings in callback order, connection-source replacement leaves no stale competing source, and effective ambiguity fails clearly
- generated standalone calls use their selected factory; participating calls retain the explicitly supplied session's database/provider identity
- generated services support primary/traditional constructors, direct construction, and ordinary/custom/native/no-value returns, preserve keyed/default singleton/scoped identity, and diagnose invalid authoring shapes; independent transient resolutions create distinct activations, with alias forwarding preserving a particular activation; participating wrappers preserve explicit vetoes without interpreting returned cases
- owners pass directly as participant sessions without exposing raw provider access through that interface; operation returns and generated helper binding remain compatible, and original rollback reasons stay distinct from operational diagnostics
- unchanged source consumers compile for affected sync/async `Insert`/`Update`/`Save` helpers, with static `Transaction`/`Transaction<TDatabase>` arguments and new session-typed consumers; the full receiver/delegate/named-argument/token matrix preserves return types and standalone versus participant ownership across supported targets/configurations
- prepared execution through the participant contract retains its supplied registration/transaction, invocation snapshots, cancellation, active-reader/veto rules, and deferred-enumeration lifetime; all four result/execution shapes and unchanged source-taking consumers are verified without raw-access casts, independent transaction creation, or Memory/fake capability expansion
- concurrent scopes do not share transaction state accidentally
- explicit nested services share one transaction; mapped or ignored rollback requests cannot permit commit or outer success
- general owners report an accepted veto by exception after rollback/cleanup; explicitly selected result-aware helpers may return valid rollback outcomes only after an actual veto and confirmed rollback/no started work with successful cleanup
- failure/default values alone do not veto commit; caught child/inspection exceptions without a request can leave successful writes committable subject to existing runtime guards, while escaping failures retain recovery semantics
- optional nullable successes unwrap successfully even when null; opted-in no-value results initialize a case, ordinary no-value methods need no wrapper; null rollback reasons are rejected and uninitialized `TryUnwrap` throws without changing transaction state
- failed commit, cancellation, rollback failure, and disposal paths preserve the existing mutable-instance trust rules
- application shutdown preserves once-only underlying DataLinq root cleanup; count public disposal invocations separately and prove any documented repeated calls safe, while generated disposable application services receive one appropriate cleanup invocation per owned activation during successful shutdown
- supplied instances receive zero container disposal invocations and remain usable after resolution through every supported alias unless ownership was explicitly transferred; workers finish dependent transactions/readers before root disposal, preserving synchronous/asynchronous cleanup and failure contracts
- factory results are always container-owned; explicit instance transfer occurs on successful first activation, with application ownership retained for never-resolved shutdown and failures before handoff, and container ownership retained after later failures
- alias proof covers resolution order, scopes, all supported application-service lifetimes/disposal interfaces, both shutdown modes, and H10-10 activation failures; identity assertions or idempotent provider cleanup alone are insufficient

Explicit non-goals:

- implicit ambient transactions or an `AsyncLocal` session
- automatic transaction creation for ordinary reads
- automatic migrations at startup
- live connection-string reload or automatic database/provider replacement
- distributed transactions across registrations
- XAML-framework-specific packages
- savepoint/partial-child rollback, repository-wide ThrowAway replacement, and a requirement to activate native C# union support in W4

**Design checkpoint, 2026-10-05:** H10-1 through H10-10 cover the broad W4 design topics: package placement, shared read lifetimes, unit-of-work ownership/composition, registration/configuration behavior, resource ownership/shutdown, nullable/no-value results, generated-service authoring/wiring, participant/owner/factory contracts, typed registration/options precedence, and explicit instance ownership handoff. H10-4 deliberately promotes basic keyed registration into W4. H10-9 refines factory results to always be container-owned, with borrowed databases supplied through instance registration. H10-10 settles explicit existing-instance transfer on successful first activation, leaving application ownership intact until handoff and container ownership intact afterward. No further broad architecture discussion is required before preparing implementation. Complete public spelling/overloads/annotations and prove activation, alias disposal, generator, runtime, and dependency behavior during implementation API review. The result work remains limited to the transaction contract, with general option/union features and broader ThrowAway replacement deferred. These accepted decisions do not start implementation, close W4, or release W6B from depending on its final production contracts.

**Review amendment, 2026-10-12:** H10-3/H10-6/H10-7/H10-8 now follow explicit rollback intent with optional result conventions and ordinary/custom/no-value service returns. Returned cases no longer create a veto or a permanent invalid-result prohibition; existing runtime safety rules remain required. Synchronous `RequestRollback` admission accepts during active work and throws on invalid lifetime. All four PR #250 findings and the additional lifecycle clarification have recorded dispositions; ownership/compatibility/prepared-execution and lifecycle proof gates remain open for implementation.

### V10: Startup Schema Validation

Durable design source: [Schema Validation Hooks](../../providers-and-features/Schema%20Validation%20Hooks.md).

**W5 implementation handoff, 2026-11-01:** The [execution record](W5%20Startup%20Schema%20Validation.md#consolidated-w5-candidate-and-review-handoff-2026-11-01) reconciles W5.0–W5.7 against accepted D01–D07, with native provider, host/HTTP, exact-package, isolated-deployment and emitted-contract evidence. Reviewer acceptance remains open. Raw compatibility/platform findings and remaining release obligations retain their explicit dispositions; they are not relabeled as blanket passing gates.

Required contract:

- opt-in startup validation over registered targets, retaining H10-4's model/key identity and reusing the same provider through default aliases
- no runtime dependency on `datalinq.json`, companion configuration or model source files: compare finalized compiled provider metadata with live metadata using explicit runtime options and the existing connection
- D06's live server identifier rules and amended exact compiled-model MySQL/MariaDB Include selection, with SQLite's known comparer retained and ambiguous identities rejected
- D07's structured detected-limitation issues, independent of logging, with typed scope/aspect handling, narrowly withheld unprovable differences and the accepted default issue-failure policy
- explicit fail-startup, warning-only, and disabled policies
- reuse of current provider metadata readers, schema comparer, structured differences, and diagnostics
- cancellation and timeout support aligned with A10
- clear outcomes for missing secrets, connectivity, metadata read, drift, unsupported differences, and cancellation
- concise structured logging of actual error/comparison messages without sanitization, with D05's accepted full in-process context, normal exception chaining and cancellation semantics

Acceptance summary:

- a configured host can fail startup on actionable drift
- warning-only policy reports the same completed comparison findings and continues; failure to complete validation still blocks startup
- disabled policy performs no database access
- enabled validation targets execute sequentially in canonical first-selection order, with D04's continuation/stopping rules and a public startup exception carrying ordered comparison/operational outcomes, including successes
- validation never generates or applies a migration

Explicit non-goals:

- schema repair
- automatic migration application
- MSBuild/build-time validation
- source-generator database access
- interactive secret prompting during non-interactive startup

### T10: Application Testing Support

Durable design source: [Model Testing and Mocking Support](../../testing/Model%20Testing%20and%20Mocking%20Support.md).

**Implemented for review on 2026-11-15.** The internal harness uses `DataLinq.TestInfrastructure`. The public project, assembly, NuGet package and namespace use `DataLinq.Testing`. [W6 implementation and verification](W6%20Testing%20Support.md#implementation-and-review-handoff-2026-11-15)

- Provision and dispose an isolated SQLite-in-memory database using the consumer's model metadata.
- Supply transactional `Seed` and `SeedAsync` callbacks over the production session, including result-returning forms. Seed related rows explicitly using the keys returned by inserts.
- Run handlers with the real unit-of-work factory. In hosted tests, replace the selected model/key and preserve generated-service routing, borrowed ownership and W5 startup selections.
- Prove that committed rows are visible, a constraint failure rolls back preceding writes, fixtures are isolated, and external .NET 10 and 11 consumers can use the packed library.

W6 adds zero public mock types. The earlier row and graph builders, typed node handles, automatic FK propagation and new Memory integration are deferred. The production relation mutation design owns future graph insert semantics.

### G10: Source Type Alias Correctness

The [W7 implementation plan](W7%20Source%20Alias%20Correctness.md) covers mapped columns, reference and collection navigations on discovered models, and the file-reader diagnostic agreed on 2026-11-16. [Issue #93](https://github.com/bazer/DataLinq/issues/93)

Required contract:

- semantically resolve model property types from the active compilation
- emit stable resolvable type identities rather than file-local alias spelling
- derive nullability and reference/value classification from resolved symbols
- fail syntax-only paths with a focused unsupported-alias diagnostic where semantic resolution is unavailable
- include alias targets in incremental generator dependencies
- retain scalar-converter, keyword, qualified built-in, enum, nullable, and custom-type generation behavior

Acceptance summary:

- alias-backed model declarations compile without leaking file-local aliases into generated files
- changing only an alias target recomputes affected generated output in the same incremental driver
- aliases cannot make a value type nullable or a reference type non-nullable contrary to the resolved contract

Explicit non-goal: a broad generator or metadata architecture rewrite unrelated to semantic type identity.

### Correctness fixes before W8

After the [runtime upgrade](https://github.com/bazer/DataLinq/pull/276), require the [five fixes](Implementation%20Order%20and%20Integration%20Plan.md#correctness-fixes-before-w8) for decimal attributes, CLI type constants, scalar defaults, enum binding and provider metrics. Generated code must compile and agree with SQL. When source binding is uncertain, report the offending declaration before modifying files or databases. Retiring a provider must release its per-instance metrics state without losing other providers' observations.

Record [focused evidence](Release%20Evidence%20and%20Closeout%20Implementation%20Plan.md#correctness-fixes-before-w8) for each issue and repeat the checks on the integrated branch and frozen candidate.

### R10: Release Evidence And Closeout

Owner: [0.10 Release Evidence and Closeout Implementation Plan](Release%20Evidence%20and%20Closeout%20Implementation%20Plan.md).

Required contract:

- establish the 0.9 before-state before changing shared runtime paths
- add focused workstream gates as implementation lands
- validate the full provider/test/package/API/compatibility/documentation graph before release
- compare benchmarks and telemetry against a same-runner baseline
- produce one frozen-candidate manifest and explicit go/no-go decision
- stop before publication unless the maintainer separately authorizes publishing

## Dependency Graph

```mermaid
flowchart LR
    B["0.9 baseline and I/O inventory"] --> A["A10 async contracts"]
    A --> P["Native provider async execution"]
    P --> U["Public async APIs"]
    U --> H["H10 DI and unit of work"]
    H --> V["V10 startup validation"]
    H --> T["T10 unit-of-work testing"]
    A --> T
    S["SQLite in-memory provider"] --> T
    G["G10 source aliases"] --> SDK["SDK 11 and package upgrade"]
    SDK --> F["Five correctness fixes"]
    T --> F
    F --> R["R10 release closeout"]
    V --> R
    T --> R
    U --> R
```

G10 may proceed independently after the baseline is frozen. W6 seeding and DI replacement consume the implemented H10, W5 and SQLite contracts.

## Release Exit Criteria

DataLinq 0.10 is ready for maintainer release review only when:

- every A10, H10, V10, T10, and G10 acceptance summary is backed by tests
- all five pre-W8 fixes have passed their focused and integrated checks
- sync behavior remains compatible or every approved compatibility change is documented and dispositioned
- SQLite, MySQL, and MariaDB provider matrices pass for current supported targets
- cancellation and terminal-state tests cover provider and orchestration boundaries
- package inspection and external consumer smoke cover every new package and supported target framework
- ApiCompat has no undispositioned break
- applicable Native AOT, trim, WebAssembly, and browser gates are valid for the final package graph
- the benchmark comparison has complete artifacts, stable telemetry, and explicit disposition of every material change
- public docs describe only the final verified release boundary
- no item from the explicit non-goal list entered implementation without an approved roadmap revision

## Explicit Non-Goals

- [#65 atomic conditional updates](https://github.com/bazer/DataLinq/issues/65), set-based mutation, relation-aware mutation, batching, bulk execution, and audit events
- external-tool/Studio worker protocols and stable inspection documents
- MSBuild/build-time schema validation
- migration authoring, execution, history, locking, recovery, and repair
- Memory mutation, transactions, persistence, logs, replay, compaction, and browser storage
- broad join/grouping expansion
- relation-scoped query composition; its backlog proposal is not a prerequisite for async relation execution
- automatic query-plan or result-set caching
- generated typed keys, JSON query translation, general observability protocols, PostgreSQL, CDC, and DataLinq.Store execution

These are not stretch goals. They remain outside 0.10 until the roadmap is explicitly revised.

## Links

- [Public Roadmap](../../../Roadmap.md)
- [Development Roadmap](../../Roadmap.md)
- [0.10 Implementation Order and Integration Plan](Implementation%20Order%20and%20Integration%20Plan.md)
- [0.10 Async Public API Decisions](Async%20Public%20API%20Decisions.md)
- [0.10 Async Signature Inventory and Compatibility Matrix](Async%20Signature%20Inventory%20and%20Compatibility%20Matrix.md)
- [0.10 W0 Baseline and Evidence Plan](W0%20Baseline%20and%20Evidence%20Plan.md)
- [0.10 W0 Baseline Evidence](W0%20Baseline%20Evidence.md)
- [0.10 W0 I/O Execution Map](W0%20IO%20Execution%20Map.md)
- [0.10 Release Evidence and Closeout Implementation Plan](Release%20Evidence%20and%20Closeout%20Implementation%20Plan.md)
- [DataLinq 0.9 Implementation Roadmap](../v0.9/README.md)
