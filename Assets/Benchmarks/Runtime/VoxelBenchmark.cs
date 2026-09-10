using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Caelix;
using Caelix.Simulation;
using Caelix.Tick;
using Caelix.Utils;
using Caelix.Rendering.RayQuery;
using Dynamics;
using Newtonsoft.Json;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Physics;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Stopwatch = System.Diagnostics.Stopwatch;
using Math = System.Math;

namespace Titania.Benchmarks
{
    // Each player process runs one case. The scene contains no gameplay bootstrap or input system.
    [DefaultExecutionOrder(-10000)]
    public sealed class VoxelBenchmark : MonoBehaviour
    {
        public CaelixHost host;
        public CaelixRayQueryRenderer rendererSource;
        static readonly Guid128 Terrain = new(1, 0, 0, 0);
        static readonly Guid128 Ground = new(2, 0, 0, 0);
        static readonly Guid128 Body = new(3, 0, 0, 0);
        static readonly Guid128 WireSource = new(4, 0, 0, 0);
        static readonly Guid128 WireTarget = new(5, 0, 0, 0);
        static readonly int3 TargetCell = new(4, 4, 4);
        static readonly int3 SourceCell = new(5, 4, 4);
        static readonly Block Solid = new(0x8001);
        static readonly Block Idle = new(0x81A8);
        static readonly Block Head = new(0x81B8);
        readonly List<object> ticks = new();
        readonly List<object> frames = new();
        readonly List<double> serverTimes = new(), renderTimes = new(), clientTimes = new(), editTimes = new();
        readonly List<(Guid128 id, int3 size)> domains = new();
        readonly FrameTiming[] timings = new FrameTiming[1];
        readonly Stopwatch lifetime = Stopwatch.StartNew();
        string output, scenario, renderMode, editMode;
        NativeArray<VoxelRegion> editRegions;
        NativeArray<int> editCounts;
        double bulkBindingMs;
        int warmup, measured, size, tiles, step, drainFrames, gpuSamples;
        bool joined, finished, started;
        long edits, contacts, alienMarks, alienTransitions, receivedBefore;
        double joinMs;
        ulong lastGpuStamp;
        CountingWire hook;
        string firstError;
        int uavLimitDiagnostics;
        RenderTexture renderTarget;
        Camera renderCamera;
        UniversalRenderPipeline.SingleCameraRequest renderRequest;
        double renderGraphMs;

        bool HasEdits => scenario == "corruption" || scenario == "mixed";
        bool HasPhysics => scenario == "physics-contact" || scenario == "mixed";
        bool HasAlien => scenario == "alien-wire" || scenario == "mixed";
        bool Draw => renderMode == "full";
        string EditImplementation => editMode == "point" ? "burst-point-existing-sector-serial-v1" : "burst-sector-parallel-v1";
        int Span => (tiles - 1) * 128 + size;

        void Awake()
        {
            host.ManualDrive = true;
            host.freeze = true;
            host.targetTPS = 100;
            host.doAlienPropagation = true;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            Application.runInBackground = true;
            Application.logMessageReceived += OnLog;
        }

        void Start()
        {
            try
            {
                output = Argument("-benchmark-output", Path.Combine(Application.persistentDataPath, "benchmark"));
                Directory.CreateDirectory(output);
                scenario = Argument("-benchmark-case", "mixed");
                renderMode = Argument("-benchmark-render", "full");
                Require(renderMode == "full" || renderMode == "upload-only", "Unknown render mode");
                editMode = Argument("-benchmark-edit", "bulk");
                Require(editMode == "bulk" || editMode == "point", "Unknown edit mode");
                warmup = int.Parse(Argument("-benchmark-warmup", "16"));
                measured = int.Parse(Argument("-benchmark-ticks", "64"));
                size = int.Parse(Argument("-benchmark-size", "16"));
                tiles = int.Parse(Argument("-benchmark-tiles", "2"));
                Require(new[] { "join", "corruption", "physics-contact", "alien-wire", "mixed" }.Contains(scenario), "Unknown case");
                Require(warmup >= 0 && measured > 0 && size >= 8 && size <= 128 && tiles >= 1 && tiles <= 16, "Invalid workload dimensions");
                Require(!BlockEncoding.PackedSceneColor, "Benchmark needs gameplay encoding; use Build.ps1");
                Require(SystemInfo.supportsInlineRayTracing, "Inline ray tracing is unavailable");
                host.EnsureInitialized();
                host.World.Config.physics.gravity = float3.zero;
                host.World.Config.physics.enableContactProfiling = true;
                host.World.Config.physics.contactProfilingLogInterval = int.MaxValue;
                host.World.Config.physics.substepCount = 1;
                if (HasAlien)
                {
                    hook = new CountingWire(new WireWorld(host.World, 1));
                    host.World.AutomataStage.RegisterHook(hook);
                }
                BuildFixture();
                if (HasEdits && editMode == "point")
                    editCounts = new NativeArray<int>(2, Allocator.Persistent);
                if (HasEdits && editMode == "bulk")
                {
                    long bindStart = Stopwatch.GetTimestamp();
                    editRegions = new NativeArray<VoxelRegion>(tiles, Allocator.Persistent);
                    editCounts = new NativeArray<int>(tiles, Allocator.Persistent);
                    var data = host.World.GetEntity(Terrain);
                    for (int tile = 0; tile < tiles; tile++)
                    {
                        Require(data.TryOpenRegion(new int3(tile, 0, 0), out VoxelRegion region),
                            "Bulk edit fixture is missing a region");
                        editRegions[tile] = region;
                    }

                    bulkBindingMs = Elapsed(bindStart);
                }
                renderCamera = Camera.main;
                renderCamera.enabled = false;
                renderTarget = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32);
                renderTarget.Create();
                renderRequest = new UniversalRenderPipeline.SingleCameraRequest { destination = renderTarget };
                Write("manifest.json", new {
                    schema = 1, fixtureVersion = 1, scenario, renderMode, editMode, warmup, measured, size, tiles,
                    editImplementation = EditImplementation,
                    bulkBindingMs, bulkJobsPerTick = editRegions.IsCreated ? tiles : 0,
                    unity = Application.unityVersion, gpu = SystemInfo.graphicsDeviceName,
                    graphicsApi = SystemInfo.graphicsDeviceType.ToString(), driver = SystemInfo.graphicsDeviceVersion,
                    cpu = SystemInfo.processorType, cores = SystemInfo.processorCount,
                    systemMemoryMB = SystemInfo.systemMemorySize, renderSize = new { width = 1280, height = 720 },
                    presentation = Draw ? "explicit URP offscreen camera request" : "upload only; no camera rendering", quality = QualitySettings.GetQualityLevel(),
                    pipeline = GraphicsSettings.currentRenderPipeline?.name,
                    timestep = 0.01, encoding = "gameplay", transport = "LocalChannel",
                    contactProfiling = true, development = Debug.isDebugBuild,
                    commandLine = Environment.GetCommandLineArgs(), build = BuildIdentity()
                });
                Status("joining");
                started = true;
            }
            catch (Exception e) { Fail(e); }
        }

        object BuildIdentity()
        {
            string path = Path.Combine(Application.streamingAssetsPath, "benchmark-build.json");
            return File.Exists(path) ? JsonConvert.DeserializeObject(File.ReadAllText(path)) : null;
        }

        void BuildFixture()
        {
            Add(Terrain, int3.zero, true, new int3(Span, size, size));
            var terrain = host.World.GetEntity(Terrain);
            // Deliberate fixture fill, independent of allocated-brick enumeration.
            for (int tile = 0; tile < tiles; tile++)
            for (int x = 0; x < size; x++)
            for (int z = 0; z < size; z++)
            for (int y = 0; y < 8; y++) terrain.SetBlock(new int3(tile * 128 + x, y, z), Solid);
            if (HasPhysics)
            {
                Add(Ground, new float3(Span + 16, 0, 0), true, new int3(32, 2, 32), true);
                Fill(Ground, new int3(32, 2, 32));
                Add(Body, new float3(Span + 24, 1.8f, 8), false, new int3(4), true);
                Fill(Body, new int3(4));
            }
            if (HasAlien)
            {
                float3 origin = new(Span + 16, 16, 0);
                Add(WireSource, origin, false, new int3(8), true);
                Add(WireTarget, origin, true, new int3(8), true);
                host.World.GetEntity(WireSource).SetBlock(SourceCell, Head);
                host.World.GetEntity(WireTarget).SetBlock(TargetCell, Idle);
            }
            Camera.main.transform.position = new Vector3(Span * 0.6f, Span * 0.4f + 20, -Span * 1.2f - 30);
            Camera.main.transform.LookAt(new Vector3(Span * 0.6f, 4, size * 0.3f));
        }

        void Add(Guid128 id, float3 position, bool isStatic, int3 bounds, bool body = false)
        {
            Require(host.World.CreateEntity(id, new RigidTransform(quaternion.identity, position), isStatic), "Duplicate fixture entity");
            domains.Add((id, bounds));
            if (body) Require(host.World.AddBody(id), "Body creation failed");
        }

        void Fill(Guid128 id, int3 dimensions)
        {
            var data = host.World.GetEntity(id);
            for (int x = 0; x < dimensions.x; x++)
            for (int y = 0; y < dimensions.y; y++)
            for (int z = 0; z < dimensions.z; z++) data.SetBlock(new int3(x, y, z), Solid);
        }

        void Update()
        {
            if (!started || finished) return;
            try
            {
                if (firstError != null) throw new InvalidOperationException(firstError);
                CaptureFrame();
                if (!joined)
                {
                    long start = Stopwatch.GetTimestamp();
                    host.Step();
                    host.PumpClientFrame();
                    joinMs = Elapsed(start);
                    RenderFrame();
                    if (Draw)
                    {
                        Require(rendererSource.MaterialsBaked, "Voxel trace pass did not run");
                        SaveImage("initial.png");
                    }
                    ValidateReplica();
                    Require(rendererSource.poolLiveBricks > 0, "Initial join uploaded no bricks");
                    Require(host.ClientPendingBytes == 0, "Initial replication did not drain");
                    joined = true;
                    receivedBefore = host.ClientReceivedBytes;
                    File.WriteAllText(Path.Combine(output, "events.jsonl"), JsonConvert.SerializeObject(new { type = "initial-join", cpuReadyMs = joinMs,
                        bytes = receivedBefore, host.ClientPeakPendingBytes, logicalReplicaEqual = true,
                        renderSubmitted = true, gpuVisible = "not measured" }) + "\n");
                    Status("warmup");
                    return;
                }
                if (step >= warmup + measured)
                {
                    // Let delayed FrameTiming samples arrive without creating additional simulation work.
                    if (++drainFrames >= 8) Finish();
                    return;
                }
                bool measure = step >= warmup;
                long editStart = Stopwatch.GetTimestamp();
                long changed = ApplyWorkload(step);
                double editMs = Elapsed(editStart);
                uint before = host.Server.TickIndex;
                host.Step();
                Require(host.Server.TickIndex == before + 1, "Unexpected automatic simulation tick");
                bool targetHead = HasAlien && WireBits.IsHead(host.World.GetEntity(WireTarget).GetBlock(TargetCell).id);
                var propagation = host.LastBrickOverlapPropagationStats;
                Require(VoxelContactProfiler.IsCollecting, "Contact instrumentation was compiled out");
                var contact = VoxelContactProfiler.Snapshot();
                host.PumpClientFrame();
                var t = host.LastTickTimings;
                RenderFrame();
                Require(t.ServerTicks == 1, "Frame consumed more than one simulation tick");
                if (measure)
                {
                    edits += changed;
                    editTimes.Add(editMs);
                    contacts += contact.Total.ContactsEmitted;
                    alienMarks += propagation.MarkedBricks;
                    if (targetHead) alienTransitions++;
                    serverTimes.Add(t.ServerMilliseconds);
                    renderTimes.Add(t.RenderingMilliseconds);
                    clientTimes.Add(t.ClientMilliseconds);
                }
                ticks.Add(new { tick = step, serverTick = host.Server.TickIndex, frame = Time.frameCount,
                    phase = measure ? "measure" : "warmup", editMs, changed,
                    serverMs = t.ServerMilliseconds, simulationMs = t.TickMilliseconds,
                    physicsMs = t.PhysicsMilliseconds, graphMs = t.BrickGraphMilliseconds,
                    replicaMs = t.ClientMilliseconds, renderSubmitMs = t.RenderingMilliseconds,
                    renderGraphSubmitMs = Draw ? (double?)renderGraphMs : null,
                    receivedBytes = host.ClientReceivedBytes - receivedBefore,
                    pendingBytes = host.ClientPendingBytes, contacts = contact.Total.ContactsEmitted,
                    contactTests = contact.Total.CellTests, alienMarkedBricks = propagation.MarkedBricks,
                    alienOverlappingSources = propagation.OverlappingSourceBricks, targetHead,
                    rendererSource.poolLiveBricks, rendererSource.poolCapacityBricks, rendererSource.poolPages,
                    managedBytes = GC.GetTotalMemory(false), unityAllocatedBytes = Profiler.GetTotalAllocatedMemoryLong()
                });
                receivedBefore = host.ClientReceivedBytes;
                step++;
                if (step % 16 == 0) { FlushRows(); Status(measure ? "measure" : "warmup"); }
            }
            catch (Exception e) { Fail(e); }
        }

        long ApplyWorkload(int tick)
        {
            long changed = 0;
            if (HasEdits)
            {
                int y = tick % size;
                Block value = (tick / size) % 2 == 0 ? Block.Empty : Solid;
                if (editMode == "bulk")
                {
                    // Region table is reused. No entity-map lookup or managed call per voxel.
                    // Each job owns one distinct region, including its allocator and dirty flags.
                    new EditPlaneJob { Regions = editRegions, Counts = editCounts,
                        Size = size, Y = y, Value = value }.Schedule(tiles, 1).Complete();
                    for (int tile = 0; tile < tiles; tile++) changed += editCounts[tile];
                }
                else
                {
                    // One writer for the whole entity; coordinate lookups remain inside the job.
                    new EditPointJob { Data = host.World.GetEntity(Terrain), Result = editCounts,
                        Size = size, Tiles = tiles, Y = y, Value = value }.Schedule().Complete();
                    Require(editCounts[1] == 1, "Point edit job did not execute with Burst");
                    changed = editCounts[0];
                }
            }
            if (HasPhysics && tick % 16 == 0)
            {
                host.World.SetEntityTransform(Body, new RigidTransform(quaternion.identity, new float3(Span + 24, 1.8f, 8)));
                host.World.SetBodyVelocity(Body, new float3(0, -1, 0), float3.zero);
                // Surface edits force physics occupancy and mass refresh on a moving body.
                host.World.GetEntity(Body).SetBlock(new int3(3), tick % 32 == 0 ? Block.Empty : Solid);
            }
            if (HasAlien)
            {
                host.World.SetEntityTransform(WireSource, new RigidTransform(quaternion.identity, new float3(Span + 16, 16, 0)));
                host.World.SetBodyVelocity(WireSource, float3.zero, float3.zero);
                host.World.GetEntity(WireSource).SetBlock(SourceCell, Head);
                // A target with no local head can only become a head through an alien read.
                // Leave its tail/idle lifecycle untouched; source pulses re-arm it through the graph.
            }
            return changed;
        }

        [BurstCompile(CompileSynchronously = true)]
        struct EditPointJob : IJob
        {
            // Borrowed shared storage; the world retains ownership. Complete before host.Step().
            public VoxelEntityData Data;
            [WriteOnly] public NativeArray<int> Result;
            public int Size, Tiles, Y;
            public Block Value;

            public void Execute()
            {
                bool burst = true;
                MarkManaged(ref burst);
                int changed = 0;
                for (int tile = 0; tile < Tiles; tile++)
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++)
                {
                    var p = new int3(tile * 128 + x, Y, z);
                    if (Data.GetBlock(p).data == Value.data) continue;
                    SetExistingBlock(p, Value);
                    changed++;
                }
                Result[0] = changed;
                Result[1] = burst ? 1 : 0;
            }

            [BurstDiscard]
            static void MarkManaged(ref bool burst) => burst = false;

            void SetExistingBlock(int3 p, Block value)
            {
                // Mirrors the existing-region path of Data.SetBlock. Its region-creation
                // branch reaches a managed static ID counter, which Burst cannot compile.
                // TryOpenRegion is a hash lookup plus a struct copy, and stays Burst compilable.
                if (!Data.TryOpenRegion(VoxelRegion.Of(p), out VoxelRegion region))
                    throw new InvalidOperationException("Point benchmark requires an existing region");
                region.SetBlock(p, value);
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        struct EditPlaneJob : IJobParallelFor
        {
            // ReadOnly protects the region table. The storage behind each entry is mutable and
            // the regions are disjoint.
            [ReadOnly] public NativeArray<VoxelRegion> Regions;
            [WriteOnly] public NativeArray<int> Counts;
            public int Size, Y;
            public Block Value;
            public void Execute(int index)
            {
                VoxelRegion region = Regions[index];
                int3 origin = region.Origin;
                int changed = 0;
                for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++)
                {
                    int3 p = origin + new int3(x, Y, z);
                    if (region.GetBlock(p).data == Value.data) continue;
                    region.SetBlock(p, Value);
                    changed++;
                }
                Counts[index] = changed;
            }
        }

        void CaptureFrame()
        {
            if (!Draw) return;
            uint count = FrameTimingManager.GetLatestTimings(1, timings);
            if (count > 0 && timings[0].frameStartTimestamp != lastGpuStamp)
            {
                lastGpuStamp = timings[0].frameStartTimestamp;
                if (timings[0].gpuFrameTime > 0) gpuSamples++;
                frames.Add(new { observationFrame = Time.frameCount, sourceTimestamp = lastGpuStamp,
                    cpuFrameMs = timings[0].cpuFrameTime,
                    gpuFrameMs = timings[0].gpuFrameTime > 0 ? (double?)timings[0].gpuFrameTime : null,
                    phase = step < warmup ? "warmup" : step < warmup + measured ? "measure" : "drain",
                    tickAtObservation = step, attribution = "delayed frame sample; not a tick timer" });
            }
            FrameTimingManager.CaptureFrameTimings();
        }

        void RenderFrame()
        {
            if (!Draw) return;
            long start = Stopwatch.GetTimestamp();
            RenderPipeline.SubmitRenderRequest(renderCamera, renderRequest);
            renderGraphMs = Elapsed(start);
        }

        void SaveImage(string name)
        {
            var previous = RenderTexture.active;
            var image = new Texture2D(renderTarget.width, renderTarget.height, TextureFormat.RGB24, false);
            try
            {
                RenderTexture.active = renderTarget;
                image.ReadPixels(new Rect(0, 0, renderTarget.width, renderTarget.height), 0, 0);
                image.Apply();
                File.WriteAllBytes(Path.Combine(output, name), image.EncodeToPNG());
            }
            finally { RenderTexture.active = previous; Destroy(image); }
        }

        // Deliberate canonical fixture traversal. It does not depend on sector/brick allocation IDs.
        string ValidateReplica()
        {
            ulong hash = 14695981039346656037UL;
            foreach (var domain in domains)
            {
                Require(host.ClientWorld.TryGetView(domain.id, out var view), "Replica entity missing");
                var server = host.World.GetEntity(domain.id);
                for (int x = 0; x < domain.size.x; x++)
                for (int y = 0; y < domain.size.y; y++)
                for (int z = 0; z < domain.size.z; z++)
                {
                    var p = new int3(x, y, z);
                    ushort value = server.GetBlock(p).data;
                    if (domain.id.Equals(Terrain))
                    {
                        int lastEdit = step - 1 - ((step - 1 - y) % size + size) % size;
                        ushort expected = y < 8 ? Solid.data : (ushort)0;
                        if (HasEdits && lastEdit >= 0)
                            expected = (lastEdit / size) % 2 == 0 ? (ushort)0 : Solid.data;
                        if (x % 128 >= size) expected = 0;
                        Require(value == expected, $"Corruption oracle differs at {p}: {value} != {expected}");
                    }
                    Require(value == view.Data.GetBlock(p).data, $"Replica differs at {domain.id}:{p}");
                    hash = unchecked((hash ^ value) * 1099511628211UL);
                }
                Require(math.distance(server.transform.pos, view.Data.transform.pos) < 0.001f, "Replica pose differs");
            }
            return hash.ToString("x16");
        }

        void Finish()
        {
            string hash = ValidateReplica();
            Require(!HasEdits || edits > 0, "Corruption changed no voxels in measured ticks");
            Require(!HasPhysics || contacts > 0, "Physics generated no measured contacts");
            Require(!HasAlien || (alienMarks > 0 && alienTransitions > 0 && hook.Calls > 0), "Alien automata coverage missing");
            Require(host.ClientPendingBytes == 0, "Replication backlog remains");
            FlushRows();
            if (Draw) SaveImage("final.png");
            Write("summary.json", new { schema = 1, status = "passed", scenario, renderMode, editMode, measured,
                editImplementation = EditImplementation,
                pointBurstVerified = HasEdits && editMode == "point" && editCounts[1] == 1,
                editMs = Stats(editTimes), bulkBindingMs,
                initialJoinCpuReadyMs = joinMs, serverMs = Stats(serverTimes), replicaMs = Stats(clientTimes),
                renderSubmitMs = Stats(renderTimes), edits, contacts, alienMarks, alienTransitions,
                logicalHash = hash, host.ClientPeakPendingBytes,
                fullRenderingValidated = Draw,
                uavLimitDiagnostics,
                gpuTiming = gpuSamples == 0 ? "unavailable" : "see frames.jsonl; delayed samples", gpuSamples,
                limitations = new[] { "LocalChannel only", "CPU render submission is not GPU completion",
                    "contact counters enabled", "logical hash covers fixture bounds and Block slot only",
                    "no performance threshold until a repeated baseline is recorded" } });
            finished = true;
            Status("passed");
            Application.Quit(0);
        }

        static object Stats(List<double> values)
        {
            var sorted = values.OrderBy(x => x).ToArray();
            double At(double q) => sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(q * sorted.Length) - 1)];
            return new { count = sorted.Length, mean = values.Average(), p50 = At(.5), p95 = At(.95), p99 = At(.99), max = sorted.Last() };
        }

        void FlushRows()
        {
            Append("ticks.jsonl", ticks); Append("frames.jsonl", frames);
        }
        void Append(string file, List<object> rows)
        {
            if (rows.Count == 0) return;
            using var writer = File.AppendText(Path.Combine(output, file));
            foreach (var row in rows) writer.WriteLine(JsonConvert.SerializeObject(row));
            rows.Clear();
        }
        void Write(string file, object value)
        {
            string path = Path.Combine(output, file);
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonConvert.SerializeObject(value, Formatting.Indented));
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
        }
        void Status(string state) => Write("status.json", new { state, scenario, step, warmup, measured,
            utc = DateTime.UtcNow, elapsedSeconds = lifetime.Elapsed.TotalSeconds, error = firstError });
        void OnLog(string message, string trace, LogType type)
        {
            // Unity reports this limit even when this D3D12 kernel produces valid output.
            // Keep it observable without turning the diagnostic into a harness exception.
            if (type == LogType.Error && message.StartsWith("There are more uavs (9) than the maximum supported (8)", StringComparison.Ordinal)
                && message.Contains("ComputeShader 'CaelixPathTraceRQ' kernel 'CaelixPathTraceKernel'"))
            {
                uavLimitDiagnostics++;
                return;
            }
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                firstError ??= message + "\n" + trace;
        }
        void Fail(Exception exception)
        {
            finished = true; firstError ??= exception.ToString();
            if (!string.IsNullOrEmpty(output))
            {
                FlushRows();
                Write("summary.json", new { schema = 1, status = "failed", scenario, error = firstError });
                Status("failed");
            }
            Debug.LogException(exception);
            Application.Quit(2);
        }
        void OnDestroy()
        {
            Application.logMessageReceived -= OnLog;
            hook?.Dispose();
            if (editRegions.IsCreated) editRegions.Dispose();
            if (editCounts.IsCreated) editCounts.Dispose();
            if (renderTarget != null) { renderTarget.Release(); Destroy(renderTarget); }
        }
        static double Elapsed(long start) => (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
        static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        public static string Argument(string name, string fallback)
        {
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : fallback;
        }
        sealed class CountingWire : ITickHook<CaelixWorld.AutomataStageInputs>, IDisposable
        {
            readonly WireWorld inner;
            public int Calls;
            public CountingWire(WireWorld inner) { this.inner = inner; }
            public bool Execute(CaelixWorld.AutomataStageInputs input, JobHandle start, JobHandle chain, out JobHandle result)
            { Calls++; return inner.Execute(input, start, chain, out result); }
            public void Dispose() => inner.Dispose();
        }
    }
}
