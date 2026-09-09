# First benchmark validation — 2026-09-09

The isolated Windows Development player built successfully with Unity 6000.5.6f1,
gameplay block encoding, D3D12, and contact counters enabled. Hardware reported
RTX 5080 / i7-14700KF. The original packed-mode defines remained enabled in the
working repositories. No voxel storage or trace shader layout was changed.

Checkpoint commits made before implementation:

| Repository | Commit |
|---|---|
| Caelix-Core | `e6a0e0e` |
| Caelix | `f85c475` |
| Titania | `ebb92d6` |

The build manifest records those revisions plus hashes of the uncommitted benchmark
sources. The runtime runner, scene builder, host implementation, and host test
were checked against those build hashes after validation.

## Completed checks

- **5/5 full-render smoke runs passed after correcting diagnostic handling:**
  `full-uav-check` contains one run of each case, with 16 warm-up + 64 measured
  ticks. Each logged the same UAV diagnostic once without aborting. GPU-readback
  images show the voxel geometry. The corruption initial/final images show both
  patches present initially and absent after the clearing cycle, matching the
  logical oracle. This verifies continued rendering and visible updates, not
  pixel-perfect correctness of every G-buffer or denoising result. GPU timing
  samples remain unavailable.
- **10/10 smoke runs passed in upload-only mode:** five cases, two repetitions;
  two size-16 patches across sector boundaries; 16 warm-up + 64 measured ticks.
  Each case produced the same logical hash in both repetitions.
- **5/5 standard runs passed in upload-only mode:** four size-128 patches;
  256 warm-up + 512 measured ticks. Measured coverage is below.
- **1/1 focused Unity test passed:**
  `HostSingletonTests.ManualDrive_AdvancesOnlyOnStep_AndConsumesTimingOnce`.
  It checks suppression of automatic ticking, explicit stepping, and consumption
  of the host timing accumulator only once.
- Artifact checks confirmed contiguous simulation tick indices, correct phase
  counts, and `fullRenderingValidated: false` for upload-only results.
- Both PowerShell scripts parsed; documentation links and Caelix diff whitespace
  checks passed. Unity generated the benchmark metadata.

| Standard case | Terrain voxel changes | Contacts | Alien head transitions |
|---|---:|---:|---:|
| join | 0 | 0 | 0 |
| corruption | 33,554,432 | 0 | 0 |
| physics-contact | 0 | 6,000 | 0 |
| alien-wire | 0 | 512 | 170 |
| mixed | 33,554,432 | 6,512 | 170 |

The adjacent wire bodies also generate contacts. Terrain change counts exclude
the small surface edits on the physics body. These counters describe workload
coverage, not a performance improvement.

## Point versus bulk editing — 2026-09-09

The runner now defaults to `-EditMode bulk`; `-EditMode point` retains the serial
coordinate API baseline. Bulk binds a borrowed sector-handle table once and runs
one Burst job per sector, with exclusive writes to that sector. Scheduling,
completion, and counting results are included in the edit timer. Existing
WireWorld scheduling and normal dirty marking remain in use.

Four standard upload-only runs passed: corruption and mixed, once per access
path, sequentially from the same player build. Each used four size-128 patches,
256 warm-up ticks, and 512 measured ticks. Every measured tick changed 65,536
voxels; each run made 33,554,432 measured terrain changes. Point and bulk matched
every tick's changed count, final logical hash, contacts, and alien transitions.

| Case | Point edit mean / p95 (ms) | Bulk edit mean / p95 (ms) | Edit speedup | Recorded stages mean, point → bulk (ms) |
|---|---:|---:|---:|---:|
| corruption | 6.000 / 6.461 | 0.120 / 0.164 | 50.2× | 15.192 → 9.157 |
| mixed | 6.002 / 6.479 | 0.130 / 0.180 | 46.3× | 16.568 → 10.959 |

Bulk's initial handle binding took 0.128 ms and 0.125 ms respectively, outside
tick measurements. Renderer preparation/uploads still averaged 5.283 ms and
5.779 ms in the bulk runs. Recorded stage sums exclude uninstrumented frame work
and GPU execution. These are elapsed CPU-stage times, not summed worker-core time.
The comparison combines Burst compilation, sector-local access, and parallel
execution; it does not attribute the gain to any one of them. One run per case
and path is preliminary evidence, not a repeated performance baseline.

Two additional full-render bulk smoke runs (corruption and mixed) passed replica
and workload validation. Both tolerated the known UAV diagnostic. The standard
timing comparison above used upload-only mode.

Artifacts:

```text
F:/RP_Games/Caelix-family/Benchmarks/runs/point-standard/
F:/RP_Games/Caelix-family/Benchmarks/runs/bulk-standard/
F:/RP_Games/Caelix-family/Benchmarks/runs/bulk-full-smoke/
F:/RP_Games/Caelix-family/Benchmarks/analysis/compare_edit_modes.py
F:/RP_Games/Caelix-family/Benchmarks/analysis/point-vs-bulk.png
F:/RP_Games/Caelix-family/Benchmarks/analysis/point-vs-bulk.json
```

The analysis script checks workload/build equivalence before producing the plot.
Earlier results without an `editMode` field used the point path.

## Burst point implementation — 2026-09-09

`-EditMode point` now schedules one Burst `IJob` for the terrain edit loop.
It preserves entity-coordinate lookups per voxel and serial write order. The
job is completed before simulation, with scheduling/waiting included in edit
time. Result metadata identifies `burst-point-existing-sector-serial-v1`.
Earlier point numbers above refer to the managed implementation.

Directly calling the public `VoxelEntityData.SetBlock` failed Burst compilation:
its possible sector-creation branch reaches the managed static
`nextSectorInstanceId` counter (BC1040). The benchmark therefore uses a local
setter that mirrors the existing-sector branch, retaining its coordinate
conversion, map lookups, allocation of bricks, and dirty marking. Missing sectors
fail the job. The fixture already creates every edited sector before timing.
Core storage and the public setter were not changed.

The revised standalone build succeeded. Both point full-render smoke cases,
corruption and mixed, passed with `pointBurstVerified: true`. This flag comes
from an in-job `BurstDiscard` probe, and the harness requires it on every point
edit tick. Current runtime source hashes match the built copy. Original packed
encoding defines remain enabled in the working repositories.

Four standard upload-only runs passed, one per case/path, from the same rebuilt
player. All compared settings/build identities, per-tick changes, final hashes,
contacts, and alien head transitions matched. Each run measured 512 ticks and
33,554,432 terrain changes (65,536 per tick).

| Case | Burst point mean / p95 (ms) | Bulk mean / p95 (ms) | Bulk edit speedup |
|---|---:|---:|---:|
| corruption | 0.644 / 0.705 | 0.122 / 0.173 | 5.29× |
| mixed | 0.656 / 0.719 | 0.129 / 0.186 | 5.08× |

The earlier managed point mean was approximately 6.00 ms. The new comparison
removes the managed loop from point editing; the remaining difference combines
coordinate lookup and serial-versus-parallel execution. It does not isolate
either cost. These remain single runs, not a repeated baseline. Renderer timings
are CPU preparation/upload work; this comparison excludes camera rendering.

```text
F:/RP_Games/Caelix-family/Benchmarks/runs/burst-point-full-smoke/
F:/RP_Games/Caelix-family/Benchmarks/runs/burst-point-standard/
F:/RP_Games/Caelix-family/Benchmarks/runs/burst-bulk-standard/
F:/RP_Games/Caelix-family/Benchmarks/analysis/burst-point-vs-bulk.png
F:/RP_Games/Caelix-family/Benchmarks/analysis/burst-point-vs-bulk.json
F:/RP_Games/Caelix-family/Benchmarks/build/point-public-setter-failed.log
```

Reproduce the checked comparison plot with:

```powershell
python F:/RP_Games/Caelix-family/Benchmarks/analysis/compare_edit_modes.py --point burst-point-standard --bulk burst-bulk-standard --output burst-point-vs-bulk
```

## Limits and retained failures

Correction: the first full-render attempt logged Unity's nine-UAV/eight-limit
diagnostic, and the benchmark promoted that log message to an exception on its
next update. This did not establish that rendering failed. Inspection of that
same run's GPU-readback `initial.png` shows both voxel patches and the physics
fixture rendered on D3D12. The harness now records this exact diagnostic without
aborting. No shader workaround was added.

The earlier `first-smoke` results predate explicit offscreen rendering and should
not be used as full-render evidence. The subsequent `render-smoke` results retain
the harness's false-positive failure and the rendered initial images. The `upload-smoke` and
`upload-standard` runs explicitly disable camera rendering. They validate server,
replica, physics, alien automata, brick uploads, and renderer instance preparation.
They exclude render-graph BLAS builds, ray tracing, denoising, and presentation.

Player logs report nine persistent native allocations at shutdown; some small
runs also report graphics ring-buffer exhaustion. `suite.json.warnings` preserves
these messages. Their source has not been isolated, so these are not clean memory
or graphics baseline runs. GPU timings are unavailable in upload-only mode.

No remote-network validation, persistence run, LOD test, full test-suite run,
five-repetition standard baseline, or performance regression threshold is claimed.

## Local artifacts

```text
F:/RP_Games/Caelix-family/Benchmarks/build/Build.log
F:/RP_Games/Caelix-family/Benchmarks/build/build.json
F:/RP_Games/Caelix-family/Benchmarks/runs/upload-smoke/suite.json
F:/RP_Games/Caelix-family/Benchmarks/runs/upload-standard/suite.json
F:/RP_Games/Caelix-family/Benchmarks/runs/render-smoke/suite.json
F:/RP_Games/Caelix-family/Benchmarks/runs/full-uav-check/suite.json
F:/RP_Games/Caelix-family/Benchmarks/tests/manual-host.xml
```

Use the [README](README.md) to reproduce runs. Generated artifacts are outside Git.
