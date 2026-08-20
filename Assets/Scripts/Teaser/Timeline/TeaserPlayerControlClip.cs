using System;
using UnityEngine;
using UnityEngine.Playables;

namespace Titania.Teaser
{
    /// <summary>
    /// Hands the camera and the tools to the player, then takes them back.
    ///
    /// In <see cref="TeaserHandoffMode.WaitForKey"/> the director pauses, so what holds the sequence
    /// is the pause, not this clip's length - the player can take as long as they like. Keep the
    /// clip short in that mode: it ends immediately after the resume key, which is exactly when
    /// control should go back.
    ///
    /// A scripted drag started by an earlier clip keeps holding through all of this. The interaction
    /// tool is never disabled, only its player input, precisely so that a held door does not fall
    /// shut the moment the player is given the controls.
    /// </summary>
    [Serializable]
    public sealed class TeaserPlayerControlClip : PlayableAsset
    {
        [Tooltip("WaitForKey pauses the sequence until the resume key. ClipDuration keeps it " +
                 "rolling and takes control back when the clip ends.")]
        [SerializeField] private TeaserHandoffMode mode = TeaserHandoffMode.WaitForKey;

        [Tooltip("HUD groups to show while the player has control, comma-separated. " +
                 "Empty shows nothing.")]
        [SerializeField] private string uiGroups = string.Empty;

        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner)
        {
            var behaviour = new Behaviour
            {
                mode = mode,
                uiGroups = uiGroups
            };

            return ScriptPlayable<Behaviour>.Create(graph, behaviour);
        }

        private sealed class Behaviour : TeaserClipBehaviour
        {
            public TeaserHandoffMode mode;
            public string uiGroups;

            protected override void OnEnterClip()
            {
                Director?.GivePlayerControl(mode, uiGroups);
            }

            protected override void OnExitClip()
            {
                Director?.Resume();
            }
        }
    }
}
