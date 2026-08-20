using System;
using UnityEngine;
using UnityEngine.Playables;

namespace Titania.Teaser
{
    /// <summary>
    /// Shows a chosen set of HUD groups for the length of the clip, and hides the rest.
    ///
    /// The drag spring and its anchor rings are not HUD. They are world-space line renderers created
    /// by the interaction tool, so hiding the interface here never hides them - a shot can run with
    /// a completely clean screen and still show the spring holding the door.
    /// </summary>
    [Serializable]
    public sealed class TeaserUiVisibilityClip : PlayableAsset
    {
        [Tooltip("HUD group names to show, comma-separated. Empty shows nothing - a clean shot.")]
        [SerializeField] private string groups = string.Empty;

        [Tooltip("Show the 3D voxel cursor during this clip. Off for camera shots.")]
        [SerializeField] private bool showVoxelCursor;

        [Tooltip("Groups to restore when the clip ends. Leave empty to keep this clip's state.")]
        [SerializeField] private string groupsOnEnd = string.Empty;

        [Tooltip("Apply groupsOnEnd when the clip ends. Off leaves the screen as this clip left it.")]
        [SerializeField] private bool restoreOnEnd;

        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner)
        {
            var behaviour = new Behaviour
            {
                groups = groups,
                showVoxelCursor = showVoxelCursor,
                groupsOnEnd = groupsOnEnd,
                restoreOnEnd = restoreOnEnd
            };

            return ScriptPlayable<Behaviour>.Create(graph, behaviour);
        }

        private sealed class Behaviour : TeaserClipBehaviour
        {
            public string groups;
            public bool showVoxelCursor;
            public string groupsOnEnd;
            public bool restoreOnEnd;

            protected override void OnEnterClip()
            {
                Director?.SetUiGroups(groups);
                Director?.SetVoxelCursorVisible(showVoxelCursor);
            }

            protected override void OnExitClip()
            {
                if (restoreOnEnd)
                {
                    Director?.SetUiGroups(groupsOnEnd);
                }
            }
        }
    }
}
