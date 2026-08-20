using System;
using System.Collections.Generic;
using System.Globalization;
using Titania.Interaction;
using UnityEngine;
using Voxelis;

namespace Titania.Teaser
{
    /// <summary>
    /// Console commands for building and driving the teaser sequence.
    ///
    /// Two jobs. First, authoring: <c>/entity list</c> is how you get the persistent GUID of the
    /// ball or the contraption, which is what a Timeline clip needs to name it. Second, playback:
    /// every one of these can be called from a <see cref="TeaserConsoleCommandClip"/>, so a shot can
    /// do anything you can type without any new clip code.
    /// </summary>
    public static class TeaserConsoleCommands
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Register()
        {
            DevConsole.RegisterCommand("entity", Entity,
                "List voxel entities with their persistent GUIDs, or freeze/unfreeze one.",
                "/entity list [filter] | freeze <ref> | unfreeze <ref> | info <ref>");

            DevConsole.RegisterCommand("teaser", Teaser,
                "Drive the teaser sequence: transport, scripted drags, and HUD groups.",
                "/teaser play|stop|restart|resume|status | shot <n> | " +
                "drag <key> <entity> [target] [anchor] | release <key> | ui [groups]");

            DevConsole.RegisterCommand("capture", Capture,
                "Offline frame capture. Frames land next to the game, with an encode.cmd beside them.",
                "/capture start|stop|toggle|status");
        }

        // ------------------------------------------------------------------ /entity

        private static void Entity(string[] args)
        {
            string option = args.Length > 0 ? args[0].ToLowerInvariant() : "list";

            switch (option)
            {
                case "list":
                    ListEntities(args.Length > 1 ? args[1] : null);
                    return;

                case "freeze":
                case "unfreeze":
                    SetFrozen(args, option == "freeze");
                    return;

                case "info":
                    EntityInfo(args);
                    return;

                default:
                    DevConsole.PrintError(
                        $"Unknown /entity option '{option}'. Use: list | freeze | unfreeze | info.");
                    return;
            }
        }

        private static void ListEntities(string filter)
        {
            VoxelisXWorld world = World;
            if (world == null)
            {
                DevConsole.PrintError("No VoxelisXWorld in the scene.");
                return;
            }

            List<VoxelEntity> entities = world.AllEntities;
            int shown = 0;

            DevConsole.Print("Entities (GUID  state  name):");

            foreach (VoxelEntity entity in entities)
            {
                if (entity == null)
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(filter) &&
                    entity.name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                string state = entity.IsProtected
                    ? "protected"
                    : entity.IsStatic ? "frozen" : "moving";

                DevConsole.Print($"  {entity.PersistentGuid}  {state,-9}  {entity.name}");
                shown++;
            }

            DevConsole.Print(shown == entities.Count
                ? $"{shown} entities."
                : $"{shown} of {entities.Count} entities.");
        }

        private static void EntityInfo(string[] args)
        {
            if (!RequireEntity(args, 1, out VoxelEntity entity))
            {
                return;
            }

            Transform t = entity.transform;
            DevConsole.Print($"{entity.name}");
            DevConsole.Print($"  guid      {entity.PersistentGuid}");
            DevConsole.Print($"  state     {(entity.IsStatic ? "frozen" : "moving")}" +
                             $"{(entity.IsProtected ? " (protected)" : string.Empty)}");
            DevConsole.Print($"  position  {t.position.x:0.00}, {t.position.y:0.00}, {t.position.z:0.00}");
        }

        private static void SetFrozen(string[] args, bool frozen)
        {
            if (!RequireEntity(args, 1, out VoxelEntity entity))
            {
                return;
            }

            TitaniaRayCast rayCast = UnityEngine.Object.FindFirstObjectByType<TitaniaRayCast>();

            if (rayCast == null)
            {
                if (entity.IsProtected && !frozen)
                {
                    DevConsole.PrintError($"{entity.name} is protected and cannot be unfrozen.");
                    return;
                }

                entity.IsStatic = frozen;
                DevConsole.Print($"{entity.name} is now {(frozen ? "frozen" : "moving")}.");
                return;
            }

            if (!rayCast.SetFrozen(entity, frozen, out string message))
            {
                DevConsole.PrintError($"{message}: {entity.name}");
                return;
            }

            DevConsole.Print($"{entity.name}: {message}");
        }

        // ------------------------------------------------------------------ /teaser

        private static void Teaser(string[] args)
        {
            TeaserDirector director = TeaserDirector.Instance;
            if (director == null)
            {
                DevConsole.PrintError("No TeaserDirector in the scene.");
                return;
            }

            string option = args.Length > 0 ? args[0].ToLowerInvariant() : "status";

            switch (option)
            {
                case "play":
                case "restart":
                    director.Restart();
                    return;

                case "stop":
                    director.StopSequence();
                    return;

                case "resume":
                    director.Resume();
                    return;

                case "shot":
                    if (args.Length < 2 ||
                        !int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
                    {
                        DevConsole.PrintError("Usage: /teaser shot <n>");
                        return;
                    }

                    director.JumpToShot(index);
                    return;

                case "drag":
                {
                    if (args.Length < 3)
                    {
                        DevConsole.PrintError(
                            "Usage: /teaser drag <key> <entity> [target] [anchor|x,y,z]");
                        return;
                    }

                    // An anchor written as three numbers is a voxel in the entity's local space;
                    // anything else is the name of a scene Transform.
                    string anchor = args.Length > 4 ? args[4] : null;
                    Vector3Int? anchorVoxel = TryParseVoxel(anchor, out Vector3Int voxel)
                        ? voxel
                        : (Vector3Int?)null;

                    director.BeginDrag(
                        args[1],
                        args[2],
                        args.Length > 3 ? args[3] : null,
                        Vector3.zero,
                        anchorVoxel.HasValue ? null : anchor,
                        anchorVoxel);
                    return;
                }

                case "release":
                    if (args.Length < 2)
                    {
                        DevConsole.PrintError("Usage: /teaser release <key>");
                        return;
                    }

                    director.EndDrag(args[1]);
                    return;

                case "ui":
                    director.SetUiGroups(args.Length > 1 ? string.Join(",", args, 1, args.Length - 1) : string.Empty);
                    return;

                case "status":
                    DevConsole.Print(
                        $"Sequence time {director.Director.time:0.00}s, " +
                        $"{(director.Director.state == UnityEngine.Playables.PlayState.Playing ? "playing" : "stopped")}" +
                        $"{(director.WaitingForResume ? ", waiting for the resume key" : string.Empty)}.");
                    return;

                default:
                    DevConsole.PrintError(
                        $"Unknown /teaser option '{option}'. Use: play | stop | restart | resume | " +
                        "shot | drag | release | ui | status.");
                    return;
            }
        }

        // ------------------------------------------------------------------ /capture

        private static void Capture(string[] args)
        {
            TeaserCapture capture = UnityEngine.Object.FindFirstObjectByType<TeaserCapture>();
            if (capture == null)
            {
                DevConsole.PrintError("No TeaserCapture in the scene.");
                return;
            }

            string option = args.Length > 0 ? args[0].ToLowerInvariant() : "status";

            switch (option)
            {
                case "start":
                    capture.StartCapture();
                    return;

                case "stop":
                    capture.StopCapture();
                    return;

                case "toggle":
                    capture.Toggle();
                    return;

                case "status":
                    DevConsole.Print(capture.IsCapturing
                        ? $"Capturing, {capture.FrameCount} frames so far."
                        : "Not capturing.");
                    return;

                default:
                    DevConsole.PrintError(
                        $"Unknown /capture option '{option}'. Use: start | stop | toggle | status.");
                    return;
            }
        }

        // ------------------------------------------------------------------ Shared

        // Resolved at execution time, not registration: the world may not exist yet.
        private static VoxelisXWorld World => UnityEngine.Object.FindFirstObjectByType<VoxelisXWorld>();

        /// <summary>Parses "x,y,z" (commas or spaces) as a local voxel coordinate.</summary>
        private static bool TryParseVoxel(string text, out Vector3Int voxel)
        {
            voxel = Vector3Int.zero;

            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string[] parts = text.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3)
            {
                return false;
            }

            var values = new int[3];
            for (int i = 0; i < 3; i++)
            {
                if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out values[i]))
                {
                    return false;
                }
            }

            voxel = new Vector3Int(values[0], values[1], values[2]);
            return true;
        }

        private static bool RequireEntity(string[] args, int index, out VoxelEntity entity)
        {
            entity = null;

            if (args.Length <= index || string.IsNullOrWhiteSpace(args[index]))
            {
                DevConsole.PrintError("Name an entity by GUID or by name. /entity list shows both.");
                return false;
            }

            if (!TeaserActors.TryResolveEntity(args[index], out entity))
            {
                DevConsole.PrintError($"No entity matches '{args[index]}'.");
                return false;
            }

            return true;
        }
    }
}
