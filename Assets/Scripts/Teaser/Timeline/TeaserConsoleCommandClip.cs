using System;
using UnityEngine;
using UnityEngine.Playables;

namespace Titania.Teaser
{
    /// <summary>
    /// Runs dev console commands at the start and end of the clip, with no console on screen.
    ///
    /// This is the general-purpose lever of the sequence. Anything already reachable by typing -
    /// <c>/tick run</c>, <c>/gravity off</c>, <c>/load</c>, and the teaser commands themselves - can
    /// be triggered from a shot without new clip code. Reach for a purpose-built clip only when a
    /// shot needs something to last for its duration.
    /// </summary>
    [Serializable]
    public sealed class TeaserConsoleCommandClip : PlayableAsset
    {
        [Tooltip("Command lines run when the clip starts. One per entry; the leading / is optional.")]
        [SerializeField] private string[] onStart = Array.Empty<string>();

        [Tooltip("Command lines run when the clip ends. Use these to undo what onStart set up.")]
        [SerializeField] private string[] onEnd = Array.Empty<string>();

        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner)
        {
            var behaviour = new Behaviour
            {
                onStart = onStart,
                onEnd = onEnd
            };

            return ScriptPlayable<Behaviour>.Create(graph, behaviour);
        }

        private sealed class Behaviour : TeaserClipBehaviour
        {
            public string[] onStart;
            public string[] onEnd;

            protected override void OnEnterClip()
            {
                Director?.RunConsoleCommands(onStart);
            }

            protected override void OnExitClip()
            {
                Director?.RunConsoleCommands(onEnd);
            }
        }
    }
}
