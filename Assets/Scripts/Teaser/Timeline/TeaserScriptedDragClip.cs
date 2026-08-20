using System;
using UnityEngine;
using UnityEngine.Playables;

namespace Titania.Teaser
{
    /// <summary>
    /// Holds a voxel body with the physics wand for the length of the clip, without the camera.
    ///
    /// A player drag pins the held part to the middle of the screen, because its target point rides
    /// the camera's centre ray. That is the wrong tool for a shot: the camera could never look away.
    /// Here the target is a scene Transform, so the grab and the camera are independent. The camera
    /// can fake the drag for a second, then leave through the door the drag is holding open, and the
    /// spring stays visible on screen the whole time.
    ///
    /// The grab ends with the clip. Make the clip as long as the door needs to stay open.
    /// </summary>
    [Serializable]
    public sealed class TeaserScriptedDragClip : PlayableAsset
    {
        [Tooltip("Entity to grab: its 32-hex persistent GUID, or its GameObject name.")]
        [SerializeField] private string entity = string.Empty;

        [Tooltip("Scene Transform to pull toward. Empty holds the body where it was grabbed.")]
        [SerializeField] private string targetTransform = string.Empty;

        [Tooltip("Offset from the target, in the target's local space. With no target this is a " +
                 "world offset from the grab point - the simple way to script a straight pull.")]
        [SerializeField] private Vector3 targetOffset = Vector3.zero;

        [Tooltip("Scene Transform marking the point on the body to grab. Empty grabs the centre of " +
                 "mass, which pulls without spinning the body.")]
        [SerializeField] private string anchorTransform = string.Empty;

        [Tooltip("Names this grab, so overlapping clips release the right one. One per contraption.")]
        [SerializeField] private string dragKey = "main";

        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner)
        {
            var behaviour = new Behaviour
            {
                entity = entity,
                targetTransform = targetTransform,
                targetOffset = targetOffset,
                anchorTransform = anchorTransform,
                dragKey = dragKey
            };

            return ScriptPlayable<Behaviour>.Create(graph, behaviour);
        }

        private sealed class Behaviour : TeaserClipBehaviour
        {
            public string entity;
            public string targetTransform;
            public Vector3 targetOffset;
            public string anchorTransform;
            public string dragKey;

            protected override void OnEnterClip()
            {
                Director?.BeginDrag(dragKey, entity, targetTransform, targetOffset, anchorTransform);
            }

            protected override void OnExitClip()
            {
                Director?.EndDrag(dragKey);
            }
        }
    }
}
