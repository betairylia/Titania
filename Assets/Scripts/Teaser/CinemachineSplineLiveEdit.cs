using System.Collections.Generic;
using Unity.Cinemachine;
using UnityEngine;

namespace Titania.Teaser
{
    /// <summary>
    /// Makes Cinemachine notice spline edits during Play Mode.
    ///
    /// Cinemachine caches a scaled copy of the spline and decides whether to rebuild it with two
    /// checks (<c>SplineSettings.GetCachedSpline</c>). The cheap one catches a different spline, a
    /// changed scale, or a changed knot count. The one that catches a *moved* knot is guarded by
    /// <c>!Application.isPlaying</c>, because comparing every control point each frame is too
    /// expensive to do always. So dragging a knot updates the path in Edit Mode and does nothing in
    /// Play Mode - the stale cache is kept, and the camera keeps flying the old route.
    ///
    /// Cinemachine's own remedy is to call <c>InvalidateCache()</c>, and that is all this does.
    /// Add it beside a spline dolly, cart or roll while you are blocking out a shot.
    ///
    /// Two things to know. The rebuild allocates a native spline copy each frame, so this is an
    /// authoring aid, not something to ship - the body is compiled out of a build entirely. And the
    /// knots themselves are scene state: Play Mode edits are still discarded when you stop, so copy
    /// the SplineContainer component and paste its values back in Edit Mode before you leave.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CinemachineSplineLiveEdit : MonoBehaviour
    {
        [Tooltip("Also refresh spline users on child objects. On by default, since a camera rig " +
                 "often keeps its dolly on a child.")]
        [SerializeField] private bool includeChildren = true;

        private readonly List<ISplineReferencer> referencers = new();

        private void OnEnable()
        {
            Collect();
        }

        private void Update()
        {
#if UNITY_EDITOR
            // Edit Mode already re-checks the knots by itself; only Play Mode needs the nudge.
            if (Application.isPlaying)
            {
                RefreshNow();
            }
#endif
        }

        /// <summary>Forces every spline user here to re-read its spline on the next evaluation.</summary>
        [ContextMenu("Refresh Now")]
        public void RefreshNow()
        {
            // Components can be added or removed while playing, and a stale null in the list would
            // be a per-frame exception rather than a missed refresh.
            if (referencers.Count == 0)
            {
                Collect();
            }

            foreach (ISplineReferencer referencer in referencers)
            {
                if (referencer is Object unityObject && unityObject != null)
                {
                    referencer.SplineSettings.InvalidateCache();
                }
            }
        }

        private void Collect()
        {
            referencers.Clear();

            if (includeChildren)
            {
                GetComponentsInChildren(true, referencers);
            }
            else
            {
                GetComponents(referencers);
            }
        }
    }
}
