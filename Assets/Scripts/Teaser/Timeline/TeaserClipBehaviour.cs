using UnityEngine;
using UnityEngine.Playables;

namespace Titania.Teaser
{
    /// <summary>
    /// Shared enter/exit plumbing for the teaser clips.
    ///
    /// Timeline gives a clip <c>OnBehaviourPlay</c> and <c>OnBehaviourPause</c>, but neither means
    /// quite what it looks like. <c>OnBehaviourPause</c> fires both when the clip ends and when the
    /// whole director is paused - and this sequence pauses itself on purpose, every time it hands
    /// control to the player. Treating that pause as "the clip ended" would take the controls
    /// straight back off the player again. So the exit is only run when the graph is still playing,
    /// which is the case that really is the clip ending.
    ///
    /// Entry is driven from <c>ProcessFrame</c> rather than <c>OnBehaviourPlay</c> so that scrubbing
    /// the sequence in the editor, with the game stopped, never fires a shot's side effects.
    /// </summary>
    public abstract class TeaserClipBehaviour : PlayableBehaviour
    {
        private bool entered;

        /// <summary>The teaser hub, or null when the scene has none.</summary>
        protected static TeaserDirector Director => TeaserDirector.Instance;

        public override void ProcessFrame(Playable playable, FrameData info, object playerData)
        {
            if (!Application.isPlaying)
            {
                return;
            }

            if (!entered)
            {
                entered = true;
                OnEnterClip();
            }

            OnUpdateClip(playable, info);
        }

        public override void OnBehaviourPause(Playable playable, FrameData info)
        {
            if (!entered)
            {
                return;
            }

            PlayableGraph graph = playable.GetGraph();
            if (graph.IsValid() && !graph.IsPlaying())
            {
                return; // the director paused, which is not this clip ending
            }

            entered = false;
            OnExitClip();
        }

        /// <summary>Runs once when the clip starts, during playback only.</summary>
        protected virtual void OnEnterClip()
        {
        }

        /// <summary>Runs every frame the clip is active.</summary>
        protected virtual void OnUpdateClip(Playable playable, FrameData info)
        {
        }

        /// <summary>Runs once when the clip ends. Not called for a director pause.</summary>
        protected virtual void OnExitClip()
        {
        }
    }
}
