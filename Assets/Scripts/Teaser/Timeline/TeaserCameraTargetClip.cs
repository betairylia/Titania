using System;
using UnityEngine;
using UnityEngine.Playables;

namespace Titania.Teaser
{
    /// <summary>
    /// Aims a Cinemachine camera at an actor that only exists at runtime.
    ///
    /// A ball spawned by a <c>.vxw</c> load cannot be dragged into a camera's Follow field: at
    /// author time there is no object there. This clip resolves it by persistent GUID when the shot
    /// starts and assigns Follow and LookAt then. The camera itself is found by GameObject name, so
    /// no track binding is involved and the whole shot survives being retimed in Play Mode.
    ///
    /// Prefer this over animating the camera transform directly. Leaving the camera under Cinemachine
    /// means handing control back to the player is a blend, not a fight over the same Transform.
    /// </summary>
    [Serializable]
    public sealed class TeaserCameraTargetClip : PlayableAsset
    {
        [Tooltip("GameObject name of the CinemachineCamera to re-aim.")]
        [SerializeField] private string cameraName = string.Empty;

        [Tooltip("What the camera follows: an entity GUID or name, or a scene Transform name. " +
                 "Empty leaves Follow alone.")]
        [SerializeField] private string follow = string.Empty;

        [Tooltip("Follow one voxel of that entity instead of its origin.")]
        [SerializeField] private bool useFollowVoxel;

        [Tooltip("The voxel to follow, in the entity's local coordinates. A proxy is parented there, " +
                 "so it moves and turns with the body.")]
        [SerializeField] private Vector3Int followVoxel;

        [Tooltip("What the camera looks at. Empty leaves LookAt alone.")]
        [SerializeField] private string lookAt = string.Empty;

        [Tooltip("Look at one voxel of that entity instead of its origin.")]
        [SerializeField] private bool useLookAtVoxel;

        [Tooltip("The voxel to look at, in the entity's local coordinates.")]
        [SerializeField] private Vector3Int lookAtVoxel;

        [Tooltip("Re-resolve every frame. Needed only if the target is replaced mid-shot, e.g. by " +
                 "a /load. Costs an entity lookup per frame.")]
        [SerializeField] private bool resolveEveryFrame;

        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner)
        {
            var behaviour = new Behaviour
            {
                cameraName = cameraName,
                follow = follow,
                followVoxel = useFollowVoxel ? followVoxel : null,
                lookAt = lookAt,
                lookAtVoxel = useLookAtVoxel ? lookAtVoxel : null,
                resolveEveryFrame = resolveEveryFrame
            };

            return ScriptPlayable<Behaviour>.Create(graph, behaviour);
        }

        private sealed class Behaviour : TeaserClipBehaviour
        {
            public string cameraName;
            public string follow;
            public Vector3Int? followVoxel;
            public string lookAt;
            public Vector3Int? lookAtVoxel;
            public bool resolveEveryFrame;

            private bool resolved;

            protected override void OnEnterClip()
            {
                resolved = Director != null &&
                           Director.SetCameraTargets(
                               cameraName, follow, lookAt, followVoxel, lookAtVoxel);
            }

            protected override void OnUpdateClip(Playable playable, FrameData info)
            {
                // Retry until it lands: the entity may still be streaming in on the first frame.
                // Quietly, because "not there yet" is the expected case, not a fault.
                if (resolveEveryFrame || !resolved)
                {
                    resolved = Director != null &&
                               Director.SetCameraTargets(
                                   cameraName, follow, lookAt, followVoxel, lookAtVoxel,
                                   logFailures: false);
                }
            }
        }
    }
}
