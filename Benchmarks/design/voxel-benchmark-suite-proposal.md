# Voxel benchmark suite proposal

Date: 2026-09-09. Status: broader design proposal. An initial implementation now
exists; see the [runner README](../README.md) for implemented coverage, actual
commands, validation, and remaining limitations. Commands below remain proposals.

Build the baseline before changing [voxel storage](voxel-storage-abstraction-proposal.md).
Use one dedicated benchmark scene with parameterized deterministic cases, a
graphics-enabled standalone player, and machine-readable results. Keep the
existing small tests for correctness and isolated receive measurements.

## Existing pieces to reuse

| Existing source | Reuse | Limit |
|---|---|---|
| [TestWorld](../../../Caelix-family/Caelix/Runtime/TestWorld.cs) | Moving-plane corruption workload | Uses `Update` and `Time.frameCount`; no bounded run or metrics export |
| [ClientReceivePerformanceTests](../../../Caelix-family/Caelix/Tests/Editor/ClientReceivePerformanceTests.cs) | Receive microbenchmark and warm-up pattern | Explicit opt-in; excludes send, server simulation, and rendering |
| [ReplicationTests](../../../Caelix-family/Caelix/Tests/Editor/ReplicationTests.cs) | Sync/delta/reload checks, queue and process-memory reports | Existing scale run does not render the full large world |
| [Invoke-RndValidation.ps1](../../../Caelix-family/Caelix/Documentation~/Invoke-RndValidation.ps1) | Unity CLI invocation and XML/log/JSON collection | Existing lifecycle/scale validation, not the proposed performance suite |
| [CaelixHost](../../../Caelix-family/Caelix/Runtime/Client/CaelixHost.cs) | Timing buckets and integration boundaries | Last-tick sub-buckets cannot represent all ticks in a frame |
| [CaelixWorld](../../../Caelix-family/Caelix/Runtime/Simulation/CaelixWorld.cs) | Stage markers, world timings, overlap propagation statistics | Need per-tick export and coverage counters |
| [Physics slot generation](../../../Caelix-family/Caelix-physics/Caelix.Physics/Runtime/VoxelBodyData.PhysSlots.cs) | Bulk neighborhood workload | Derived-data preparation must be included in relevant timings |
| [WireWorld](../../Assets/Scripts/Dynamics/WireWorld.cs) | Real alien-aware automata | Needs a gameplay block-ID configuration |
| [HorizonShowcaseWorld](../../Assets/Scripts/HorizonShowcaseWorld.cs) | Optional deterministic large-world generation | HUD timing is not an exported end-to-end benchmark |

Current CorruptionTick toggles a 128-by-128 plane in every sector each rendered
frame. Preserve that behavior as one case, but index the plane by benchmark tick
and use fixed logical bounds when comparing different storage layouts.

## Preflight that makes the baseline meaningful

Current source inspection found:

```text
Unity project:  F:/RP_Games/Titania
Editor:        6000.5.6f1
Dependencies:  sibling Caelix, Caelix-Core, Caelix-physics checkouts
BlockEncoding: CAELIX_PACKED_SCENE_COLOR defined in source
Shader config: matching packed define enabled
Automata:      CaelixWorld bypasses AutomataStage when packed mode is enabled
TitaniaCore:   WireWorld registered; PlantWorld/FernWorld registrations commented
```

An alien-automata case must fail preflight if hooks do not execute. The complete
baseline requires a normal block-ID source/build configuration with matching
shader/material definitions. A build-profile flag alone cannot undo an in-file
`#define`. Selecting that configuration is explicit implementation work; this
proposal does not change the current experiment or disable its defines.

Record resolved package paths and source fingerprints, including dirty tracked
and relevant untracked source files. Commit IDs alone cannot identify this
working tree. Verify that the intended hooks are actually registered, renderer
is supported/enabled, and the expected physics/alien capabilities are active.

Do not create or switch to another checkout implicitly. A player can use the
existing project once the intended source configuration is selected. Dedicated
benchmark scene/build selection must not depend on the user's open scene.

## Cases

| Case | Deterministic stimulus | Required correctness evidence |
|---|---|---|
| `join` | Build server fixture, then attach a fresh empty LocalChannel client | Logical replicated-slot equality; expected render content becomes ready |
| `corruption` | Toggle a moving plane by tick index; fixed camera | Expected edited values, replica convergence, refreshed surface/physics data |
| `physics-contact` | Carve/restore a support region beneath known dynamic bodies | Contacts/support response changes; finite transforms; no missed occupied support |
| `alien-wire` | Pulse crosses between distinct voxel entities, with local boundary controls | Expected target state at specified ticks, metadata source correctness, actual alien overlap/marking |
| `mixed` | Bounded corruption plus contacts and alien pulses | Same component checks under combined load; workload counts remain nonzero |

Add these diagnostic cases after the first complete baseline:

| Case/variant | What it isolates |
|---|---|
| Material-only edits | Upload cost with unchanged occupancy/bounds |
| Motion-only entities | Pose/instance updates and alien influence without voxel edits |
| Slot sparsity | Same Block content; metadata in 0%, 1%, 10%, 100% of logical bricks |
| Allocation churn | Repeated creation/clearing and metadata allocation, separately from steady state |
| Small entities / sparse spread / dense cluster | Scheduling, per-entity overhead, and index behavior at equal voxel-work budgets |
| `io-roundtrip` | Save/load logical equality, bytes, compression and decode time |
| Slow receiver / queued deltas | Bounded backlog, peak payload, convergence after controlled delays |
| Reload/reconnect soak | Lifecycle correctness and retained-memory trend across repetitions |

Publish occupied voxel count, allocated brick count, field-bearing brick counts,
changed voxel/brick counts, active bodies, contacts, and alien interactions.
These describe the actual workload, rather than merely requested fixture size.

Do not treat a stationary showcase, queue-empty condition, or nonzero FPS as
proof that dynamic rendering, collision, and alien propagation ran.

## Corruption and alien fixtures

```csharp
// Pseudocode: fixed world-space workload in entity-local base-voxel coordinates.
// Tiles are workload coordinates, not storage sectors.
ApplyCorruption(tick)
{
    foreach (origin in Fixed128VoxelTiles)
    {
        y = tick % 128;
        foreach (x, z in Plane128x128)
            QueueOrApplyAtPreTick(origin + (x, y, z), ToggleOccupied);
    }
}

// Two sweeps restore the starting occupancy: 256 ticks per full cycle.
// Use whole-cycle windows for steady-state comparisons.
```

Provide sparse and dense edit budgets, and distinguish attempted writes from
actual value changes. Do not move the workload with render frame rate. Initial
fixture generation, allocations during warm-up, and measured allocation churn
are separate phases.

```text
Alien positive: entity A pulse -> adjacent entity B wire -> expected receiver.
Local control:  same signal path entirely within one entity.
Negative:       separate B beyond adjacency -> no transferred pulse.
Motion:         prescribed poses bring A/B into and out of interaction.
Priority:       local occupied voxel masks an overlapping alien voxel.
Metadata:       selected Block and Meta come from the same source voxel.
```

Include brick/sector boundaries, negative coordinates, and a deterministic
rotated-entity fixture. Compute expected tick traces from a small scalar oracle
or checked fixture, independently of the candidate storage. Limit the initial
oracle to known wire states/neighbor rules. Use scripted pose cases for exact
signal checks; separate free-body physics cases use stated numeric tolerances.

## Run state machine

```csharp
RunCase(config)
{
    ValidateEnvironmentAndCapabilities();
    BuildFixture(config.seed);         // Setup timed separately.
    VerifyInitialFixture();

    if (config.case == Join)
        MeasureFreshClientJoin();      // Do not warm away initial replication.
    else
    {
        WarmUp(config.warmupTicks);    // JIT/shaders/caches; declare reset policy.
        BeginMeasuredWindow();
        for (tick = 0; tick < config.measuredTicks; ++tick)
        {
            ApplyStimulusAtPreTick(tick);
            AdvanceExactlyOneSimulationTick(config.dt);
            RecordTickMetrics();
            PumpClientAndRenderFrame();
            RecordFrameMetricsAndRevisions();
        }
    }

    DrainOutstandingFramesAndGpuTimingSamples();
    VerifyExpectedStateOutsideTimedWindow();
    WriteSummaryAndStatus();
    DisposeFixtureAndRecordRemainingResources();
}
```

The runner must own stepping in this dedicated mode. Ordinary `FixedUpdate` must
not add extra simulation ticks. Reuse engine phase boundaries; do not depend on
unspecified MonoBehaviour ordering. `CaelixHost.Step` currently bypasses its
`RunServerTick` timing accumulation, so a manual driver needs direct per-tick
instrumentation rather than blindly exporting Host HUD values.

First use one tick per rendered frame to compare equal work. Later add a separate
real-time cadence profile with the normal fixed-step accumulator and queueing.
Report those as different workloads.

Proposed starting presets, adjustable after smoke validation:

- Smoke: small fixtures, short bounded windows, one repetition; correctness and
  instrumentation checks, no performance ranking.
- Standard corruption: 256 warm-up ticks, 512 measured ticks, five repetitions.
- Other standard cases: explicit warm-up and measurement lengths in each case
  config; report first-use behavior separately from warmed throughput.
- Join: warm engine code/shaders using a disposable fixture, then time fresh
  clients against the fixed server snapshot. Also offer separately labeled cold
  process runs; do not claim to flush OS/driver caches.

Use the same warm-up history and reset policy on both candidates. Report the
post-warm-up allocation state; do not conceal allocator growth by resetting one
candidate differently. Join, shader startup, and steady-state timings are separate.

## Join milestones and correctness

```text
server fixture ready (generation excluded from join)
  -> client attached: start join timer
  -> snapshot built and queued
  -> complete snapshot applied: dataReady
  -> expected render groups submitted: renderSubmitted
  -> frame using that revision completes on GPU: renderComplete
```

Freeze the join source revision for the baseline case. Identify completion with
expected entity/content revision and snapshot completion telemetry, not merely an
empty transport queue. Validate content after recording the timing; an incorrect
result invalidates the sample. Record validation duration separately.

GPU completion/fence observation is not physical display presentation. Document
polling granularity and timestamp origin. First submitted content is not proof
that every expected brick was rendered. Add deterministic material/object-ID or
ray-hit probes outside the timed window to detect stale/missing render content;
stochastic beauty screenshots are diagnostic attachments rather than exact hashes.

Compare logical entity/slot values in canonical coordinate order, omitting
default-only storage records as appropriate. Physical allocation/ID order may
differ between backends. Keep allocation statistics as performance diagnostics.
Small fixtures get exhaustive checks; large cases use complete canonical hashes
plus targeted mismatch/probe diagnostics. Physics checks use declared tolerances.

LocalChannel is a local join benchmark. A multi-process/network transport case
would be additional coverage; this suite does not establish remote readiness.

## Metrics and instrumentation

| Category | Measurements |
|---|---|
| End-to-end | Join milestones; tick wall time; frame CPU/GPU time; edit-to-replica/render latency by revision |
| Simulation | Work collection; snapshot prepare/commit; each automaton; local propagation; occupancy; physics preparation/step; alien query/merge |
| Replication | Snapshot/delta construction, bytes sent/applied, receive decode/apply time, current/peak queued payload |
| Rendering | CPU emit/prepare/upload/AS submission; changed/uploaded bricks and bytes; instance count; allocated GPU buffer bytes |
| Memory | Tracked store payload/index/aux/pending capacities; Unity allocated/reserved; managed allocations; process private/working-set samples |
| Activity | Actual voxel changes; required/processed bricks; per-hook invocation counts; bodies/contacts; alien sources/targets/marked bricks |

Export direct stage wall times after required completion boundaries. Scheduling
time alone excludes job execution. ProfilerRecorder counters help attribution,
but overlapping worker marker durations are not additive wall time. Discover
counter availability and units in the actual player configuration.

Existing `HostTimingStats.ServerMilliseconds` aggregates ticks since the last
frame, while its simulation sub-buckets describe the last tick. Export separate
tick and frame rows instead of summing those fields as if they share an interval.

FrameTimingManager reports delayed frame data. Preserve frame IDs/timestamps and
drain the timing tail before closing a case. Unsupported GPU metrics are `null`
with a reason, never zero. GPU frame time is not a measurement of BLAS-build time;
CPU AS submission is not GPU execution. Per-pass GPU timing needs additional
supported instrumentation/captures and should be labeled unavailable until then.

Allocated buffer bytes are not total driver VRAM. Queue bytes exclude object
overhead. Sampled private-memory peaks are lower bounds on instantaneous peaks.
Record reserved versus used bytes and the process-memory sampling interval.

Capture lightweight counters during measurement; avoid Deep Profile, per-voxel
logs, or screenshots in timed windows. Buffer sample output and report collection
overhead. Use the same instrumentation on both candidates.

## Automation and artifacts

Proposed file ownership; only these two proposal documents exist from this task:

```text
Titania/Assets/Benchmarks/
  VoxelBenchmark.unity              dedicated procedural fixture scene
  Runtime/VoxelBenchmarkRunner.cs   run state machine and case adapters
  Runtime/VoxelBenchmarkMetrics.cs  frame/tick records and activity checks
  Editor/VoxelBenchmarkBuild.cs     explicit scene and build configuration

Caelix-family/Benchmarks/
  cases/standard.json              versioned workload/quality settings
  Invoke-VoxelBenchmark.ps1        build/run/wait/timeout/result collection
  Compare-VoxelBenchmarks.ps1      same-config baseline comparison
  runs/<run-id>/
    manifest.json                 sources, config, build, machine, capabilities
    status.json                   atomic progress snapshot/heartbeat
    events.jsonl                  setup/join/phase/lifecycle milestones
    ticks.jsonl                   one row per simulation tick
    frames.jsonl                  one row per render frame, tick range attached
    summary.json                  distributions, checks, final result
    Player.log
    evidence/                     optional frame probes/captures
```

Runtime fixtures live in Titania so its actual automata and rendering setup are
available. Reusable counters belong in the engine package that owns the stage.
Use the existing test assemblies for small correctness cases. Unity generates
scene/meta assets through supported Editor workflows; do not hand-author metas.

```json
{
  "schemaVersion": 1,
  "runId": "example-only",
  "case": "alien-wire",
  "phase": "measure",
  "completedTicks": 128,
  "targetTicks": 512,
  "heartbeatUtc": "<timestamp>",
  "status": "running",
  "outputDirectory": "<absolute path>"
}
```

The final summary records `passed`, `failed`, `unsupported`, `cancelled`, or
`timed_out`, correctness results, actual workload counts, metric sample counts,
median/p95/p99, and per-repetition statistics. GPU absence must not silently turn
the full graphics suite into a passing CPU-only run. Allow explicit CPU profiles.

Required provenance includes all four repository revisions and source hashes,
resolved packages, case/config hash, seed, fixture hash, Unity/Burst versions,
build mode/defines, job-worker count, CPU/GPU/driver, OS, renderer, resolution,
render scale, ray samples, denoiser/history policy, graphics API, VSync and frame
cap, fixed timestep, warm-up/reset policy, and enabled hook names.

The runner prints the output directory immediately, owns only its launched
process, updates a heartbeat, enforces time/memory limits from the case config,
and preserves partial logs on failure. Cooperative cancellation finishes a
sample boundary when possible. Hard timeout terminates only the owned player.
No manual console entry, WASD input, or screenshot interpretation is required to
know whether the run completed and whether the workload executed.

### Intended one-command interface (not implemented)

```powershell
# Proposed wrapper: NOT runnable until the suite is implemented.
& 'F:\RP_Games\Caelix-family\Benchmarks\Invoke-VoxelBenchmark.ps1' `
    -ProjectPath 'F:\RP_Games\Titania' `
    -Preset Standard -Cases Join,Corruption,PhysicsContact,AlienWire,Mixed `
    -OutputRoot 'F:\RP_Games\Caelix-family\Benchmarks\runs'
```

The wrapper builds once and runs cases/repetitions in controlled player sessions.
Graphics measurements require the graphics-enabled player, not `-nographics`.
Prevent display/background throttling and record window/display policy. Run
lightweight CPU tests separately. Do not launch a second Editor on a project
already open; use supported connected-Editor build tools or explicitly arrange
the project lifecycle. Do not stop the user's Editor implicitly.

CLI discovery verified during this documentation task:

```powershell
unity.exe help build
unity.exe help test
```

The installed CLI supports `build --target --execute-method --output-path` and
`test --mode --filter --output --timeout`. The proposed build method still needs
implementation. Existing validation can already use
[Invoke-RndValidation.ps1](../../../Caelix-family/Caelix/Documentation~/Invoke-RndValidation.ps1), with
explicit project/editor/output arguments; inspect its current suite coverage
before interpreting the results. Read the
[Titania CLI manual](../../.agents/unity-cli-project.md) before execution.

## First implementation milestone

1. Select and fingerprint the gameplay block-ID baseline; confirm WireWorld runs.
2. Add dedicated scene, runner state machine, bounded stepping, JSON export, and
   capability checks using the existing storage implementation.
3. Implement join, tick-driven corruption, contact, and alien-wire cases with
   small independent correctness checks. Then add the combined case.
4. Build a graphics-enabled standalone player; validate metric units and timing
   boundaries, including delayed GPU samples. Preserve an immutable baseline run.
5. Add sparse-metadata and layout-distribution variants before changing storage.
6. Compare the storage adapter alone first, then pooled slots and batch changes
   separately. Require equal logical work and successful correctness checks.

Compare repeated runs on the same hardware/settings. Report per-run dispersion;
do not pool every frame into a misleading single confidence estimate. Alternate
baseline/candidate order where practical. Do not impose arbitrary regression
thresholds before baseline noise and measurement overhead are known.

## Verification and references

This proposal is based on current source inspection and CLI help, not a Unity
compile, test, player launch, or benchmark result. No benchmark scene, runner,
build configuration, or runtime instrumentation was changed in this task.

- [ProfilerRecorder API](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Unity.Profiling.ProfilerRecorder.html)
- [Frame timing and delayed results](https://unity.com/blog/engine-platform/detecting-performance-bottlenecks-with-unity-frame-timing-manager)
- [Historical local Host validation](../../../Caelix-family/Caelix/Documentation~/archive/validation/RND_VALIDATION.md): useful prior procedure, not a current baseline.
- [Storage proposal](voxel-storage-abstraction-proposal.md)
