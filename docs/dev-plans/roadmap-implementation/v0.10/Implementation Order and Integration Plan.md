> [!WARNING]
> This is an implementation plan for a future release. It is not documentation of shipped DataLinq behavior.

# 0.10 Implementation Order And Integration Plan

**Status:** Accepted.

**Target release:** 0.10.

**Last reviewed:** 2027-01-02 ([#269](https://github.com/bazer/DataLinq/issues/269), runtime targets and five pre-W8 fixes).

**Authority:** The [0.10 implementation roadmap](README.md) owns release scope. This document owns dependency order, shared-contract decisions, merge gates, and stop rules.

## Purpose

The adoption work crosses query execution, providers, transactions, hosting, schema validation, testing, generators, packaging, and documentation. This plan prevents each surface from inventing a slightly different cancellation, lifetime, or testing contract.

It does not authorize implementation outside the 0.10 roadmap.

## Ownership Map

| Workstream | Durable design source | Shared contracts owned here | Release gate |
| --- | --- | --- | --- |
| A10 native async and cancellation | [Async and Lazy Loading](../../query-and-runtime/Async%20and%20Lazy%20Loading.md) | async provider/access contracts, cancellation, sync/async parity | A10 gate |
| H10 DI, hosting, and unit of work | [Dependency Injection and Hosting Integration](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md) | service lifetimes, read root, unit-of-work factory, disposal | H10 gate |
| V10 startup validation | [Schema Validation Hooks](../../providers-and-features/Schema%20Validation%20Hooks.md) | host policy, structured result, cancellation/timeout behavior | V10 gate |
| T10 testing support | [Model Testing and Mocking Support](../../testing/Model%20Testing%20and%20Mocking%20Support.md) | public SQLite fixture, transactional seeding, host registration replacement | T10 gate |
| G10 source aliases | [Issue #93](https://github.com/bazer/DataLinq/issues/93) | semantic type identity and incremental dependencies | G10 gate |
| Model generation and diagnostics | [Pre-W8 fixes](#correctness-fixes-before-w8) | source binding, model regeneration and provider metrics lifetime | [Focused checks](Release%20Evidence%20and%20Closeout%20Implementation%20Plan.md#correctness-fixes-before-w8) |
| R10 release evidence | [Release Evidence and Closeout Plan](Release%20Evidence%20and%20Closeout%20Implementation%20Plan.md) | manifests, candidate identity, evidence validity, go/no-go | final gate |

## Decisions To Freeze Before Public API Work

### D10-1: Async Contract Shape

The accepted decisions and remaining OAPI questions live in [Async Public API Decisions](Async%20Public%20API%20Decisions.md). `Transaction()` stays synchronous and lazy, execution mode is chosen per operation, and public cancellation tokens are optional. Generated single-reference methods use `<PropertyName>Async()` without a `Load` prefix; collection handles remain synchronous and expose async execution terminals. These decisions do not replace W0 evidence or freeze unproven signatures.

Complete the audit and decide/test:

- which current public operations perform I/O
- which receive `Async` counterparts in the initial release
- which I/O operations accept an optional final `CancellationToken`; local construction/composition needs no token, and internal contracts may require explicit propagation
- enforce revised AAPI-8: public key/single-reference lookups, query/relation terminals, collection accessors, and disposal use `ValueTask`; prepared scalar/row execution, mutations, transaction completion/callbacks, and other non-LINQ awaitable operations use `Task`, with generic result types as appropriate; measure implementation costs without claiming a signature alone proves a performance improvement
- enforce AAPI-11's approved breaking rename to `AsKeyValuePairs()`, restoring standard row `AsEnumerable()`; A10 owns the narrow synchronous correction before async execution work, with T10 follow-through for custom/testing implementations and explicit source/binary migration evidence
- enforce AAPI-12's explicit async row view, local predicate semantics, and collection accessor names/result shapes
- verify framework async LINQ on .NET 10 and 11 with packed consumers. The 8/9 fallback in AAPI-13 is obsolete for this release.
- enforce AAPI-14 and AAPI-51 through AAPI-53: one async collection row primitive, overridable acyclic defaults, explicit unsupported capability, concrete member exposure, and consistent relation-scoped keyed results without synchronous database fallback or recursive forwarding
- enforce AAPI-15's public model-base visibility, overridable single-reference methods, and focused generated-name/inheritance diagnostics without automatically expanding mutable/shared model interfaces
- enforce AAPI-16's required-reference validation in both synchronous and asynchronous navigation, nullable optional references, and duplicate-target failures; A10 owns runtime/generator work with T10 parity and explicit migration evidence
- enforce AAPI-17/AAPI-18: direct `IAsyncEnumerable<T>` views and prepared-sequence `ExecuteAsync(...)`, no universal streaming guarantee, explicit completed materialization, deferred sequence I/O, ordinary/prepared/terminal parameter-capture boundaries, and sequential repeat enumeration without permanent result caching
- enforce AAPI-19/AAPI-20: optional method/enumerator tokens honored together, cancellation during buffered iteration, ownership/disposal on every enumeration exit, rejection of another execution during a live transaction reader, and preservation of validated later relation source transitions
- enforce AAPI-27 through AAPI-30: mutation identity/values captured before first suspension, exclusive use of pending mutable inputs, exactly-once synchronous local edits, and finite multi-model enumeration/capture before execution; retain documented reference-value/async-void limits
- enforce AAPI-31 through AAPI-33: task-returning transaction-only/token-aware callback families, helper-owned completion with explicit token propagation, and results delivered after commit/finalization/cleanup; materialize transaction-bound deferred results inside callbacks without hidden transaction retention
- enforce AAPI-34 through AAPI-38: one active execution operation per transaction across sync/async paths, resource-lifetime and private internal/mutable/helper ownership, rejected caller disposal during active work, and safe recovery without commit for unfinished callbacks
- enforce AAPI-39 through AAPI-41: existing per-relation coordination with independent wait cancellation, invalidation-safe row/index/relation publication, complete-result versus individual-row caching, and transaction/database isolation without a general coalescing system
- enforce AAPI-42 through AAPI-48: deliberate `DataLinq.Linq` query extensions/static entry, validated `IQueryable<T>` receivers, supported terminal/expression-predicate/default/numeric-selector overloads, and list/array versus standard local async collection materialization; no added LINQ translation or catch-all fallback
- enforce AAPI-49/AAPI-50: existing database/transaction/generated key helper families and source overloads, typed model-to-provider normalization exactly once, capture before suspension, nullable missing-key results, and null-key sentinel parity; AAPI-75/AAPI-76 separately select narrow Memory FindAsync and retain generated/prepared source boundaries
- enforce AAPI-54/AAPI-55: retained synchronous reference covariance plus the invariant async capability, shared loader state with separate execution paths, public overridable navigation, required/optional/cardinality/capability failure distinctions, and focused error-severity DLG collision diagnostics
- enforce AAPI-56 through AAPI-58: mirrored lower-level string/command/helper execution with verified async capability, the async reader companion, ephemeral current-row versus materialized results, and explicit owned/borrowed command/reader/connection lifetimes without arbitrary command cloning
- enforce AAPI-59 through AAPI-61: shared raw/managed adapter execution gates without raw mutation tracking or inferred read-only SQL, consuming synchronous attachment, and async disposal on owning roots with explicit dependency/DI ownership
- enforce AAPI-62/AAPI-63: typed immutable failure snapshots through exception access and Transaction.FailureContext, plus validated provider-scoped DataLinqExecutionOptions.RecoveryRollbackTimeout with preserved constructors and no global/live/per-operation timeout proliferation
- enforce AAPI-64 through AAPI-67: distinct async probe/metadata semantics, cancellation outside metadata Option failures, complete runtime validation and captured configuration, effective database identity and owned resources, fresh metadata without hidden mutation or atomic-DDL promises
- enforce AAPI-68 through AAPI-72: existing mutation/finite collection-insert families, generated typed bridges and independently owned source-less helpers, narrow nullable Save behavior, genuine async reads for unchanged updates, and untyped provider callbacks without overload/batch expansion
- enforce AAPI-73 through AAPI-78: explicit returned navigation/DTO results without strict sync-I/O enforcement, existing Memory query subset and narrow async lookup, retained navigation/prepared-source exclusions, existing collection-double compatibility, immediate cooperative completion, and explicit missing capability without fallback or public flags
- enforce AAPI-79 through AAPI-81: operation-level SQLite limits, MySQL/MariaDB operation/connection trust and timeout separation, backend/consumer evidence, and an explicit remaining constructor/setup/administrative I/O audit
- enforce AAPI-82 through AAPI-85: synchronous construction/preparation and preserved SQLite setup timing, explicit journal-mode/provisioning counterparts, unsupported custom defaults, captured registration/inputs and partial-creation/error/resource behavior without migrations or destructive recovery
- enforce AAPI-86 through AAPI-90: complete fluent read helper results, private per-invocation mutable-builder state, disabled fluent mutation exclusions, public canonical-key TableCache lookup, and synchronous local maintenance/callbacks
- enforce AAPI-91 through AAPI-95: immutable diagnostic namespace/fields/direct accessor, identity and snapshot isolation, separate public classification/outcome enums, exact recovery flags and defensive ordered original secondary exceptions
- enforce AAPI-96 through AAPI-99: preserved concrete/shared/protected constructors and options property/interface defaults, bounded immutable pre-setup capture, DLG004 conflict binding/locations/database isolation, and retained synchronous MariaDB constructor probing
- enforce AAPI-100 through AAPI-102: class-based raw model readers and provider-transaction completion/disposal with unsupported legacy defaults, preserved managed ownership, exact diagnostic enum assignments, and the DataLinq execution-options namespace
- enforce AAPI-103 through AAPI-105: exact unconstrained query Min/Max nullable declarations, complete local relation predicate/numeric/generic extrema overloads, and inherited provider-interface disposal defaults with concrete/base dispatch and no synchronous fallback
- enforce AAPI-106 through AAPI-111: core validation types/snapshots, complete differences and independent failure policy, comparison-scoped Include/empty schemas, bounded per-command timeout, framework async LINQ on both supported targets, and locked 0.9.2 compatibility including Memory with actual emitted evidence

Relation query composition is excluded from 0.10 under revised AAPI-10. Its [backlog proposal](../../query-and-runtime/Relation-Scoped%20Queries.md) creates no parser, test-helper query capability, or release-gate dependency here; existing database/transaction query roots remain in scope.

Do not add public async methods incrementally until one audit proves the surface is coherent.

### D10-2: Provider Cancellation And Failure Semantics

OAPI-3's enumeration contracts are accepted under AAPI-17 through AAPI-20, OAPI-4's failure policies under AAPI-21 through AAPI-26, OAPI-5's mutation/callback contracts under AAPI-27 through AAPI-33, and OAPI-6's concurrency/cache policies under AAPI-34 through AAPI-41. Resolve the exact signature/provider questions in the [API decision record](Async%20Public%20API%20Decisions.md#open-decisions-before-the-complete-api-is-frozen) without reopening those accepted boundaries.

Implement and prove:

- ordinary argument/lifecycle validation before pre-cancellation, including cached execution and unused commit; preserve prior transaction work and completed success
- private first-use initialization publication and unusable wrappers after interrupted initialization, without automatic reset/replay; successful initialization followed by pre-command cancellation remains distinct
- reusable canceled reads only after cleanup and provider trust are established; no partial materializer success or false complete relation publication
- poisoning after interrupted writes/post-write hydration, cancelable required I/O, and uninterrupted short local consistency finalization; prevent committing a canceled multi-model call's completed prefix
- independent confirmed/unknown database completion outcomes that survive subsequent finalization, notification, and cleanup failures, with terminal recovery restrictions
- explicit rollback caller tokens versus independent recovery rollback tokens; AAPI-63's positive finite provider-scoped 30-second starting recovery budget begins at automatic rollback, with no budget-restarting retries, total-cleanup deadline, or unsafe abandoned work; verify provider feasibility before API freeze
- throwing disposal, primary/secondary failure precedence where DataLinq owns execution/cleanup, documented scope-exit limitations, and no duplicate reporting of already-reported cleanup failures
- structured cause/stage/outcome/recovery/secondary-failure information for explicit and implicit helpers, preserving ordinary exception identity and provider codes
- deterministic overlap/admission/recovery and cache invalidation/publication races under AAPI-34 through AAPI-41, including mixed sync/async execution, independent waiter cancellation, and cleanup failures without unsafe abandoned work

OAPI-7's discussed design policies are accepted through AAPI-111, including G01–G03 and E01–E06 in the [signature inventory](Async%20Signature%20Inventory%20and%20Compatibility%20Matrix.md). Implementation, emitted manifests and all listed consumer/ApiCompat checks remain open. OAPI-8/OAPI-9 policies are accepted under AAPI-73 through AAPI-81; actual provider interruption/classification and recovery-budget feasibility still require W1/W2 evidence. AAPI-34 through AAPI-41 settle wider operation/shared-load coordination, private ownership across awaits, and recovery of unfinished callback work. Private gate/versioning representations and cost remain implementation choices; preserve AAPI-28's exclusive mutable lifetime and AAPI-32's borrowed completion restrictions.

Provider differences may be explicit, but they cannot become silent semantic drift.

### D10-3: Host Lifetime And Unit-Of-Work Ownership

**Design progress, 2026-10-01:** [H10-1 through H10-3](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#h10-3-explicit-composable-units-of-work) settle existing-package placement, shared singleton read infrastructure, and explicit composable operation ownership. Participant rollback requests, native results, and generated service entry points reuse managed transaction completion. Exact registration/host-disposal mechanics and the bounded signature review remain open; this is not implementation evidence.

Define:

- the reusable provider/database state lifetime
- connection and transaction ownership
- the read-only injected root
- the explicit unit-of-work factory and instance boundary
- participation by nested application services
- commit, rollback, cancellation, failure, and disposal terminal states
- host shutdown ownership

Do not introduce an ambient session to avoid making this decision.

### D10-4: Startup Validation Policy

Define one structured validation result and explicit policies for:

- fail startup
- log warning and continue
- disabled/no database access

The host adapter consumes this result; it does not invent a second schema comparison model. AAPI-64 through AAPI-67 settle async validation/probe contracts, configuration capture, operational failure versus schema differences, effective database identity, and fresh complete metadata without hidden creation/repair. Propagate startup cancellation, keep command timeout separate from a whole-operation token, and preserve provider/SQLite resource ownership.

**W5-D01 accepted, 2026-10-31:** warning-only permits startup after completed comparison findings that fail policy, preserving the result's flags/severities/issues. Configuration, activation, unsupported capability, connection, incomplete-read and timeout failures still block startup in either enabled mode. Cancellation propagates after owned work settles. No best-effort operational-failure continuation is included. See the [decision and outcome matrix](W5%20Startup%20Schema%20Validation.md#w5-d01-what-warning-only-permits).

**W5-D02 accepted, 2026-10-31:** attached and central selection reuse canonical W4 model/key registrations. Defaults precede host defaults and target overrides; global Disabled wins. Deduplicate aliases/unconfigured repetitions, require one explicit configuration owner per target, and reject missing targets or enabled setup without selections. Supplied databases use W4 instance/factory ownership; arbitrary provider-factory targets are deferred. Retain normal provider activation effects and freeze validation settings before execution. See the [target/configuration decision](W5%20Startup%20Schema%20Validation.md#w5-d02-target-api-settings-precedence-and-duplicates).

**W5-D03 accepted, 2026-10-31:** use one internal `IHostedLifecycleService.StartingAsync` adapter to gate normal hosted workers and web-server startup, including concurrent startup. Finish application-owned migrations before `host.StartAsync` or at deployment time; custom sequencing uses the direct validator with the automatic hook disabled. Preserve constructor/independent callback side-effect limits and cooperative cancellation with owned-resource settlement. See the [startup phase and migration decision](W5%20Startup%20Schema%20Validation.md#w5-d03-startup-phase-and-external-migrations).

**W5-D04 accepted, 2026-10-31:** collect target outcomes sequentially in canonical first-selection order, continuing to independent targets after completed comparisons and isolated operational failures once owned work settles. Apply D01 and reject startup with one public host exception carrying read-only ordered outcomes, including successes and separate operational failures. Configuration, callback/logger and orchestration errors stop scheduling while preserving completed outcomes; cancellation propagates as cancellation after settlement. Do not fabricate unread-target results or add retries, parallel execution or a persistent report cache. See the [multi-target execution and failure contract](W5%20Startup%20Schema%20Validation.md#w5-d04-multi-target-execution-and-the-host-failure-contract).

**W5-D05 accepted, 2026-10-31:** preserve actual error/comparison messages without sanitization, with concise logs and full in-process results, original exceptions/stacks, failure trees and secondary cleanup context. Preserve ordinary host exception chaining, cancellation and callback-origin classification; avoid recursive failed-logger reporting. Reserve the result exception for completed policy failure. No restricted diagnostic accessor or MariaDB message-sanitization change is required. Application logging controls filtering and framework verbosity. See the [diagnostic and exception contract](W5%20Startup%20Schema%20Validation.md#w5-d05-operational-exceptions-and-actionable-diagnostics).

**W5-D06 accepted, 2026-10-31:** read the live server's `lower_case_table_names` once per owned metadata read and apply identifier-specific matching consistently, rejecting ambiguities and unreadable settings. AAPI-108 is amended to require exact compiled-model MySQL/MariaDB Include spelling before validation metadata I/O, with SQLite retaining its known comparer. Runtime validation remains independent of `datalinq.json` and model source files; no new casing option or CLI/import behavior change is introduced. See the [identifier/Include decision](W5%20Startup%20Schema%20Validation.md#w5-d06-server-name-comparison-and-before-io-include-validation).

**W5-D07 accepted, 2026-11-01:** emit structured issues for the accepted detected-omission catalogue, independently of logging, including SQLite generated/hidden-column detection. Use typed owner/object/aspect identities for scope and narrow withholding of unprovable comparison claims; retain all provable differences and operational failures. Keep the default independent issue-failure policy and original messages, preserving CLI/import behavior. See the [limitation issue decision](W5%20Startup%20Schema%20Validation.md#w5-d07-typed-issues-from-successful-but-limited-metadata-reads). All seven decisions are accepted; their implementation evidence is recorded in the W5 handoff below.

AAPI-106 through AAPI-109, with the [H10-1 package-placement amendment](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#h10-1-integration-in-existing-packages), fix runtime types and hosting integration in core with separate namespaces/responsibilities, immutable result snapshots retaining Info, independent threshold/issue policy, comparison-scoped Include and empty-schema behavior, and null/default, zero/unlimited, rounded positive command timeouts capped at 2,147,483 seconds. The adapter must not discard structured differences to filter logs, fabricate empty schemas from reader failures or silently ignore timeout settings.

### D10-5: Testing Fidelity Boundary

**W6 scope accepted on 2026-11-14.** Application tests seed a real SQLite fixture through the session and verify committed state. Stand-alone business tests can supply application-owned collaborators or use the existing core collection double. SQL dialect, native cancellation, locking and uncertain commit outcomes require evidence from their provider suites. AAPI-74 through AAPI-81 govern existing Memory regression evidence.

### D10-6: Performance Evidence Policy

Freeze a 0.9 baseline with the current benchmark harness before shared runtime changes. Issue #26 remains contextual debt; 0.10 blocks on new unexplained regressions, not automatic satisfaction of its literal final-0.8 parity target.

## Authoritative Dependency Graph

```mermaid
flowchart TD
    W0["W0 baseline and I/O inventory"] -->|limited W1 exception| W1["W1 async/cancellation contracts"]
    W1 --> W2["W2 provider-native async"]
    W2 --> W3["W3 public async surface"]
    W3 --> W4["W4 DI and unit of work"]
    W4 --> W5["W5 startup validation"]
    W4 --> W6B["W6B application workflows and host replacement"]
    W4 --> W6A["W6A SQLite fixture and session seeding"]
    W6A --> W6B
    W0 --> W7["W7 source alias correctness"]
    W3 --> W8["W8 provisional integration evidence"]
    W5 --> W8
    W6B --> W8
    W7 --> SDK["SDK 11 and package consumers on .NET 10 and 11"]
    SDK --> DEC["#258 decimal defaults"]
    SDK --> CTX["#270 CLI constants and source context"]
    CTX --> DEF["#271 scalar defaults"]
    CTX --> ENUM["#272 enum binding"]
    SDK --> MET["#275 provider metrics"]
    W6B --> MET
    DEC --> W8
    DEF --> W8
    ENUM --> W8
    MET --> W8
    W8 --> W9["W9 frozen-candidate closeout"]
```

## Implementation Waves

**Accepted sequencing exception, 2026-09-17:** the [W0-F1 investigation](SQLite%20Pool%20Ownership%20Investigation.md#accepted-limited-w1-exception) authorizes internal W1 contracts and controllable-provider tests while the submitted SQLite correction awaits upstream integration. W0 is not fully closed. Native SQLite acceptance, final provider feasibility/public API freeze and release approval remain blocked on verified official-package adoption and affected evidence. This changes only the W0-to-W1 scheduling edge; other wave dependencies remain in force.

### W0: Baseline And I/O Inventory

The [W0 baseline and evidence plan](W0%20Baseline%20and%20Evidence%20Plan.md) records accepted W0-P1 through W0-P6, including .NET 10 for all new benchmark baseline/candidate runs. The evidence tooling, benchmark-target migration, [sealed baseline capture](W0%20Baseline%20Evidence.md) and [I/O map](W0%20IO%20Execution%20Map.md) are recorded. W0-F1 remains open pending adoption of the tested upstream SQLite correction and affected evidence; only the scoped W1 exception above permits progress before its closeout. AAPI-111, as explicitly amended by the user on 2026-09-16, fixes the published 0.9.2 compatibility baseline, distinct from current-development performance/test identity. The earlier PluginHook compatibility question is resolved by that amendment and no longer blocks W0.

Required work:

- record clean commit, SDK, package graph, supported frameworks, provider targets, and test catalog
- inventory query, relation, mutation, transaction, metadata-read, and validation I/O boundaries
- map every current synchronous provider call to its native async availability
- capture current public API and generated-code snapshots
- run the focused/full test baselines and the benchmark lanes affected by async orchestration
- record current logging, metrics, cache, invalidation, and transaction-terminal behavior

Exit gate:

- the audit has no unowned I/O path
- later work can compare against immutable evidence rather than recollection
- D10-1 through D10-6 have named owners and unresolved questions are explicit

### W1: Internal Async And Cancellation Contracts

**Integration status (2026-09-23):** [W1 Closeout](W1%20Closeout.md) reconciles the complete internal requirement/I/O inventory, verifies 5,226 local cases in both Debug and Release and all 90 canonical benchmark rows, and records the retained performance trade-offs. [PR #227](https://github.com/bazer/DataLinq/pull/227) is the required exact-head CI and guarded integration receipt. After that verified merge, no internal W1 deliverable remains; native W2, public/packed W3 and the limited W0-F1 exception stay separate. The following paragraphs preserve earlier slice history, not new outstanding W1 work.

The current [functional and I/O audit](W1%20Functional%20and%20IO%20Audit.md) maps all 21 completion requirements to runtime/test evidence and merged history, with explicit reviewed, pending and open states. Its [first review batch](W1%20Functional%20and%20IO%20Audit.md#lifetime-and-relation-review) records F01/F04–F08, its [mutation review](W1%20Functional%20and%20IO%20Audit.md#mutation-review) records F09, and its [raw-execution review](W1%20Functional%20and%20IO%20Audit.md#raw-execution-review) records F10. Its [query and key-capture review](W1%20Functional%20and%20IO%20Audit.md#query-and-key-capture-review) records F11, corrects prepared projected-array snapshots for sync/async calls and proves warm transaction-local lookup behavior, with 5,139 broad local passes. Its [relation review](W1%20Functional%20and%20IO%20Audit.md#relation-coordination-and-publication-review) records F12 coordination and publication, adds four waiting-caller controls without runtime changes and passes 5,143 broad local cases. Its [metadata and existence-probe review](W1%20Functional%20and%20IO%20Audit.md#metadata-and-existence-probe-review) records F13/F14, corrects stale local-failure reports and overbroad availability mapping, adds 26 controls and passes 5,169 broad local cases. Its [administrative lifetime review](W1%20Functional%20and%20IO%20Audit.md#journal-provisioning-and-root-lifetime-review) records F15–F17, fixes stale setup-report attribution in journal mode/provisioning, adds 12 controls and passes 5,181 broad local cases. Its [cross-family diagnostic review](W1%20Functional%20and%20IO%20Audit.md#cross-family-diagnostic-review) records F20, corrects stale mutation/completion reports, adds 18 controls and passes 5,199 broad local cases. Next are performance and final integration (F19/F21), including all six strict W0 lanes; W1 is not complete.

The [telemetry allocation reduction](W1%20Telemetry%20Allocation%20Reduction.md) adds two late-listener controls and passes 5,201 broad local cases. Its clean before/candidate nine-row benchmarks reduce warm-key allocation overhead from +15.1% to +2.9%, with unchanged workload telemetry, but five allocation warnings remain. The subsequent [coordination measurements](W1%20Coordination%20Measurements.md) capture thirteen internal workloads on a clean commit and pass all 3,858 unit cases, including five new evidence-gate controls. These are bounded diagnostics, not F19/F21 closure; remaining cost review and all six final strict lanes stay open.

The subsequent [allocation-stage review](W1%20Allocation%20Stage%20Review.md) verifies 48 strict rows and unchanged telemetry, with two cold typed-ID allocation warnings and two latency warnings still unresolved. The [owned-cleanup occurrence correction](W1%20Owned%20Cleanup%20Occurrences.md) reproduces and fixes stale reader-to-command cleanup attribution in three modes, preserves fresh reports, and passes eight focused plus 5,214 broad cases. It extends the bounded F20 review; final committed performance and integration evidence remain F19/F21.

The [activity-scope allocation reduction](W1%20Activity%20Scope%20Allocation%20Reduction.md) removes unobserved mutation/transaction activity scopes while retaining late metrics and observer-failure handling. Six new controls pass within 5,220 broad cases. The strict nine-row candidate saves 768–891 B per CRUD workflow and about 195 B per update versus its immediate control, with unchanged telemetry and no latency warnings in that capture. Five allocation warnings, remaining stage findings, all six final strict lanes and F19/F21 closeout remain open.

The [six-lane performance checkpoint](W1%20Six-Lane%20Performance%20Checkpoint.md) captures all 90 canonical rows on clean integration `726810c6`, verifies 126 raw receipts and preserves unchanged telemetry. It records 13 allocation warnings and 19 latency warnings, so performance is not accepted. The [paired allocation diagnostics](W1%20Paired%20Allocation%20Diagnostics.md) compare nine workloads against the exact W0 runtime with matching checksums/telemetry and identify substantial diagnostic-scope/context costs. F19 now requires residual attribution and timing disposition; F21 still requires final I/O, broad-evidence and integration closeout.

The [paired timing follow-up](W1%20Paired%20Timing%20Follow-up.md) adds 23 W0/current comparisons with 106 verified raw receipts and unchanged telemetry. The nine-row allocation pair is strict canonical evidence; four other pairs are supplemental diagnostics. Thirteen allocation warnings, three latency warnings and six noisy latency rows remain in that set, including a larger ordinary scalar Any warning. All original findings and the rejected CRUD-filter attempt are retained. F19 still requires residual attribution, timing controls and disposition; F21 remains open.

The [timing controls](W1%20Timing%20Controls.md) add four longer-warmup scalar histories and 132 descriptive probe rows in ABBA order, with 28 scalar raw receipts and twelve complete probe reports independently verified. The earlier +54.02% ordinary scalar Any warning does not recur, but allocation and several read/stage timing costs remain. All thirteen previously uncontrolled original latency cases now have supplemental coverage, not acceptance. Failed probe pilots and all positive/inconclusive results are retained. Next is a tested reduction of scopes on completed iterator calls, followed by measured cost disposition; F19/F21 remain open.

The [materialization occurrence follow-through](W1%20Materialization%20Failure%20Occurrences.md) adds report checkpoints between row conversion, buffered completion, nested transforms and post-reader relation completion, and uses captured continuation completion/recovery through late observers. Its 30 new cases pass within 5,014 broad local passes. Checkpoint capture allocates no per-row object in the bounded control; full coordination/failure-reporting costs, classification/preflight/per-model/I/O mapping, adapter readiness and all six final W0 performance lanes remain open.

The preceding [settled failure occurrence follow-through](W1%20Settled%20Failure%20Occurrences.md) isolates post-cleanup conversion, buffered reader cleanup, optional assessment and recovery-policy getters, and preserves initialization diagnostics and stack before cleanup can overwrite a reused exception. Its 40 new cases pass within 4,984 broad local passes. Subsequent row/completion evidence is above; added successful-path scope costs remain unmeasured.

The preceding [no-dispatch recovery restriction follow-through](W1%20No-Dispatch%20Recovery%20Restrictions.md) prevents five async adapters from erasing provider Initialization/Lost evidence and shares its failure-only normalization with synchronous raw execution. All 30 new cases and 4,944 broad local cases pass. Its eager read/relation assessment gap is addressed by the follow-through above.

The preceding [raw execution diagnostics slice](W1%20Raw%20Execution%20Diagnostics.md) carries standalone actual/absent provider identity through eager and reader failures, consumes current command-specific synchronous no-dispatch evidence and isolates cleanup/assessment occurrences. Its 116 new cases pass within 4,914 broad local passes. Its async no-dispatch restriction gap is addressed by the follow-through above.

The preceding [administrative session diagnostics slice](W1%20Administrative%20Session%20Diagnostics.md) isolates each session-cleanup and availability-classifier occurrence and classifies known missing-session guards without guessing provider causes. Its 32 new cases pass within 4,798 broad local passes. Standalone raw attribution, remaining dispatch-evidence consumers, complete classification/I/O mapping, adapter readiness and measured coordination costs remained open at that checkpoint.

The [administrative failure classification follow-through](W1%20Administrative%20Failure%20Classification.md) distinguishes local probe/parser failures, known incomplete-result/command-lifetime violations and scoped logger notifications. Its 26 new cases and six strengthened metadata cases pass within 4,766 broad local passes. Administrative session/preflight attribution, standalone provider/raw paths, complete I/O mapping, adapter readiness and all six final W0 performance lanes remain open.

Execution record and PR-sized slices: [W1 internal execution contracts](W1%20Internal%20Execution%20Contracts.md). The command/reader acquisition foundation is internal and is not wired into production providers. The [transaction ownership and initialization foundation](W1%20Transaction%20Ownership%20and%20Initialization.md) shares leases with the existing synchronous mutation/completion guard, while native initialization, complete transaction/source orchestration and the full W1 exit gate remain open.

The merged [owned reads](W1%20Owned%20Read%20Execution.md), [query/relation ownership](W1%20Query%20and%20Relation%20Ownership.md), [async reader enumeration](W1%20Async%20Reader%20Enumeration.md), [read failure/recovery](W1%20Read%20Failure%20and%20Recovery.md) and [automatic recovery rollback](W1%20Automatic%20Recovery%20Rollback.md) establish bounded ownership and recovery contracts. The subsequent [helper lifetime/draining slice](W1%20Helper%20Lifetime%20and%20Draining.md) adds internal callback completion and tracked-work handoff. The [eager read follow-through](W1%20Eager%20Read%20Failure%20Reporting.md) covers pending eager failure observation and independent owned command/reader cleanup. The [managed async completion slice](W1%20Managed%20Async%20Completion.md) connects confirmation, recovery and helper cleanup to existing cache/mutable finalization. The [W1 completion audit](W1%20Completion%20Audit.md) tracks every remaining contract, integration and evidence gate; native/public wiring and provider/host options remain in their later waves.

Required work:

- introduce internal async provider/access/source interfaces without changing public support claims
- carry cancellation through query execution, row loading, relation loading, mutation, transaction, and schema metadata boundaries
- preserve immutable invocation snapshots across awaits
- add focused cancellation/failure tests with deterministic controllable providers
- keep synchronous implementations direct

The [async relation loading slice](W1%20Async%20Relation%20Loading.md) adds shared synchronous/asynchronous cold-load coordination, independent waiting cancellation and generation-safe buffered publication with controllable evidence. The [relation keys and targets follow-through](W1%20Relation%20Keys%20and%20Targets.md) reconciles converted/binary/composite keys, GUID writer capture and keyless candidate-key views, fixing async rejection and synchronous false cache identity. The [owning-root disposal slice](W1%20Owning%20Root%20Disposal.md) adds internal shared disposal state, independent cleanup/failure preservation and safe owned-maintenance shutdown without draining dependent application work. It also clarifies internal adapter compatibility readiness versus W2 production wiring under the accepted limited W1 exception. [Async provisioning](W1%20Async%20Provisioning.md) captures registration/script inputs and integrates explicit internal execution with owned command/session cleanup and partial-effect failure handling. [Async metadata reads](W1%20Async%20Metadata%20Reads.md) adds captured import/runtime separation, sequential reader/scalar commands, per-command timeout/token propagation and complete publication after owned cleanup. [Async existence probes](W1%20Async%20Existence%20Probes.md) adds captured local/scalar/first-row execution and availability-only failure mapping with cancellation and cleanup protection. [Async journal mode and the setup audit](W1%20Async%20Journal%20Mode%20and%20Setup%20Audit.md) adds captured internal non-query execution, independent cleanup and confirmed-command cancellation behavior while preserving existing synchronous constructor/setup boundaries. [Failure correlation and admission diagnostics](W1%20Failure%20Correlation%20and%20Admission%20Diagnostics.md) adds immutable operation/provider identity, isolated overlap snapshots and raw-command/completion/helper integration. [Async read correlation](W1%20Async%20Read%20Correlation.md) carries explicit operation/provider identity through captured SQL queries, key lookups, relations and deferred raw/model reads while preserving child recovery restrictions. [Async mutation correlation](W1%20Async%20Mutation%20Correlation.md) preserves requested mutation/Save identity through statement execution, private hydration, admission rejection and helper recovery, with distinct local-finalization classification. [Nontransactional correlation](W1%20Nontransactional%20Failure%20Correlation.md) binds Memory and administrative operation kinds, captured provider IDs and explicitly absent standalone identities while preserving nontransactional completion/recovery semantics. [Scoped failure attribution](W1%20Scoped%20Failure%20Attribution.md) rejects stale invocation facts before recovery in common coordinators and preserves owned snapshots across helper draining and metadata parsing. The [initial performance checkpoint](W1%20Initial%20Performance%20Checkpoint.md) captures nine W0 rows twice and a pre-attribution control; all three comparisons require review, including persistent added update allocations and variable timing warnings. [Synchronous read diagnostics](W1%20Synchronous%20Read%20Diagnostics.md) extends attribution to eager read resources and root/private iterator calls, and preserves row-conversion/read failures through both cleanups. The [mutation preflight allocation reduction](W1%20Mutation%20Preflight%20Allocation%20Reduction.md) removes successful-path operation-label allocation while retaining every guard, with complete 48-stage and nine-row comparisons. Update allocation improves to +2.1% versus W0, but cold relation remains +14.6% and neither performance comparison is accepted as a final pass. [Async query telemetry](W1%20Async%20Query%20Telemetry.md) adds captured logical SQL entity/scalar activities and counts through cleanup and local composition, with 39 controllable cases for cancellation, incomplete enumeration, callback failures and activity restoration. [Async mutation telemetry](W1%20Async%20Mutation%20Telemetry.md) preserves original failures through independent observer attempts, maintains write-dependent poisoning and helper recovery, and adds 29 controllable cases while retaining all query-telemetry regressions. [Async transaction telemetry](W1%20Async%20Transaction%20Telemetry.md) adds independent completion reporting without rewriting native certainty, a controllable first-use hook, once-only closure and caller-context preservation inside helper cleanup, with 29 new cases and 4,517 broad local passes. That slice leaves built-in native binding and protected synchronous telemetry unchanged; the later synchronous transaction slice below repairs existing synchronous completion. [Command telemetry](W1%20Command%20Telemetry.md) corrects the existing synchronous provider boundary and adds internal async hooks, independently finalizes reporting and unreturned readers, and preserves command-specific no-dispatch evidence without bypassing assessment or cleanup restrictions. Its 44 new cases and all 141 telemetry cases pass, with 4,561 broad local passes. [Synchronous query telemetry](W1%20Synchronous%20Query%20Telemetry.md) extends failure ownership to synchronous SQL logical queries, including per-call iterator activity restoration, typed entity conversion and exact-key terminals. Its 58 new cases and all 199 reporting cases pass, with 4,619 broad local passes. [Synchronous mutation telemetry](W1%20Synchronous%20Mutation%20Telemetry.md) extends owned reporting through statement cleanup, cache/hydration/lifecycle finalization, requested Save identity, no-dispatch and written-prefix safety, provider assessment and failed-initialization recovery. Its 58 new cases and all 257 reporting cases pass, with 4,677 broad local passes. [Synchronous transaction telemetry](W1%20Synchronous%20Transaction%20Telemetry.md) now records native certainty before observers, composes native cleanup with managed finalization, makes failed telemetry startup terminal and reports once under the requested completion kind. Its 41 new cases and all 298 reporting cases pass, with 4,718 broad local passes and clean core/SQLite/MySQL builds for .NET 8/9/10. [Completion failure classification](W1%20Completion%20Failure%20Classification.md) adds known local causes, distinct notification/cache-recovery stages and immutable capture at each cache failure, retaining specific nested diagnostics and disposal-only recovery after failed cache recovery. Its 22 new cases and all 4,740 broad local cases pass. Isolated scope/coordination costs, the remaining benchmark lanes, higher synchronous orchestration/classification, administrative telemetry and the final cross-family audit remain explicit completion gates.

Exit gate:

- the contracts can express every inventoried I/O path
- no production path uses `Task.Run` as provider async
- no public API is frozen before provider feasibility is proven

### W2: Native Provider Async Execution

Execution record: [W2 Native Provider Async Execution](W2%20Native%20Provider%20Async%20Execution.md). The user accepted one draft PR with incremental commits/reviews and continued provider development pending official SQLite 10.0.13 adoption on 2026-09-24. This scheduling decision preserves W0-F1, SQLite acceptance and release gates.

**Closed, 2026-09-28:** [W2 closeout](W2%20Closeout.md) records reviewer confirmation of all four fixes in `7b6607b6`, no additional actionable findings, and the user's explicit authorization to merge PR #229 into `v0.10`. Clean full Debug and Release matrices each pass 8,558/8,558 tests; the earlier performance captures retain their original runtime identity. All further performance work moves to the post-feature W8 effort below; SQLite adoption and affected reruns continue when suitable official versions become available. These accepted follow-ups carry forward without being declared complete. W3 is the next implementation wave.

Required work:

- implement SQLite provider async paths and document driver-level synchronous behavior or cancellation limits explicitly
- implement MySQL/MariaDB native async paths through the shared provider
- cover reader lifetime, command cancellation, mutations, lazy transaction initialization through the first sync/async operation, commit/rollback, and disposal
- preserve cache publication and invalidation boundaries
- classify provider-specific cancellation/timeout/uncertain outcomes

Exit gate:

- representative provider compliance cases prove sync/async parity
- cancellation tests cover pre-dispatch, in-flight, and cleanup behavior
- server-backed targets have the same semantic assertions, with explicit provider exceptions only where unavoidable

### W3: Public Async Surface

Execution record: [W3 Public Async Surface](W3%20Public%20Async%20Surface.md). On 2026-09-28 the user authorized one draft PR against `v0.10` with incremental commits/pushes and explicitly retained runtime schema validation in W5. Inventory A05-A07 and their supporting validation types/behavior remain W5; B16 remains W4/W5 integration evidence.

**Closed, 2026-09-29:** the [W3 closeout](W3%20Closeout.md) records reviewer acceptance, all review findings resolved through `2988aeac`, and the user's authorization to merge PR #230. All 4,971 Release quick-plan tests and twelve required CI checks pass; .NET 8/9/10 Release builds have zero warnings/errors. W4 is the next implementation wave. Runtime validation remains W5; performance and final release evidence retain their W8/W9 gates.

Required work:

- expose the audited async query, relation, mutation, transaction, lower-level, probe, metadata, and provisioning operations; runtime schema validation remains W5
- add XML/API documentation and focused examples
- validate overload consistency, optional final `CancellationToken` parameters, generated `<PropertyName>Async` methods, and synchronous transaction construction against the API decision record
- run ApiCompat and review every public addition or change
- prove synchronous API behavior remains intact

Exit gate:

- the surface is coherent across supported operation families
- unsupported async shapes fail explicitly
- no new hidden property I/O or ambient transaction behavior entered the API; existing sync navigation behavior remains compatible

### W4: DI, Hosting, And Unit Of Work

**Implementation checkpoint, 2026-10-12:** the [W4 execution record](W4%20DI%20Hosting%20and%20Unit%20of%20Work.md#w46-package-contract-and-documentation-handoff) records completed implementation and functional/package/documentation gates in PR #251. Review acceptance, final PR checks and merge remain separate. The implemented disposable singleton/scoped keyed-plus-default restriction follows the alias proof; the compiled signatures and capability boundaries are recorded in the handoff.

**Review amendment, 2026-10-12:** the current work and exit gates below incorporate H10-3's explicit rollback intent and optional results, superseding mandatory result handling in the earlier checkpoint. The accepted [rollback-request admission contract](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#rollback-request-admission) is synchronous, accepts during active work, and throws on invalid lifetime. All four PR #250 findings and the additional lifecycle clarification have recorded dispositions; existing runtime safety rules and implementation proof gates remain required.

**Design checkpoint, 2026-10-05:** [H10-1](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#h10-1-integration-in-existing-packages) through [H10-10](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#h10-10-existing-instance-ownership-handoff) cover the broad W4 design: existing-package integration, singleton read infrastructure, explicit composable units of work and native results, same-model keyed registrations, ownership/shutdown, nullable/no-value results, generated services, session/owner/factory contracts, typed registration/options precedence, and explicit existing-instance ownership handoff. H10-9 narrows factories to always-container-owned results; borrowed databases use instance registration. H10-10 settles explicit transfer on successful first activation: application ownership before handoff, including never-resolved registrations and activation failure, and container ownership afterward. No further broad architecture discussion is required before preparing implementation. Public overload/annotation/spelling work and activation/disposal, generator, runtime, and dependency evidence remain implementation gates. Basic keyed registration and service generation/result handling belong to W4; live reconfiguration, distributed transactions, native C# union activation, and broader ThrowAway replacement remain outside the slice. This does not start implementation or close W4.

Required work:

- implement H10-1's existing-package integration boundary and verify the required Microsoft.Extensions dependency graph
- before dependent registration/generator wiring, complete [H10-5's alias registration proof](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#alias-registration-proof) with consumer-shaped fixtures against supported container APIs; record the mechanism and supported combinations, explicitly amending/restricting any unachievable identity/ownership/lifetime promise
- implement generated-database/provider registration with H10-2 singleton identity and no per-scope read-root construction
- implement H10-4's model/key registration identity, same-model multi-provider/multi-server selection, coherent keyed services, explicit default aliases, and duplicate/missing-target diagnostics
- capture and validate configuration on first resolution without provider creation during registration/container construction or live reconfiguration afterward; preserve programmatic registration without required logging/configuration services
- implement H10-9's typed per-registration options, defaults/binding/code precedence, ordered code callbacks, explicit literal/name connection-source replacement, and ambiguity diagnostics
- expose read access and explicit unit-of-work factory contracts
- apply [H10-8](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#h10-8-session-owner-and-factory-contracts), accepted 2026-10-05: separate participant contract, owner inheritance on the existing transaction where practical, synchronous logical creation and owned execution helpers, session-aware model helpers, and distinct business/operational diagnostics
- complete H10-8's [generated helper source compatibility gate](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#generated-helper-source-compatibility) before freezing the overload strategy; concrete typed-transaction forwarding overloads are a candidate pending full consumer compilation, not an accepted implementation requirement
- implement H10-8's [participant prepared-execution route](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#prepared-execution-through-participants) for scalar/row and sequence results in sync/async forms without exposing raw provider/completion access; keep member placement/signatures open until source-compatibility and runtime verification passes
- implement H10-3's [explicit rollback intent](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#explicit-rollback-intent-and-optional-results), amended 2026-10-12: general owning helpers and generated owner/participant entry points support ordinary/custom/native/no-value returns, with explicit requests as the sole application veto and existing integrity/cancellation/recovery guards preserved
- implement synchronous rollback-request admission coordinated with new-execution and completion admission: normal return guarantees the veto, active commands/readers may continue, new execution is rejected, repeated requests preserve the first reason, and invalid lifetimes throw; retain owner-only recovery and unfinished-callback handling
- apply [H10-6](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#h10-6-nullable-and-no-value-results), amended 2026-10-12, to optional nullable/no-value result conveniences and guarded invalid-default inspection without transaction-state effects; keep result-aware completion an explicit opt-in and retain non-null rollback reasons
- implement [H10-7](../../architecture/Dependency%20Injection%20and%20Hosting%20Integration.md#h10-7-generated-service-authoring-and-wiring), accepted 2026-10-05: explicit constructor factory, private business body, matching sync/async wrappers, keyed/default service activation, and explicit application-service lifetimes; participants use the supplied session's database/provider identity
- implement H10-5/H10-9's always-owned factories and borrowed instances by default, with H10-10 explicit transfer on successful first activation; preserve application ownership until handoff and one container owner across aliases afterward, retaining existing synchronous/asynchronous root cleanup contracts
- integrate logging and options validation
- test scopes, concurrent requests, nested service participation, cancellation, terminal failures, and shutdown
- document ownership without implying EF `DbContext` semantics

Exit gate:

- ASP.NET Core and Generic Host consumer fixtures resolve and dispose services correctly
- keyed and default resolutions share the intended registration's existing service graph, with separate caches/settings across registrations and one disposal owner per graph
- constructed/factory-created databases are container-owned; supplied instances remain application-owned unless explicitly transferred; shutdown evidence covers operation-before-root ordering and preserved cleanup failures
- disposal invocation counts and underlying cleanup are asserted separately: owned DataLinq roots retain once-only resource cleanup, borrowed instances receive zero container disposal calls and remain usable through every alias, and generated disposable services receive one appropriate cleanup invocation per owned activation during successful shutdown
- alias evidence covers concrete/base/keyed/default resolution orders, repeated resolutions and independent scopes, all supported service lifetimes, and `IDisposable`/`IAsyncDisposable`/dual-interface services under both shutdown modes; independent transient resolutions stay distinct, and alias forwarding does not duplicate activation or disposal
- constructor injection and dynamic lookup distinguish same-model provider/server targets; settings remain fixed after first resolution, with duplicate/missing-target failures and no implicit default selection
- bound provider settings and explicit overrides obey H10-9 precedence and remain isolated by registration; explicit connection-source replacement removes the bound alternative, effective ambiguity fails, and supplied instances retain their existing settings
- H10-10 instance transfer occurs on successful first activation; never-resolved shutdown and failure before handoff leave application ownership intact, later failure leaves container ownership intact, and factories expose no borrowed-result mode
- transaction state cannot leak across scopes
- unit-of-work failure semantics match the existing SQL mutable lifecycle
- full H10-8 interface and generated helper binding preserves transaction return values/constraints and borrowed rights; typed original rollback reasons and existing post-cleanup failure snapshots remain available
- unchanged baseline consumers compile for sync/async `Insert`/`Update`/`Save` alongside new session consumers across supported targets/configurations, covering static transaction/session types, applicable immutable/mutable and delegate forms, named arguments, and cancellation tokens; verify selected return types and owning/participating behavior alongside API/binary compatibility checks
- participant prepared execution retains the supplied target/transaction even when the standalone factory selects another registration; all four result/execution shapes preserve capture, cancellation, active-reader/veto/deferred-lifetime rules and existing Memory/fake capability limits, with unchanged source-taking consumers compiling alongside new participant consumers
- generated and handwritten nested services preserve explicit vetoes even when markers are ignored/mapped, but do not infer rollback from failure/default return values; caught child/inspection exceptions can leave prior writes committable when no request or runtime integrity restriction blocks commit
- deterministic runtime/provider fixtures prove both rollback-request/commit orderings, request/new-execution ordering, first-reason publication, active-command/reader continuation, unused-enumerator rejection after a veto, and exceptions after completion admission/helper closure; no late accepted veto, provider interruption, or weakened unfinished-callback recovery
- general owners throw after veto-driven rollback/cleanup; explicitly selected result-aware conveniences return valid rollback outcomes only after an actual request, confirmed rollback/no started work, and successful cleanup; escaping exceptions retain existing operational recovery and failure reporting
- optional native `TryUnwrap` accepts null successes, reports valid rollback cases, and throws for uninitialized results without persistent poisoning; ordinary/custom/no-value returns need no native wrapper, and null rollback reasons are rejected
- primary/traditional-constructor generated services support direct construction and all three chosen lifetimes; keyed/default activation preserves identity, tokens are forwarded, participating wrappers preserve explicit vetoes without interpreting returned cases, and invalid authoring shapes produce compiler diagnostics

### W5: Startup Schema Validation

**Implementation handoff, 2026-11-01:** [W5 Startup Schema Validation](W5%20Startup%20Schema%20Validation.md#consolidated-w5-candidate-and-review-handoff-2026-11-01) reconciles W5.0–W5.7 in one PR (#254). Clean candidate `0.10.0-w5.9479fe97` passes 9,532 full-plan and 5,437 quick-plan cases, actual .NET 8/9/10 packed/published consumers and native server case-mode checks with explicit mode-2 unavailability. [Compiled contracts and exact receipts](../../../../test-infra/api-compatibility/w5/README.md) reconcile A05–A07/B16, unchanged W3 API findings and the raw failed platform token gate. All eight platform smoke executions pass; friend-metadata false positives and SQLite varargs warnings remain explicit release-review obligations. Reviewer acceptance and merge remain open, and W8/W9 acceptance is not claimed.

Required work:

- expose the structured runtime validation service
- integrate fail-startup/warning-only/disabled host policies with D04's sequential collection and public outcomes
- propagate cancellation and timeout through provider metadata reads
- implement D05's accepted exception/diagnostic contract: actual messages without sanitization, concise logs, full in-process context, normal exception chaining and preserved cancellation
- verify direct and hosted validation in a published app without `datalinq.json`, companion config or model source files; use compiled provider metadata and runtime options, and ignore unrelated tooling configuration
- test multiple targets, deterministic ordering, partial failures, and host-startup behavior
- retain H10-4's model/key target identity and reuse existing registrations without duplicate provider construction or validation through default aliases

Exit gate:

- startup validation proves no hidden database access when disabled
- fail-startup and warning-only policies consume one semantic result
- no migration or repair path exists in the host adapter

### W6: Testing Support

**Scope accepted on 2026-11-14.** The public package and namespace are `DataLinq.Testing`. W6 uses existing session mutations for all seeding and introduces zero public mock types. The earlier row/graph builders, typed handles and automatic FK propagation are deferred. [W6 contract](W6%20Testing%20Support.md)

#### W6A: SQLite fixture and transactional seeding

- Rename the internal harness to `DataLinq.TestInfrastructure` and update its consumers. Add the new public project, package inventory and API documentation.
- Create an isolated SQLite-in-memory schema with enforced FKs and deterministic resource cleanup.
- Provide sync and async seed callbacks, with void and result-returning forms. Test a single insert, dependent inserts using returned keys, cancellation and rollback on failure.

#### W6B: Application workflows and DI replacement

- Give a handler the real W4 factory directly or replace its configured database in a test host. Exercise successful writes and a constraint failure that rolls back an earlier write.
- Route the target model/key, default alias and generated services to the borrowed fixture. Validate its initialized schema when W5 validation is enabled.
- Verify persisted state independently of the fixture cache. Cover host/fixture lifetimes and external .NET 10 and 11 consumers. Keep provider-specific and existing Memory regression evidence in their respective suites.

### W7: Source Alias Correctness

W7 may proceed independently after W0. The [W7 implementation plan](W7%20Source%20Alias%20Correctness.md) records the agreed property and tooling scope, implementation sequence and acceptance tests.

Required work:

- semantic type-symbol resolution
- stable emitted type identity
- alias-aware nullability/value classification
- focused syntax-only diagnostics
- incremental dependency invalidation
- generator approval/runtime coverage for aliases and neighboring type forms

Exit gate: all acceptance criteria in [issue #93](https://github.com/bazer/DataLinq/issues/93) are covered without unrelated generator redesign.

### Runtime and dependency upgrade before W8

[#269](https://github.com/bazer/DataLinq/issues/269) changes the release targets before [#106](https://github.com/bazer/DataLinq/issues/106) collects integrated evidence. Build with SDK 11 and C# 14. Keep the tests, comparable benchmarks, trimming and Native AOT hosts on .NET 10. Use .NET 11 for WebAssembly. Rebuild and execute packaged consumers on both runtimes, including an SDK 10 compiler check. Applications upgrading from .NET 8 or 9 must retarget and regenerate their models.

- Ship the generator as a `netstandard2.0` analyzer. Keep Roslyn CSharp 5.0.0 so SDK 10 can load it. Raising the compiler dependency above the host causes CS9057. Tools runs its own source parser in the application and uses Roslyn 5.13.0. The independent analyzer package also uses 5.13.0.
- Match Extensions, SQLite and the EF coexistence fixture to each framework (10.0.16 and 11.0.1). Requiring Extensions 11 on .NET 10 causes NU1605 in applications with direct 10.x references. Both SQLite versions contain the [pool ownership fix](https://github.com/dotnet/efcore/issues/39008). Repeat the [W0-F1 checks](SQLite%20Pool%20Ownership%20Investigation.md#remaining-integration-work) before closeout.
- Verify MySqlConnector 3 on both server families, including GUID storage, connection reuse and telemetry. Exercise all four command-line tools after the System.CommandLine 3 update.
- Use TUnit 1.75.0. With an empty provider method source, 1.76.0 and 1.96.0 invoked a test with no arguments. The latter failed six server-only tests in the SQLite plan. Skipping empty sources would violate the zero-skip shard policy.
- Keep the 0.9.2 baseline lock unchanged. Review PKV006 for each retired framework in each of the five existing libraries, the two obsolete cross-framework lock-field dispositions and the existing relation API breaks. Compare both CLI builds with the published .NET 10 assembly. Review the two new Testing surfaces.
- Run the full provider, platform and performance checks at W8. Retain the SQLite WASM0001 warnings and investigate the Memory scanner’s existing friend-assembly matches against the new artifacts. Repeat the required checks for the exact W9 candidate.

### Correctness fixes before W8

Start from the SDK 11 upgrade in [PR #276](https://github.com/bazer/DataLinq/pull/276). Keep a separate PR for each issue. Decimal generation and metrics can proceed independently of the shared file reader.

1. **Model generation** owns [#258](https://github.com/bazer/DataLinq/issues/258). Encode decimal defaults exactly in legal C# attribute arguments. Keep decimal values typed through model regeneration, compiled metadata, mutable initialization and SQL.
2. **CLI model reading** owns [#270](https://github.com/bazer/DataLinq/issues/270). Resolve type constants with a bounded source context shared by the next two fixes. Keep additional source files outside model discovery and write targets. Preserve safe expressions separately from the values used for SQL, creation, validation and diff. Do not execute consumer code or require a project build.
3. **Generator and file reader** own [#271](https://github.com/bazer/DataLinq/issues/271) and [#272](https://github.com/bazer/DataLinq/issues/272). Bind ordinary defaults in their original scope, select external enums by C# identity and evaluate their member values within the supported metadata range. Keep W7 alias protections. A missing or ambiguous binding must never turn expression text or an unrelated enum into a database value.
4. **Runtime diagnostics** owns [#275](https://github.com/bazer/DataLinq/issues/275). Bound retained metrics across synchronous and asynchronous disposal, including W6 fixtures. Specify snapshot and reset behavior for live and retired providers before comparing telemetry in W8.

Before W8, resolve all P1, P2 and P3 review findings and repeat review on each revised change. Attach [focused evidence](Release%20Evidence%20and%20Closeout%20Implementation%20Plan.md#correctness-fixes-before-w8) to the corresponding PR. W8 checks the combined changes and W9 repeats the checks on the frozen candidate under [#106](https://github.com/bazer/DataLinq/issues/106).

### W8: Provisional Integration Evidence

**Performance scheduling, accepted by the user on 2026-09-28:** after all 0.10 features are implemented, perform one focused effort to investigate and optimize performance, then make the explicit acceptance decision. Further per-wave performance work, including W2's remaining allocation/latency investigation, is deferred to this phase. Preserve the existing W0/W1/W2 baselines, profiles, warnings and timing uncertainty. Optimize against attributed costs without weakening correctness, complete affected verification after changes, and only then freeze the W9 candidate. Existing functional/telemetry correctness and required CI checks continue during feature development.

Required work:

- full quick and provider matrices
- API/package/consumer-smoke checks
- affected compatibility and browser graphs
- focused post-feature performance investigation, justified optimization, benchmark comparison and explicit performance/telemetry disposition
- DocFX and link validation
- public documentation draft based on implemented behavior only

Exit gate:

- no incomplete or nonzero command is reported as verified
- every warning/finding is owned and dispositioned
- release scope has not expanded

### W9: Frozen-Candidate Closeout

Required work:

- freeze commit and exact candidate version
- pack without publishing
- rerun the complete evidence graph from that exact candidate
- produce one manifest with artifact identities and an explicit go/no-go decision
- update release notes and public claims only from frozen evidence

Exit gate: all requirements in the [release evidence plan](Release%20Evidence%20and%20Closeout%20Implementation%20Plan.md) pass and publication remains a separate maintainer action.

## Safe Parallel Lanes

- W7 can run beside W1-W6 after W0.
- W6A consumes the established SQLite/W4 runtime; fixture tooling must not invent a second query or transaction engine.
- H10 integration scaffolding may begin during W3, but public lifetimes cannot freeze until W3 contracts are stable; H10-1 places it in existing packages.
- Release tooling can add new suite/package registrations incrementally, but final evidence waits for W8/W9.
- Documentation plans and examples may be drafted early; shipped-behavior wording waits for W9.

## Merge Rules

The accepted [branch, PR and benchmark workflow](Branch%20PR%20and%20Benchmark%20Workflow.md) defines `v0.10` integration, feature PRs, stable fixes, CI/protection, release promotion and the rolling website development benchmark series.

1. Each change names its owning workstream and gate.
2. Shared contract changes include focused tests in the same change.
3. Provider changes preserve the other providers or land behind an internal unused seam until parity is ready.
4. Public API additions require XML docs, ApiCompat review, and at least one consumer-shaped test.
5. New packages enter central versions, pack tooling, inspection, consumer smoke, and compatibility inventories together.
6. W6 testing helpers consume production metadata/SQLite/unit-of-work contracts rather than copying semantics; new Memory integration is deferred.
7. Public docs do not describe a workstream as shipped until W9 evidence is green.
8. No commit may quietly add an explicitly excluded feature because a nearby abstraction makes it convenient.

## Stop Rules

Stop and revise the roadmap before continuing if:

- native provider async requires a public breaking redesign not covered by the accepted contract
- cancellation can leave cache or mutable-instance state with an unclassifiable outcome
- the unit-of-work lifetime cannot be expressed without implicit ambient state
- startup validation needs a competing schema model
- testing support needs to fork Memory or provider execution semantics
- source alias support requires a broad generator architecture rewrite
- a proposed performance optimization introduces retention, pooling, or cache policy not justified by measured evidence
- any explicitly excluded 0.10 item becomes a practical dependency

Finishing early is not a scope-expansion event.

## Definition Of Ready To Start Implementation

- W0 commands and artifact locations are agreed
- D10-1 through D10-6 have named owners
- the initial public async surface audit is complete
- package ownership and unit-of-work lifetime questions are explicit
- the required testing subset is accepted
- issue #93 remains independently scoped
- the release evidence plan can record every workstream

## Links

- [DataLinq 0.10 Implementation Roadmap](README.md)
- [0.10 Async Public API Decisions](Async%20Public%20API%20Decisions.md)
- [0.10 Release Evidence and Closeout Implementation Plan](Release%20Evidence%20and%20Closeout%20Implementation%20Plan.md)
- [Development Roadmap](../../Roadmap.md)
