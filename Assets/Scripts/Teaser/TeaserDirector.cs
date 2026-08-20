using System;
using System.Collections.Generic;
using Titania.Interaction;
using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.Playables;
using Voxelis;

namespace Titania.Teaser
{
    /// <summary>How a shot that hands control to the player decides when to take it back.</summary>
    public enum TeaserHandoffMode
    {
        /// <summary>Pause the sequence and wait for the resume key. Use for "player does a thing".</summary>
        WaitForKey,

        /// <summary>Keep the sequence rolling; control returns when the clip ends.</summary>
        ClipDuration
    }

    /// <summary>
    /// The hub the Timeline clips talk to, and the only place that knows the teaser's runtime state.
    ///
    /// Clips are deliberately thin. They are serialized into the <c>TimelineAsset</c> - the part
    /// that survives Play Mode - and they carry nothing but strings and numbers. Every reference to
    /// a live object is resolved here, through <see cref="TeaserActors"/>, at the moment the clip
    /// fires. Nothing in the sequence holds a scene reference, so nothing in the sequence breaks
    /// when Play Mode ends.
    /// </summary>
    [RequireComponent(typeof(PlayableDirector))]
    public sealed class TeaserDirector : MonoBehaviour
    {
        /// <summary>A named time in the sequence, for jumping between takes without a rebuild.</summary>
        [Serializable]
        public sealed class ShotCue
        {
            [Tooltip("Shown in the log when you jump to it.")]
            public string name = "Shot";

            [Tooltip("Time in the sequence, in seconds.")]
            public double time;
        }

        [Header("Wiring")]
        [SerializeField] private TeaserControlGate controlGate;
        [SerializeField] private TeaserCapture capture;

        [Header("Handoff")]
        [Tooltip("Key that returns control to the sequence after a WaitForKey shot.")]
        [SerializeField] private KeyCode resumeKey = KeyCode.Space;

        [Tooltip("Pause frame capture while the player has control. The captured video then jumps " +
                 "over the interactive part; record that part as a separate real-time take. " +
                 "Turn off to capture it too - the player will feel the capture frame rate.")]
        [SerializeField] private bool pauseCaptureDuringPlayerControl = true;

        [Header("Shot navigation")]
        [Tooltip("Named times you can jump to while iterating. No rebuild needed.")]
        [SerializeField] private ShotCue[] shots = Array.Empty<ShotCue>();

        [SerializeField] private KeyCode restartKey = KeyCode.F5;
        [SerializeField] private KeyCode previousShotKey = KeyCode.F6;
        [SerializeField] private KeyCode nextShotKey = KeyCode.F7;
        [SerializeField] private KeyCode toggleCaptureKey = KeyCode.F9;

        [Tooltip("Start the sequence automatically on play. Off is usually right while iterating: " +
                 "set the scene up first, then press the restart key.")]
        [SerializeField] private bool playOnStart;

        private PlayableDirector director;
        private bool waitingForResume;
        private int currentShot = -1;

        // Live scripted drags, keyed by the clip-provided name so one clip can end exactly the drag
        // it started, even while another drag is running.
        private readonly Dictionary<string, VoxelEntity> activeDrags =
            new(StringComparer.OrdinalIgnoreCase);

        // Aim proxies, keyed by entity GUID and role. Reused rather than recreated, so re-entering a
        // shot does not litter the hierarchy. They are children of their entity, so a /load that
        // replaces the entity takes its proxies with it.
        private readonly Dictionary<string, Transform> voxelProxies = new();

        /// <summary>The teaser director in the scene, for the Timeline clips to find.</summary>
        public static TeaserDirector Instance { get; private set; }

        /// <summary>True while the sequence is paused waiting for the player to press the key.</summary>
        public bool WaitingForResume => waitingForResume;

        public PlayableDirector Director => director;

        private void Awake()
        {
            Instance = this;
            director = GetComponent<PlayableDirector>();

            if (controlGate == null)
            {
                controlGate = FindFirstObjectByType<TeaserControlGate>();
            }

            if (capture == null)
            {
                capture = FindFirstObjectByType<TeaserCapture>();
            }

            // Game time is what Time.captureFramerate drives, so an offline capture and the
            // sequence advance by the same amount every frame. Anything else would drift.
            director.timeUpdateMode = DirectorUpdateMode.GameTime;
            director.playOnAwake = false;
        }

        private void Start()
        {
            if (playOnStart)
            {
                Restart();
            }
        }

        private void OnDestroy()
        {
            if (Instance == this)
            {
                Instance = null;
            }
        }

        private void Update()
        {
            if (DevConsole.IsOpen)
            {
                return; // console is capturing keyboard input
            }

            if (waitingForResume && Input.GetKeyDown(resumeKey))
            {
                Resume();
            }

            if (Input.GetKeyDown(restartKey))
            {
                Restart();
            }

            if (Input.GetKeyDown(nextShotKey))
            {
                JumpToShot(currentShot + 1);
            }

            if (Input.GetKeyDown(previousShotKey))
            {
                JumpToShot(currentShot - 1);
            }

            if (Input.GetKeyDown(toggleCaptureKey) && capture != null)
            {
                capture.Toggle();
            }
        }

        // ------------------------------------------------------------------ Transport

        /// <summary>Rewinds to the start and plays. Clears any scripted state left by a prior run.</summary>
        public void Restart()
        {
            ReleaseAll();
            director.time = 0.0;
            currentShot = -1;
            director.Play();
            controlGate?.GiveControlToSequence();
            Log("Sequence restarted.");
        }

        /// <summary>Stops the sequence and gives everything back to the player.</summary>
        public void StopSequence()
        {
            ReleaseAll();
            director.Stop();
            controlGate?.GiveControlToPlayer();
            Log("Sequence stopped; player has control.");
        }

        /// <summary>Jumps to a named shot and keeps playing from there.</summary>
        public void JumpToShot(int index)
        {
            if (shots.Length == 0)
            {
                return;
            }

            index = Mathf.Clamp(index, 0, shots.Length - 1);
            ShotCue shot = shots[index];

            ReleaseAll();
            currentShot = index;
            director.time = shot.time;
            director.Play();
            controlGate?.GiveControlToSequence();
            Log($"Shot {index}: {shot.name} @ {shot.time:0.00}s");
        }

        // ------------------------------------------------------------------ Clip API

        /// <summary>Runs console command lines, one per entry, with no console shown.</summary>
        public void RunConsoleCommands(IEnumerable<string> commandLines)
        {
            if (commandLines == null)
            {
                return;
            }

            foreach (string line in commandLines)
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    DevConsole.Run(line.Trim());
                }
            }
        }

        /// <summary>Shows exactly these HUD groups; an empty list means a clean shot.</summary>
        public void SetUiGroups(string groupNames)
        {
            controlGate?.ShowUiGroups(groupNames, showAllWhenEmpty: false);
        }

        /// <summary>Shows or hides the 3D voxel cursor on its own.</summary>
        public void SetVoxelCursorVisible(bool visible)
        {
            controlGate?.SetVoxelCursorVisible(visible);
        }

        /// <summary>
        /// Starts a scripted drag on the entity named by <paramref name="entityReference"/>.
        /// </summary>
        /// <param name="dragKey">
        /// Names this drag so the matching end call can find it. Any string; use one per contraption.
        /// </param>
        /// <param name="targetReference">Scene Transform to pull toward. Empty holds the body still.</param>
        /// <param name="targetOffset">Offset from the target, or from the grab point when there is none.</param>
        /// <param name="anchorReference">
        /// Optional scene Transform marking the point on the body to grab. Empty grabs the centre of
        /// mass, which is the stable choice: it pulls without spinning the body.
        /// </param>
        /// <param name="anchorVoxel">
        /// Optional voxel to grab, in the entity's own local voxel coordinates - the numbers the
        /// engine uses, and the ones a <c>/entity</c> pick reports. Takes priority over
        /// <paramref name="anchorReference"/>.
        ///
        /// This is the precise option, and it is precise in the way that matters: it is expressed in
        /// the body's frame, so it keeps naming the same physical voxel however the body has since
        /// moved or turned. A world-space marker only names the right spot while the body is still
        /// in the pose it was in when you placed the marker.
        /// </param>
        public bool BeginDrag(
            string dragKey,
            string entityReference,
            string targetReference,
            Vector3 targetOffset,
            string anchorReference,
            Vector3Int? anchorVoxel = null)
        {
            TitaniaRayCast rayCast = controlGate != null ? controlGate.RayCast : null;
            if (rayCast == null)
            {
                LogWarning("No TitaniaRayCast in the scene; cannot start a scripted drag.");
                return false;
            }

            if (!TeaserActors.TryResolveEntity(entityReference, out VoxelEntity entity))
            {
                LogWarning($"Drag target entity '{entityReference}' not found.");
                return false;
            }

            Transform target = null;
            if (!string.IsNullOrWhiteSpace(targetReference) &&
                !TeaserActors.TryResolveTransform(targetReference, out target))
            {
                LogWarning($"Drag target transform '{targetReference}' not found; holding in place.");
            }

            Vector3? anchorWorld = null;
            if (anchorVoxel.HasValue)
            {
                // Voxel centres sit at integer + 0.5 in entity-local space, which is the convention
                // the interaction tools already use when they turn a hit into a grab point.
                anchorWorld = entity.transform.TransformPoint(new Vector3(
                    anchorVoxel.Value.x + 0.5f,
                    anchorVoxel.Value.y + 0.5f,
                    anchorVoxel.Value.z + 0.5f));
            }
            else if (!string.IsNullOrWhiteSpace(anchorReference))
            {
                if (TeaserActors.TryResolveTransform(anchorReference, out Transform anchor))
                {
                    anchorWorld = anchor.position;
                }
                else
                {
                    LogWarning($"Drag anchor '{anchorReference}' not found; grabbing centre of mass.");
                }
            }

            if (!rayCast.BeginScriptedDrag(entity, anchorWorld, target, targetOffset, out string message))
            {
                LogWarning($"Scripted drag refused: {message} ({TeaserActors.Describe(entity)})");
                return false;
            }

            activeDrags[dragKey ?? string.Empty] = entity;
            Log($"Drag start '{dragKey}' -> {TeaserActors.Describe(entity)}");
            return true;
        }

        /// <summary>Ends the drag started under this key, if it is still the one being held.</summary>
        public void EndDrag(string dragKey)
        {
            dragKey ??= string.Empty;

            if (!activeDrags.TryGetValue(dragKey, out VoxelEntity entity))
            {
                return;
            }

            activeDrags.Remove(dragKey);

            TitaniaRayCast rayCast = controlGate != null ? controlGate.RayCast : null;
            if (rayCast == null)
            {
                return;
            }

            // Another clip may already hold something else. Only release our own grab.
            if (rayCast.IsScriptedDragging && rayCast.DraggedEntity == entity)
            {
                rayCast.EndScriptedDrag();
                Log($"Drag end '{dragKey}'");
            }
        }

        /// <summary>Freezes or unfreezes an entity by GUID or name.</summary>
        public bool SetFrozen(string entityReference, bool frozen)
        {
            TitaniaRayCast rayCast = controlGate != null ? controlGate.RayCast : null;

            if (!TeaserActors.TryResolveEntity(entityReference, out VoxelEntity entity))
            {
                LogWarning($"Entity '{entityReference}' not found.");
                return false;
            }

            if (rayCast == null)
            {
                // Nothing but the protection rule is tool-specific, so fall back to the flag.
                if (entity.IsProtected && !frozen)
                {
                    return false;
                }

                entity.IsStatic = frozen;
                return true;
            }

            if (!rayCast.SetFrozen(entity, frozen, out string message))
            {
                LogWarning($"Freeze refused: {message} ({TeaserActors.Describe(entity)})");
                return false;
            }

            return true;
        }

        /// <summary>
        /// Points a Cinemachine camera at a runtime entity. The camera is found by GameObject name,
        /// the targets by GUID or name - so this survives a Play Mode edit, unlike a track binding.
        /// </summary>
        /// <param name="followVoxel">
        /// Optional voxel of the follow target to aim at, in that entity's local coordinates.
        /// Cinemachine needs a Transform, so a proxy is parented to the entity at that voxel; it
        /// then inherits the body's motion and rotation, which is what keeps a camera locked to one
        /// spot on a rolling ball rather than to the body's origin.
        /// </param>
        /// <param name="lookAtVoxel">The same, for the look-at target.</param>
        /// <param name="logFailures">
        /// False while a clip is retrying. The target may simply not have streamed in yet, and a
        /// warning per frame would bury the log in the one case where nothing is actually wrong.
        /// </param>
        public bool SetCameraTargets(
            string cameraName,
            string followReference,
            string lookAtReference,
            Vector3Int? followVoxel = null,
            Vector3Int? lookAtVoxel = null,
            bool logFailures = true)
        {
            if (!TeaserActors.TryResolveTransform(cameraName, out Transform cameraTransform) ||
                !cameraTransform.TryGetComponent(out CinemachineCamera cinemachineCamera))
            {
                if (logFailures)
                {
                    LogWarning($"Cinemachine camera '{cameraName}' not found.");
                }

                return false;
            }

            bool complete = true;

            if (!string.IsNullOrWhiteSpace(followReference))
            {
                if (TryResolveAimTarget(followReference, followVoxel, "follow", out Transform follow))
                {
                    cinemachineCamera.Follow = follow;
                }
                else
                {
                    complete = false;
                    if (logFailures)
                    {
                        LogWarning($"Camera follow target '{followReference}' not found; will retry.");
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(lookAtReference))
            {
                if (TryResolveAimTarget(lookAtReference, lookAtVoxel, "lookAt", out Transform lookAt))
                {
                    cinemachineCamera.LookAt = lookAt;
                }
                else
                {
                    complete = false;
                    if (logFailures)
                    {
                        LogWarning($"Camera look-at target '{lookAtReference}' not found; will retry.");
                    }
                }
            }

            return complete;
        }

        /// <summary>
        /// Hands control to the player. In <see cref="TeaserHandoffMode.WaitForKey"/> the sequence
        /// pauses here until the resume key; the pause is what holds, not the clip length, so the
        /// clip itself can be short.
        /// </summary>
        public void GivePlayerControl(TeaserHandoffMode mode, string uiGroups)
        {
            controlGate?.GiveControlToPlayer();
            controlGate?.ShowUiGroups(uiGroups, showAllWhenEmpty: false);

            if (mode != TeaserHandoffMode.WaitForKey)
            {
                return;
            }

            waitingForResume = true;
            director.Pause();

            if (pauseCaptureDuringPlayerControl && capture != null)
            {
                capture.SetPaused(true);
            }

            Log($"Player has control. Press {resumeKey} to continue.");
        }

        /// <summary>Takes control back and resumes the sequence, if it was waiting.</summary>
        public void Resume()
        {
            controlGate?.GiveControlToSequence();

            if (!waitingForResume)
            {
                return;
            }

            waitingForResume = false;

            if (pauseCaptureDuringPlayerControl && capture != null)
            {
                capture.SetPaused(false);
            }

            director.Resume();
            Log("Sequence resumed.");
        }

        /// <summary>
        /// Drops every scripted grab. Called on restart and on jump, so a shot never inherits a
        /// spring left hanging by the previous take.
        /// </summary>
        public void ReleaseAll()
        {
            TitaniaRayCast rayCast = controlGate != null ? controlGate.RayCast : null;
            rayCast?.EndScriptedDrag();
            activeDrags.Clear();
            waitingForResume = false;
        }

        // ------------------------------------------------------------------ Internals

        /// <summary>
        /// Resolves a camera target, optionally pinned to one voxel of an entity.
        /// </summary>
        private bool TryResolveAimTarget(
            string reference,
            Vector3Int? voxel,
            string role,
            out Transform result)
        {
            if (!voxel.HasValue)
            {
                return TryResolveTargetTransform(reference, out result);
            }

            result = null;

            // A voxel coordinate only means anything inside an entity, so a scene-object name is a
            // mistake here rather than something to fall back on.
            if (!TeaserActors.TryResolveEntity(reference, out VoxelEntity entity))
            {
                return false;
            }

            result = GetOrCreateVoxelProxy(entity, voxel.Value, role);
            return true;
        }

        /// <summary>
        /// A child Transform of the entity, sitting at the centre of one voxel.
        ///
        /// Parenting is the whole point: the proxy then moves and turns with the body for free, with
        /// no per-frame work and no chance of lagging a frame behind the physics step.
        /// </summary>
        private Transform GetOrCreateVoxelProxy(VoxelEntity entity, Vector3Int voxel, string role)
        {
            string key = $"{entity.PersistentGuid}:{role}";

            if (!voxelProxies.TryGetValue(key, out Transform proxy) || proxy == null)
            {
                var proxyObject = new GameObject($"Teaser Aim ({entity.name}:{role})")
                {
                    hideFlags = HideFlags.DontSave
                };

                proxy = proxyObject.transform;
                proxy.SetParent(entity.transform, false);
                voxelProxies[key] = proxy;
            }

            // Voxel centres sit at integer + 0.5 in entity-local space. Entity scale is always 1, so
            // the local offset needs no correction.
            proxy.localPosition = new Vector3(voxel.x + 0.5f, voxel.y + 0.5f, voxel.z + 0.5f);
            proxy.localRotation = Quaternion.identity;
            return proxy;
        }

        private static bool TryResolveTargetTransform(string reference, out Transform result)
        {
            result = null;

            if (string.IsNullOrWhiteSpace(reference))
            {
                return false;
            }

            if (TeaserActors.TryResolveEntity(reference, out VoxelEntity entity))
            {
                result = entity.transform;
                return true;
            }

            return TeaserActors.TryResolveTransform(reference, out result);
        }

        private static void Log(string message)
        {
            DevConsole.Print($"[teaser] {message}");
            Debug.Log($"[teaser] {message}");
        }

        private static void LogWarning(string message)
        {
            DevConsole.PrintWarning($"[teaser] {message}");
            Debug.LogWarning($"[teaser] {message}");
        }
    }
}
