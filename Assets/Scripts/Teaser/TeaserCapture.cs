using System.Collections;
using System.IO;
using System.Text;
using UnityEngine;
using Voxelis;

namespace Titania.Teaser
{
    /// <summary>
    /// Offline frame capture: writes one PNG per frame and lets you encode them afterwards.
    ///
    /// The point is <see cref="Time.captureFramerate"/>. With it set, Unity stops following the
    /// clock: every frame advances time by exactly 1/fps no matter how long the frame really took.
    /// A frame that needs half a second to ray trace still counts as one frame. So the video is
    /// smooth at any render cost, no frame is ever dropped, and two takes of the same sequence come
    /// out identical - which is what makes a re-take worth doing.
    ///
    /// It also lines the three clocks up. The world runs exactly one tick per rendered frame
    /// (<c>VoxelisXWorld.Update</c>), Timeline advances on game time, and the video advances one
    /// frame - all driven by the same synthetic step.
    ///
    /// Do not point OBS or ShadowPlay at a build that is capturing this way. Those record real time,
    /// and real time is exactly what this switches off; the result would run at the wrong speed.
    /// </summary>
    public sealed class TeaserCapture : MonoBehaviour
    {
        [Header("Capture")]
        [Tooltip("Frames per second of the finished video, and the fixed step every frame advances.")]
        [SerializeField, Min(1)] private int captureFrameRate = 60;

        [Tooltip("Multiplies the captured resolution, e.g. 2 renders a 1080p window at 4K. " +
                 "Costs render time only - which offline capture does not care about.")]
        [SerializeField, Range(1, 4)] private int superSize = 1;

        [Tooltip("Folder for the frames. A relative path goes next to the game, in the same place " +
                 "the saves folder lives: the project root in the editor, the exe folder in a build.")]
        [SerializeField] private string outputDirectory = "capture";

        [Tooltip("Subfolder name for this take. A take that already has frames is not overwritten; " +
                 "a numeric suffix is added instead.")]
        [SerializeField] private string takeName = "teaser";

        [Tooltip("Begin capturing as soon as the scene starts. Usually off: start the capture with " +
                 "the hotkey once the shot is set up.")]
        [SerializeField] private bool captureOnStart;

        [Header("Simulation")]
        [Tooltip("Set the world's tick rate to the capture frame rate, so one simulated second " +
                 "equals one video second.\n\n" +
                 "Off by default on purpose. The world advances one tick per frame at a fixed " +
                 "dt of 1/targetTPS, so what you author in the editor already depends on the " +
                 "editor frame cap. Leaving this off, and capturing at that same frame rate, " +
                 "reproduces the motion you authored. Turning it on gives real-time-correct " +
                 "physics that will not match your blocking.")]
        [SerializeField] private bool matchWorldTickRate;

        private bool capturing;
        private bool paused;
        private int frameIndex;
        private int skippedFrames;
        private string takeDirectory;
        private Texture2D readbackTexture;
        private Coroutine captureLoop;
        private int previousCaptureFrameRate;
        private float previousTargetTps = -1.0f;

        /// <summary>True while frames are being written (even if currently paused).</summary>
        public bool IsCapturing => capturing;

        /// <summary>Frames written so far in this take.</summary>
        public int FrameCount => frameIndex;

        private void Start()
        {
            if (captureOnStart)
            {
                StartCapture();
            }
        }

        private void OnDisable()
        {
            StopCapture();
        }

        /// <summary>Starts capturing if idle, stops if running. Bound to a hotkey by the director.</summary>
        public void Toggle()
        {
            if (capturing)
            {
                StopCapture();
            }
            else
            {
                StartCapture();
            }
        }

        /// <summary>
        /// Holds the capture without ending the take. Used while the player has control: the
        /// interactive part would otherwise be recorded at the capture frame rate, which feels
        /// like slow motion to whoever is playing it.
        /// </summary>
        public void SetPaused(bool value)
        {
            if (!capturing || paused == value)
            {
                return;
            }

            paused = value;

            // Real time comes back while paused, so the player segment is playable. The gap this
            // leaves in the frame numbering is reported when the take ends.
            Time.captureFramerate = value ? 0 : captureFrameRate;

            Debug.Log(value
                ? $"[capture] paused at frame {frameIndex}"
                : $"[capture] resumed at frame {frameIndex}");
        }

        public void StartCapture()
        {
            if (capturing)
            {
                return;
            }

            takeDirectory = CreateTakeDirectory();
            Directory.CreateDirectory(takeDirectory);

            frameIndex = 0;
            skippedFrames = 0;
            paused = false;
            capturing = true;

            previousCaptureFrameRate = Time.captureFramerate;
            Time.captureFramerate = captureFrameRate;

            if (matchWorldTickRate)
            {
                VoxelisXWorld world = FindFirstObjectByType<VoxelisXWorld>();
                if (world != null)
                {
                    previousTargetTps = world.targetTPS;
                    world.targetTPS = captureFrameRate;
                }
            }

            captureLoop = StartCoroutine(CaptureFrames());

            string message = $"[capture] recording to {takeDirectory} at {captureFrameRate} fps";
            Debug.Log(message);
            DevConsole.Print(message);
        }

        public void StopCapture()
        {
            if (!capturing)
            {
                return;
            }

            capturing = false;
            paused = false;

            if (captureLoop != null)
            {
                StopCoroutine(captureLoop);
                captureLoop = null;
            }

            Time.captureFramerate = previousCaptureFrameRate;

            if (previousTargetTps >= 0.0f)
            {
                VoxelisXWorld world = FindFirstObjectByType<VoxelisXWorld>();
                if (world != null)
                {
                    world.targetTPS = previousTargetTps;
                }

                previousTargetTps = -1.0f;
            }

            if (readbackTexture != null)
            {
                Destroy(readbackTexture);
                readbackTexture = null;
            }

            if (frameIndex > 0)
            {
                WriteEncodeScript();
            }

            string message = skippedFrames > 0
                ? $"[capture] {frameIndex} frames written to {takeDirectory} " +
                  $"({skippedFrames} frames skipped while paused - that part of the take is missing)"
                : $"[capture] {frameIndex} frames written to {takeDirectory}";

            Debug.Log(message);
            DevConsole.Print(message);
        }

        private IEnumerator CaptureFrames()
        {
            var endOfFrame = new WaitForEndOfFrame();

            while (capturing)
            {
                yield return endOfFrame;

                if (paused)
                {
                    skippedFrames++;
                    continue;
                }

                WriteFrame();
            }
        }

        private void WriteFrame()
        {
            if (superSize > 1)
            {
                // ScreenCapture renders its own supersampled frame; slower, but it is the only way
                // to get above window resolution, and offline capture has the time to spare.
                ScreenCapture.CaptureScreenshot(FramePath(frameIndex), superSize);
                frameIndex++;
                return;
            }

            int width = Screen.width;
            int height = Screen.height;

            if (readbackTexture == null ||
                readbackTexture.width != width ||
                readbackTexture.height != height)
            {
                if (readbackTexture != null)
                {
                    Destroy(readbackTexture);
                }

                readbackTexture = new Texture2D(width, height, TextureFormat.RGB24, false);
            }

            // Synchronous readback and encode, on purpose. Both stall the frame, and with
            // Time.captureFramerate on, a stalled frame costs wall-clock time only - not a dropped
            // frame, and not a hitch in the finished video.
            readbackTexture.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
            readbackTexture.Apply(false);

            File.WriteAllBytes(FramePath(frameIndex), readbackTexture.EncodeToPNG());
            frameIndex++;
        }

        private string FramePath(int index)
        {
            return Path.Combine(takeDirectory, $"frame_{index:D6}.png");
        }

        private string CreateTakeDirectory()
        {
            string root = Path.IsPathRooted(outputDirectory)
                ? outputDirectory
                : Path.Combine(GameRoot(), outputDirectory);

            string safeTake = string.IsNullOrWhiteSpace(takeName) ? "take" : takeName.Trim();
            string candidate = Path.Combine(root, safeTake);

            // Never write into a folder that already holds frames: a re-take should not interleave
            // with the one before it.
            int suffix = 1;
            while (Directory.Exists(candidate) && Directory.GetFiles(candidate, "*.png").Length > 0)
            {
                candidate = Path.Combine(root, $"{safeTake}_{suffix:D2}");
                suffix++;
            }

            return Path.GetFullPath(candidate);
        }

        // Same convention as the saves folder: the project root in the editor, the exe folder in a
        // build. Frames land beside the game, not inside Assets, so Unity never imports them.
        private static string GameRoot()
        {
            DirectoryInfo parent = Directory.GetParent(Application.dataPath);
            return parent != null ? parent.FullName : Application.persistentDataPath;
        }

        private void WriteEncodeScript()
        {
            var script = new StringBuilder();
            script.AppendLine("@echo off");
            script.AppendLine("rem Encodes the captured frames next to this script.");
            script.AppendLine("rem Needs ffmpeg on PATH.");
            script.AppendLine("cd /d \"%~dp0\"");

            // The percent must be doubled: a batch file expands %0 to its own path, which turns
            // frame_%06d.png into a filename containing the script itself. And frames are numbered
            // from zero, while the image2 demuxer cannot be relied on to start there.
            script.AppendLine(
                $"ffmpeg -y -framerate {captureFrameRate} -start_number 0 -i frame_%%06d.png " +
                "-c:v libx264 -preset slow -crf 14 -pix_fmt yuv420p teaser.mp4");
            script.AppendLine("pause");

            File.WriteAllText(Path.Combine(takeDirectory, "encode.cmd"), script.ToString());
        }
    }
}
