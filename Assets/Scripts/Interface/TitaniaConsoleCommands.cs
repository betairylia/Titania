using System;
using System.IO;
using UnityEngine;
using Voxelis;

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
            "Save the world to a .vxw file (relative paths go to persistentDataPath).",
            "/save <path>");

        DevConsole.RegisterCommand("load", Load,
            "Load a world from a .vxw file.",
            "/load <path>");

        DevConsole.RegisterCommand("tick", Tick,
            "Freeze/run the world sim, or get/set the target TPS (physics stepsize). '/tick freeze' toggles.",
            "/tick freeze|run|status|tps [value]");
    }

    // Resolved lazily at execution time; the world may not exist yet at registration.
    private static VoxelisXWorld World => UnityEngine.Object.FindFirstObjectByType<VoxelisXWorld>();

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
            default:
                DevConsole.PrintError($"Unknown /tick option '{option}'. Use: freeze | run | status | tps [value].");
                return;
        }

        DevConsole.Print(FormatTickStatus(world));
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
            : Path.Combine(Application.persistentDataPath, raw);

        return Path.GetFullPath(full);
    }
}
