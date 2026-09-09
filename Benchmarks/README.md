# Voxel benchmarks

Titania owns these integration workloads because they use its WireWorld and rendering setup.
Caelix owns the reusable `CaelixHost.ManualDrive`, `Step`, `PumpClientFrame`, and channel counters.
The runner consumes the normal server, serialized LocalChannel replica, physics, and ray query renderer.

See [VALIDATION.md](VALIDATION.md) for the first measured coverage and remaining failures.

## Run

From PowerShell, with Unity 6000.5.6f1 installed:

```powershell
& F:/RP_Games/Titania/Benchmarks/Build.ps1
& F:/RP_Games/Titania/Benchmarks/Run.ps1
# Establish a baseline after smoke passes:
& F:/RP_Games/Titania/Benchmarks/Run.ps1 -Profile standard -Repeats 5
# Iterate on a single subsystem:
& F:/RP_Games/Titania/Benchmarks/Run.ps1 -Cases alien-wire,mixed
# Measure uploads with camera rendering disabled:
& F:/RP_Games/Titania/Benchmarks/Run.ps1 -RenderMode upload-only
```

Build copies Assets, Packages, ProjectSettings, and every local package into
`Caelix-family/Benchmarks/workspace`. It synchronizes only those disposable input
directories; Unity's Library is reused between builds. The open Titania project
can remain open. Do not open the disposable project in another Editor while building.
The copy includes current uncommitted work. It selects matching gameplay C# and
shader encoding in the private copies and compiles contact counters into a
Development player. Original encoding and project settings are untouched.

`-EditorPath` and `-Output` override build locations. `Run.ps1` accepts `-Player`,
`-Output`, `-Cases`, `-Repeats`, `-RenderMode`, `-EditMode`, and `-TimeoutSeconds`. Each run uses a fresh process
and output directory. It uses D3D12 at 1280x720, VSync off, 100 simulation ticks per
simulated second, and one explicit tick per player update. A GPU with inline ray
tracing support is required. No `-nographics` path is included.

`full` (the default) submits an explicit URP offscreen camera request at 1280x720
after each renderer update, checks that the voxel trace pass was scheduled, and
saves `initial.png`/`final.png` through GPU readback outside timed CPU buckets.
`upload-only` runs replica preparation, brick uploads, and renderer instance
updates with camera rendering disabled. It excludes render-graph BLAS builds,
tracing, denoising, and presentation. Its manifest and summary explicitly identify
that limit; it cannot pass as full rendering validation.

**Known Unity diagnostic (2026-09-09):** the standalone D3D12 player reports
`There are more uavs (9) than the maximum supported (8)` for `CaelixPathTraceKernel`.
GPU readback from that same run shows rendered voxel geometry. The earlier harness
incorrectly promoted this log message to an exception on the next update. This exact
diagnostic is now counted in `summary.json.uavLimitDiagnostics` and retained in
Player.log without failing the run. Other errors and actual exceptions still fail.
The shader and its output layout have not been changed for this suite.
All five full-render smoke cases subsequently passed. GPU readbacks show the voxel
fixtures, and the corruption case's cleared patches disappear in the final image.

## Cases

Terrain editing has two separately labelled modes:

| Edit mode | Access pattern | Intended use |
|---|---|---|
| `bulk` (default) | Reused sector-handle table; one Burst job per sector | Primary storage/update baseline, similar to existing automata helpers and CorruptionTick |
| `point` | One Burst job; entity-coordinate reads and writes into existing sectors | Coordinate-access benchmark without the managed per-voxel loop |

Both visit the same plane, compare the old value, write only changed voxels, and
use normal dirty marking. Each bulk job owns a distinct sector, so its allocation
and dirty metadata have no concurrent writer. Jobs complete before simulation;
sector handles are borrowed for this fixture's lifetime and never disposed by the
runner. The handle table is reused; initial binding time is reported separately as
`bulkBindingMs`. The edit timer includes scheduling, completion, and result counts;
it measures elapsed time, not summed worker-core CPU consumption. Both paths use
Burst compilation, but this comparison still combines the
effects of sector-local access and parallel execution. Point uses one exclusive
entity writer and completes before simulation. A `BurstDiscard` execution probe
fails the run if point editing falls back to managed execution.

Point reads call `VoxelEntityData.GetBlock`. Its benchmark-local setter mirrors
the existing-sector branch of `SetBlock`, including the per-voxel sector lookup
and normal dirty marking. The public setter's sector-creation branch uses a
managed static ID counter and currently fails Burst compilation (BC1040).
All fixture sectors already exist; a missing sector fails the job. Brick
allocation within those sectors is still exercised. This does not benchmark
creation of sectors or make the general public setter Burst-compatible.

```powershell
& F:/RP_Games/Titania/Benchmarks/Run.ps1 -Profile standard -Cases corruption,mixed -EditMode point -RenderMode upload-only
& F:/RP_Games/Titania/Benchmarks/Run.ps1 -Profile standard -Cases corruption,mixed -EditMode bulk -RenderMode upload-only
```

Compare identical measured edit counts and logical hashes before comparing time.
`manifest.json.editMode` and `summary.json.editMode` identify the path, and
`summary.json.editMs` reports its mean and percentiles. Earlier runs lacking
`editMode` used the original managed point path. Point runs without
`editImplementation` also used that managed loop. New results identify
`burst-point-existing-sector-serial-v1` or `burst-sector-parallel-v1`; do not merge these with the
old point baseline. Actual WireWorld scheduling is unchanged.

| Case | Work |
|---|---|
| `join` | Construct a deterministic fixture, apply its initial local snapshot, then measure the settled world |
| `corruption` | Clear/fill successive horizontal planes, indexed by simulation tick |
| `physics-contact` | Moving body touching a ground slab; reset the contact every 16 ticks and edit its surface |
| `alien-wire` | Actual Titania WireWorld; a target with no local head reads a head from another entity |
| `mixed` | All of the above |

Smoke uses two size-16 patches spaced 128 voxels apart, 16 warm-up ticks, and 64
measured ticks. Standard uses four adjacent size-128 patches, 256 warm-up ticks,
and 512 measured ticks. A corruption cycle is `2 * size` ticks.
Setup and final logical validation are outside the timed CPU buckets. The first
join is separately timed before warm-up, from server Step through client render
submission. It includes that tick's simulation and serialization. It does not
include fixture creation, process startup, GPU completion, or remote latency.

Physics uses zero gravity, one substep, and deterministic pose/velocity resets to
keep contact work present. This is a repeatable contact workload, not a long-term
physics stability test. WireWorld's source is refreshed every tick; the target's
normal head/tail/idle lifecycle is preserved. The two occupied voxels are adjacent
in world space and belong to distinct bodies. Seeing a target head proves an alien
read; nonzero graph marks additionally prove dirty propagation was exercised.

## Results

Generated files live outside Git in `Caelix-family/Benchmarks`:

```text
build/
  TitaniaBenchmark.exe, Build.log, build.json
runs/<timestamp>/
  suite.json
  <case>-<repetition>/
    manifest.json        # hardware, settings, source revisions and dirty file hashes
    status.json          # state and heartbeat (every 16 ticks)
    ticks.jsonl          # timings, workload counts, replication, memory samples
    frames.jsonl         # delayed frame timing samples, when available
    events.jsonl         # initial join result
    summary.json         # pass/fail, p50/p95/p99 CPU timings, coverage and logical hash
    Player.log
    initial.png, final.png  # full mode only, GPU readback outside CPU timings
```

```powershell
$run = 'F:/RP_Games/Caelix-family/Benchmarks/runs/<timestamp>'
Get-Content "$run/suite.json" -Raw | ConvertFrom-Json |
    Select-Object case,repeat,passed,@{n='serverP95Ms';e={$_.summary.serverMs.p95}},
        @{n='renderSubmitP95Ms';e={$_.summary.renderSubmitMs.p95}}
Get-Content "$run/mixed-1/status.json"
```

Exit zero requires the player to finish and `summary.status == passed`. Exceptions,
Unity errors (except the specific UAV diagnostic above), unsupported inline ray tracing, missing work coverage, failed logical
checks, missing summary, nonzero exit, or runner timeout fail the run. Outputs remain
available on failure. No speed threshold is enforced yet.
`suite.json.warnings` also retains graphics ring-buffer exhaustion and native leak
warnings from Player.log, including warnings emitted after the runner's summary.

Validation checks Block values within fixed fixture bounds against the replica,
replicated positions, expected corruption values, actual measured contacts, actual
alien state transitions and graph marks, empty receive backlog, and live renderer
bricks. The hash follows fixture entity order and voxel coordinates, independent
of sector allocation order. It excludes storage IDs, physics derived slots, and
floating-point poses. It is a regression signature, not a universal save format hash.

## Interpretation and next steps

- Server, replica apply, and renderer submission are exclusive CPU timing buckets.
  Physics and graph are sub-buckets of the server time; do not add them again.
- In full mode, `renderGraphSubmitMs` separately measures the URP render request's
  CPU submission. It is null in upload-only mode. It is not a GPU timer.
- GPU timings can be unavailable. `frames.jsonl` retains their source timestamp and
  observation frame. They are delayed samples; the phase is the **observation**
  phase, not an exact source-tick attribution. No GPU percentile is claimed yet.
- The harness buffers managed rows and flushes every 16 ticks. Its allocation,
  validation, and I/O overhead affects whole-frame timings and memory. CPU bucket
  timings exclude serialization of metrics. Keep this instrumentation profile fixed
  for A/B comparisons; contact counters also add work inside physics.
- A LocalChannel run tests real serialization and replica application, but provides
  no evidence about remote networking, bounded queues, or slow-client behavior.
- Standard join/corruption spans four main sectors. Increase the player's
  `-benchmark-tiles` argument (1–16) for a larger horizontal fixture. Boundary
  propagation may allocate additional empty neighbor sectors.
- Next measurements: upload/scatter bytes, BLAS rebuild counts and GPU pass timers,
  stable source-frame attribution, bounded remote join, and sparse-slot/LOD cases.
  Persistence benchmarking is also deferred. These are not reported as zero.
- Record five standard repetitions on an idle machine before setting regression
  thresholds. Compare identical fixture/profile, hardware, resolution, pipeline
  settings, and compiler configuration. Inspect each repetition and compare medians
  of the per-run percentiles. Smoke is a correctness check, not a performance claim.

Design background is kept in [design/](design/voxel-benchmark-suite-proposal.md).

The focused host driver test can run in the prepared isolated project:

```powershell
unity.exe test F:/RP_Games/Caelix-family/Benchmarks/workspace/Titania `
  --mode EditMode --filter Caelix.Tests.HostSingletonTests.ManualDrive_AdvancesOnlyOnStep_AndConsumesTimingOnce `
  --output F:/RP_Games/Caelix-family/Benchmarks/tests/manual-host.xml `
  --editor-path F:/Unity/6000.5.6f1/Editor/Unity.exe --timeout 300
```

Build before this test to synchronize the current sources. Test and build require
Unity licensing access; this machine's sandbox cannot reach the licensing service.
Do not run them concurrently against the same isolated project.
