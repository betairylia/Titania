using System;
using System.Collections.Generic;
using Titania.Interaction;
using UnityEngine;

namespace Titania.Teaser
{
    /// <summary>
    /// Owns the handover between the player and the sequence: who drives the camera, whether the
    /// tools respond to the mouse, and which pieces of HUD are on screen.
    ///
    /// The gate never disables <see cref="TitaniaRayCast"/> itself. Disabling that component runs
    /// its <c>OnDisable</c>, which tells every tool to drop whatever it is holding - and a scripted
    /// drag has to outlive the moment control is taken away (that is the whole point of the
    /// held-open door). So the tool host stays enabled and only its player input is switched off.
    /// </summary>
    public sealed class TeaserControlGate : MonoBehaviour
    {
        /// <summary>A named set of HUD objects that a shot can ask for by name.</summary>
        [Serializable]
        public sealed class UiGroup
        {
            [Tooltip("Name a Timeline clip uses to ask for this group, e.g. \"crosshair\".")]
            public string name = string.Empty;

            [Tooltip("Objects switched on together when this group is requested.")]
            public GameObject[] objects = Array.Empty<GameObject>();
        }

        [Header("Player")]
        [Tooltip("The interaction tool component. Left enabled at all times; only its input is gated.")]
        [SerializeField] private TitaniaRayCast rayCast;

        [Tooltip("The free camera. Disabled while the sequence drives the camera.")]
        [SerializeField] private FreeCam freeCam;

        [Tooltip("The scroll-wheel block palette. Found automatically if left empty.")]
        [SerializeField] private HandInventory handInventory;

        [Tooltip("The tool switcher. Found automatically if left empty.")]
        [SerializeField] private VoxelInteractionToolInventory toolInventory;

        [Tooltip("Any other player-driven scripts to disable while the sequence has control.\n\n" +
                 "Dropping a GameObject here picks whichever MonoBehaviour on it comes first, which " +
                 "is rarely the one you meant. Drag the component itself instead: grab its header " +
                 "in the Inspector and drop that on the slot.")]
        [SerializeField] private MonoBehaviour[] extraPlayerScripts = Array.Empty<MonoBehaviour>();

        [Header("UI")]
        [Tooltip("Every HUD object the sequence can show or hide, grouped by name. Anything not in " +
                 "a requested group is hidden while the sequence has control.")]
        [SerializeField] private UiGroup[] uiGroups = Array.Empty<UiGroup>();

        [Tooltip("Groups shown when the player has control. Empty means show everything.")]
        [SerializeField] private string[] playerUiGroups = Array.Empty<string>();

        [Header("Behaviour")]
        [Tooltip("Lock and hide the mouse cursor while the player has control, so mouse-look works " +
                 "the moment control lands. Turn off if you prefer the free camera's own C toggle.")]
        [SerializeField] private bool lockCursorOnPlayerControl = true;

        private readonly HashSet<string> activeGroups = new(StringComparer.OrdinalIgnoreCase);
        private bool playerHasControl = true;
        private bool initialised;

        /// <summary>True while the player drives the camera and the tools.</summary>
        public bool PlayerHasControl => playerHasControl;

        /// <summary>The interaction tool, for the clips that drive scripted drags through it.</summary>
        public TitaniaRayCast RayCast => rayCast;

        private void Awake()
        {
            // Serialized references are the fast path; the lookups are a convenience so a scene that
            // has not been wired up yet still behaves sensibly.
            if (rayCast == null)
            {
                rayCast = FindFirstObjectByType<TitaniaRayCast>();
            }

            if (freeCam == null)
            {
                freeCam = FindFirstObjectByType<FreeCam>();
            }

            if (handInventory == null)
            {
                handInventory = FindFirstObjectByType<HandInventory>();
            }

            if (toolInventory == null)
            {
                toolInventory = FindFirstObjectByType<VoxelInteractionToolInventory>();
            }
        }

        private void OnEnable()
        {
            if (!initialised)
            {
                initialised = true;
                GiveControlToPlayer();
            }
        }

        /// <summary>Hands the camera and the tools to the player, and restores the player HUD.</summary>
        public void GiveControlToPlayer()
        {
            SetControl(true);
            ShowUiGroups(playerUiGroups, showAllWhenEmpty: true);

            if (lockCursorOnPlayerControl && freeCam != null)
            {
                freeCam.StartLooking();
            }
        }

        /// <summary>
        /// Takes the camera and the tools away from the player. Any body the player was holding is
        /// released; a scripted drag is untouched.
        /// </summary>
        public void GiveControlToSequence()
        {
            SetControl(false);

            if (freeCam != null)
            {
                freeCam.StopLooking(); // unlock the cursor, and stop mouse-look fighting the shot
            }
        }

        /// <summary>
        /// Shows exactly the named groups and hides every other one.
        /// </summary>
        /// <param name="groupNames">
        /// Group names. A single comma-separated string is accepted too, which is what the Timeline
        /// clips pass.
        /// </param>
        /// <param name="showAllWhenEmpty">
        /// What an empty list means: everything (the player HUD) or nothing (a clean shot).
        /// </param>
        public void ShowUiGroups(IEnumerable<string> groupNames, bool showAllWhenEmpty)
        {
            activeGroups.Clear();

            if (groupNames != null)
            {
                foreach (string entry in groupNames)
                {
                    if (string.IsNullOrWhiteSpace(entry))
                    {
                        continue;
                    }

                    // One clip field can carry several groups: "hud, crosshair".
                    foreach (string part in entry.Split(','))
                    {
                        string trimmed = part.Trim();
                        if (trimmed.Length > 0)
                        {
                            activeGroups.Add(trimmed);
                        }
                    }
                }
            }

            bool showAll = activeGroups.Count == 0 && showAllWhenEmpty;

            foreach (UiGroup group in uiGroups)
            {
                if (group == null || group.objects == null)
                {
                    continue;
                }

                bool visible = showAll || activeGroups.Contains(group.name);
                foreach (GameObject target in group.objects)
                {
                    if (target != null)
                    {
                        target.SetActive(visible);
                    }
                }
            }
        }

        /// <summary>Convenience overload for a single comma-separated field.</summary>
        public void ShowUiGroups(string groupNames, bool showAllWhenEmpty)
        {
            ShowUiGroups(new[] { groupNames }, showAllWhenEmpty);
        }

        /// <summary>Hides or shows the 3D voxel cursor without changing the selected tool.</summary>
        public void SetVoxelCursorVisible(bool visible)
        {
            if (rayCast != null)
            {
                rayCast.CursorPreviewSuppressed = !visible;
            }
        }

        private void SetControl(bool toPlayer)
        {
            playerHasControl = toPlayer;

            if (rayCast != null)
            {
                rayCast.PlayerInputEnabled = toPlayer;
                rayCast.CursorPreviewSuppressed = !toPlayer;
            }

            if (freeCam != null)
            {
                freeCam.enabled = toPlayer;
            }

            if (handInventory != null)
            {
                handInventory.enabled = toPlayer;
            }

            if (toolInventory != null)
            {
                toolInventory.enabled = toPlayer;
            }

            foreach (MonoBehaviour script in extraPlayerScripts)
            {
                if (script != null)
                {
                    script.enabled = toPlayer;
                }
            }
        }
    }
}
