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
            "Freeze (pause) or run the world simulation. '/tick freeze' toggles.",
            "/tick freeze|run|status");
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
            default:
                DevConsole.PrintError($"Unknown /tick option '{option}'. Use: freeze | run | status.");
                return;
        }

        DevConsole.Print($"Simulation is {(world.freeze ? "FROZEN" : "RUNNING")}.");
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
