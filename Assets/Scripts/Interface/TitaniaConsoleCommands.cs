using System;
using System.IO;
using Titania.Interaction;
using UnityEngine;
using Voxelis;
using Voxelis.Simulation;

/// <summary>
/// Registers the prototype's game-specific console commands with <see cref="DevConsole"/>.
/// This is the template for adding more: write a static handler and one
/// <see cref="DevConsole.RegisterCommand"/> call. Runs automatically at play start.
/// </summary>
public static class TitaniaConsoleCommands
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Register()
    {
        DevConsole.RegisterCommand("save", Save,
            "Save the world to a .vxw file (relative paths go to the ./saves/ folder next to the game).",
            "/save <path>");

        DevConsole.RegisterCommand("load", Load,
            "Load a world from a .vxw file (relative paths resolve against the ./saves/ folder).",
            "/load <path>");

        DevConsole.RegisterCommand("tick", Tick,
            "Freeze/run or step the world sim, or get/set the target TPS (physics stepsize). '/tick freeze' toggles.",
            "/tick freeze|run|step [count]|status|tps [value]");

        DevConsole.RegisterCommand("gravity", Gravity,
            "Toggle physics gravity on/off. '/gravity' toggles; off preserves the current vector to restore.",
            "/gravity on|off|status");

        // Same handler under both names: the console has no alias table, and '/cs' is short enough
        // to type mid-build, which is the whole point of the command.
        const string cursorShapeHelp =
            "Set the break/place cursor shape and size (size is the full width, 1-20). " +
            "Also on Alt + wheel (size) and Ctrl + wheel (shape).";
        const string cursorShapeUsage = "/cursor-shape [line|circle|quad|box|sphere] [size]";

        DevConsole.RegisterCommand("cursor-shape", CursorShapeCommand, cursorShapeHelp, cursorShapeUsage);
        DevConsole.RegisterCommand("cs", CursorShapeCommand, cursorShapeHelp, cursorShapeUsage);
    }

    // Accepts any mix of a shape name and a size, in any order: '/cs circle 5', '/cs 5',
    // '/cs sphere'. With no arguments it just reports the current cursor.
    private static void CursorShapeCommand(string[] args)
    {
        if (args.Length == 0)
        {
            DevConsole.Print($"Cursor shape: {CursorShape.Describe()}");
            return;
        }

        bool changed = false;

        foreach (string argument in args)
        {
            if (string.Equals(argument, "list", StringComparison.OrdinalIgnoreCase))
            {
                DevConsole.Print($"Shapes: {string.Join(", ", CursorShape.AllKinds)}");
                return;
            }

            if (CursorShape.TryParseKind(argument, out CursorShapeKind kind))
            {
                CursorShape.Kind = kind;
                changed = true;
                continue;
            }

            if (int.TryParse(argument, out int size))
            {
                if (size < CursorShape.MinSize || size > CursorShape.MaxSize)
                {
                    DevConsole.PrintWarning(
                        $"Size clamped to {CursorShape.MinSize}-{CursorShape.MaxSize}.");
                }

                CursorShape.Size = size;
                changed = true;
                continue;
            }

            DevConsole.PrintError($"Unknown cursor argument: {argument}");
            return;
        }

        DevConsole.Print(changed
            ? $"Cursor shape: {CursorShape.Describe()}"
            : $"Cursor shape unchanged: {CursorShape.Describe()}");
    }

    // Resolved lazily at execution time; the world may not exist yet at registration.
    private static VoxelisXWorld World => UnityEngine.Object.FindFirstObjectByType<VoxelisXWorld>();

    // Same lazy-resolve pattern as World; avoids MonoSingleton.instance auto-creating a temp instance.
    private static VoxelisXPhysicsWorld PhysicsWorld =>
        UnityEngine.Object.FindFirstObjectByType<VoxelisXPhysicsWorld>();

    // Gravity vector to restore when turning gravity back on. Seeded to Unity's default; updated to
    // whatever the world was actually using each time gravity is switched off, so custom vectors survive.
    private static Vector3 savedGravity = new Vector3(0f, -9.81f, 0f);

    private static void Save(string[] args)
    {
        VoxelisXWorld world = RequireWorld();
        if (world == null)
        {
            return;
        }

        string path = ResolvePath(args, "save");
        if (path == null)
        {
            return;
        }

        string directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        world.Save(path); // world.Save already logs; this confirms the resolved path.
        DevConsole.Print($"Saved world -> {path}");
    }

    private static void Load(string[] args)
    {
        VoxelisXWorld world = RequireWorld();
        if (world == null)
        {
            return;
        }

        string path = ResolvePath(args, "load");
        if (path == null)
        {
            return;
        }

        if (!File.Exists(path))
        {
            DevConsole.PrintError($"File not found: {path}");
            return;
        }

        world.Load(path);
        DevConsole.Print($"Loaded world <- {path}");
    }

    private static void Tick(string[] args)
    {
        VoxelisXWorld world = RequireWorld();
        if (world == null)
        {
            return;
        }

        string option = args.Length > 0 ? args[0].ToLowerInvariant() : "freeze";
        switch (option)
        {
            case "freeze":
                world.freeze = !world.freeze; // toggle
                break;
            case "on":
            case "pause":
            case "true":
                world.freeze = true;
                break;
            case "off":
            case "run":
            case "resume":
            case "false":
                world.freeze = false;
                break;
            case "status":
                break;
            case "tps":
                if (!TrySetTps(world, args))
                {
                    return;
                }
                break;
            case "step":
                if (!StepWorld(world, args))
                {
                    return;
                }
                break;
            default:
                DevConsole.PrintError($"Unknown /tick option '{option}'. Use: freeze | run | step [count] | status | tps [value].");
                return;
        }

        DevConsole.Print(FormatTickStatus(world));
    }

    private static void Gravity(string[] args)
    {
        VoxelisXPhysicsWorld physics = PhysicsWorld;
        if (physics == null)
        {
            DevConsole.PrintError("No VoxelisXPhysicsWorld found in the scene.");
            return;
        }

        bool wasOn = physics.gravity != Vector3.zero;
        string option = args.Length > 0 ? args[0].ToLowerInvariant() : "toggle";
        switch (option)
        {
            case "on":
            case "enable":
            case "true":
                physics.gravity = savedGravity;
                break;
            case "off":
            case "disable":
            case "false":
                if (wasOn)
                {
                    savedGravity = physics.gravity; // remember it so '/gravity on' restores this exact vector
                }
                physics.gravity = Vector3.zero;
                break;
            case "toggle":
                if (wasOn)
                {
                    savedGravity = physics.gravity;
                    physics.gravity = Vector3.zero;
                }
                else
                {
                    physics.gravity = savedGravity;
                }
                break;
            case "status":
                break;
            default:
                DevConsole.PrintError($"Unknown /gravity option '{option}'. Use: on | off | status.");
                return;
        }

        bool nowOn = physics.gravity != Vector3.zero;
        DevConsole.Print($"Gravity is {(nowOn ? "ON" : "OFF")} (vector = {physics.gravity}).");
    }

    /// <summary>
    /// Handles '/tick tps' (report the configured target TPS) and '/tick tps &lt;value&gt;' (set it).
    /// This is the world's configured target ticks-per-second — it sets the fixed physics stepsize
    /// (dt = 1/TPS), not the measured/actual frame rate. Returns false on a bad argument so the
    /// caller skips the trailing status print.
    /// </summary>
    private static bool TrySetTps(VoxelisXWorld world, string[] args)
    {
        if (args.Length < 2)
        {
            // Bare '/tick tps' just reports; fall through to the status print.
            return true;
        }

        if (!float.TryParse(args[1], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out float tps) || tps <= 0f)
        {
            DevConsole.PrintError($"Invalid TPS '{args[1]}'. Provide a positive number, e.g. '/tick tps 100'.");
            return false;
        }

        world.targetTPS = tps;
        return true;
    }

    /// <summary>
    /// Runs a precise number of simulation ticks immediately. The world's normal update loop skips
    /// frozen worlds, so each manual call temporarily opens that gate and then restores the prior
    /// run state. This makes <c>/tick step</c> useful both while frozen and while the simulation runs.
    /// </summary>
    private static bool StepWorld(VoxelisXWorld world, string[] args)
    {
        const int defaultStepCount = 1;
        const int maximumStepCount = 1000;

        int stepCount = defaultStepCount;
        if (args.Length > 1 &&
            (!int.TryParse(args[1], out stepCount) || stepCount < 1 || stepCount > maximumStepCount))
        {
            DevConsole.PrintError(
                $"Invalid step count '{args[1]}'. Provide a whole number from 1 to {maximumStepCount}.");
            return false;
        }

        if (args.Length > 2)
        {
            DevConsole.PrintError("Usage: /tick step [count]");
            return false;
        }

        bool wasFrozen = world.freeze;
        try
        {
            // VoxelisXWorld.Tick exits early for a frozen world after its first tick.
            // Set this false only for the direct calls below, then restore it in finally.
            world.freeze = false;
            for (int i = 0; i < stepCount; i++)
            {
                world.Tick();
            }
        }
        finally
        {
            world.freeze = wasFrozen;
        }

        DevConsole.Print($"Stepped simulation by {stepCount} tick{(stepCount == 1 ? string.Empty : "s")}.");
        return true;
    }

    private static string FormatTickStatus(VoxelisXWorld world)
    {
        float tps = world.targetTPS;
        string dt = tps > 0f ? $"{1000f / tps:F2} ms" : "Time.deltaTime";
        return $"Simulation is {(world.freeze ? "FROZEN" : "RUNNING")}. Target TPS: {tps:0.###} (fixed dt = {dt}).";
    }

    private static VoxelisXWorld RequireWorld()
    {
        VoxelisXWorld world = World;
        if (world == null)
        {
            DevConsole.PrintError("No VoxelisXWorld found in the scene.");
        }

        return world;
    }

    private static string ResolvePath(string[] args, string verb)
    {
        if (args.Length == 0 || string.IsNullOrWhiteSpace(args[0]))
        {
            DevConsole.PrintError($"Usage: /{verb} <path.vxw>");
            return null;
        }

        string raw = args[0];
        if (!raw.EndsWith(".vxw", StringComparison.OrdinalIgnoreCase))
        {
            raw += ".vxw";
        }

        string full = Path.IsPathRooted(raw)
            ? raw
            : Path.Combine(SavesRoot(), raw);

        return Path.GetFullPath(full);
    }

    /// <summary>
    /// Root folder for relative save/load paths: a "saves" directory next to the game.
    /// <c>Application.dataPath</c> is <c>&lt;exeDir&gt;/&lt;Product&gt;_Data</c> in a built player and
    /// <c>&lt;projectRoot&gt;/Assets</c> in the editor, so its parent is the executable's folder in a
    /// build and the project root in the editor — giving <c>&lt;exeDir&gt;/saves</c> when shipped and
    /// <c>&lt;projectRoot&gt;/saves</c> during editor play. Falls back to persistentDataPath if the
    /// parent can't be resolved for any reason.
    /// </summary>
    private static string SavesRoot()
    {
        DirectoryInfo parent = Directory.GetParent(Application.dataPath);
        string root = parent != null ? parent.FullName : Application.persistentDataPath;
        return Path.Combine(root, "saves");
    }
}
