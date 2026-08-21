using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using Voxelis;
using Voxelis.Utils;

namespace Titania.Teaser
{
    /// <summary>
    /// Turns the plain strings written into a Timeline clip into live scene objects.
    ///
    /// Everything the teaser sequence refers to is named by string rather than by an object
    /// reference, and that is deliberate. Timeline track bindings and ExposedReferences live on the
    /// <c>PlayableDirector</c> component, which is part of the scene — so anything bound while the
    /// game is running is thrown away the moment Play Mode ends. Strings live inside the
    /// <c>TimelineAsset</c>, which is a project asset and survives. That is what makes it safe to
    /// author, retime and re-aim the whole sequence during Play Mode.
    ///
    /// It also solves a second problem: the interesting actors (a ball, a contraption) are spawned
    /// at runtime by a <c>.vxw</c> load, so at author time there is no object to bind to at all.
    /// Their persistent GUID, however, is stable across save/load - so that is the handle we use.
    /// </summary>
    public static class TeaserActors
    {
        private const int GuidHexLength = 32;

        // AllEntities allocates a fresh list per read, so a resolve storm (several clips ticking on
        // one frame) reuses a single snapshot. Cleared whenever the frame changes.
        private static readonly Dictionary<string, VoxelEntity> ResolvedThisFrame = new();
        private static int cacheFrame = -1;

        /// <summary>
        /// Finds a voxel entity by 32-hex-digit persistent GUID, or by GameObject name.
        /// </summary>
        /// <remarks>
        /// Prefer the GUID. A name is convenient while blocking out a shot, but it is not unique and
        /// a <c>/load</c> can rename nothing while changing everything; the GUID is round-tripped
        /// through the save file and stays with the entity.
        /// </remarks>
        public static bool TryResolveEntity(string reference, out VoxelEntity entity)
        {
            return TryResolveEntity(reference, out entity, out _, false);
        }

        /// <summary>
        /// Finds a voxel entity and reports whether a GUID prefix matched more than one entity.
        /// </summary>
        public static bool TryResolveEntity(
            string reference,
            out VoxelEntity entity,
            out bool ambiguousGuidPrefix)
        {
            return TryResolveEntity(reference, out entity, out ambiguousGuidPrefix, true);
        }

        private static bool TryResolveEntity(
            string reference,
            out VoxelEntity entity,
            out bool ambiguousGuidPrefix,
            bool allowGuidPrefix)
        {
            entity = null;
            ambiguousGuidPrefix = false;

            if (string.IsNullOrWhiteSpace(reference))
            {
                return false;
            }

            reference = reference.Trim();

            if (Time.frameCount != cacheFrame)
            {
                ResolvedThisFrame.Clear();
                cacheFrame = Time.frameCount;
            }

            if (!allowGuidPrefix &&
                ResolvedThisFrame.TryGetValue(reference, out entity) &&
                entity != null)
            {
                return true;
            }

            VoxelisXWorld world = UnityEngine.Object.FindFirstObjectByType<VoxelisXWorld>();
            if (world == null)
            {
                return false;
            }

            Guid128 guid = Guid128.Zero;
            string guidPrefix = string.Empty;
            bool hasGuid = !allowGuidPrefix && TryParseGuid(reference, out guid);
            bool hasGuidPrefix = allowGuidPrefix &&
                                 TryNormalizeGuidPrefix(reference, out guidPrefix);

            foreach (VoxelEntity candidate in world.AllEntities)
            {
                if (candidate == null)
                {
                    continue;
                }

                bool match = hasGuidPrefix
                    ? candidate.PersistentGuid.ToString().StartsWith(
                        guidPrefix,
                        StringComparison.OrdinalIgnoreCase)
                    : hasGuid
                        ? candidate.PersistentGuid == guid
                        : string.Equals(candidate.name, reference, StringComparison.OrdinalIgnoreCase);

                if (!match)
                {
                    continue;
                }

                if (hasGuidPrefix && entity != null)
                {
                    entity = null;
                    ambiguousGuidPrefix = true;
                    return false;
                }

                entity = candidate;

                if (hasGuidPrefix)
                {
                    continue;
                }

                ResolvedThisFrame[reference] = candidate;
                return true;
            }

            if (entity == null)
            {
                return false;
            }

            return true;
        }

        private static bool TryNormalizeGuidPrefix(string text, out string prefix)
        {
            prefix = string.Empty;

            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            prefix = text.Replace("-", string.Empty).Trim();
            if (prefix.Length == 0 || prefix.Length > GuidHexLength)
            {
                prefix = string.Empty;
                return false;
            }

            for (int i = 0; i < prefix.Length; i++)
            {
                if (!Uri.IsHexDigit(prefix[i]))
                {
                    prefix = string.Empty;
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Finds a scene Transform by name, searching inactive objects too.
        ///
        /// Drag targets and camera aim points are hand-placed empties, so unlike the voxel entities
        /// they do exist at author time. They are still looked up by name for the same reason: a
        /// name written into the clip survives Play Mode, a binding does not.
        /// </summary>
        public static bool TryResolveTransform(string reference, out Transform result)
        {
            result = null;

            if (string.IsNullOrWhiteSpace(reference))
            {
                return false;
            }

            reference = reference.Trim();

            // Active objects first, which is the common case and much cheaper.
            GameObject direct = GameObject.Find(reference);
            if (direct != null)
            {
                result = direct.transform;
                return true;
            }

            foreach (Transform candidate in
                     UnityEngine.Object.FindObjectsByType<Transform>(
                         FindObjectsInactive.Include,
                         FindObjectsSortMode.None))
            {
                // Case-insensitive, matching how entities resolve. GameObject.Find above already
                // covered the exact match, so this only ever widens the net.
                if (!string.Equals(candidate.name, reference, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                result = candidate;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Parses the 32 hex digits that <see cref="Guid128.ToString"/> writes, in the same
        /// x, y, z, w lane order.
        /// </summary>
        public static bool TryParseGuid(string text, out Guid128 guid)
        {
            guid = Guid128.Zero;

            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            text = text.Replace("-", string.Empty).Trim();
            if (text.Length != GuidHexLength)
            {
                return false;
            }

            uint4 lanes = uint4.zero;
            for (int lane = 0; lane < 4; lane++)
            {
                if (!uint.TryParse(
                        text.Substring(lane * 8, 8),
                        System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out uint value))
                {
                    return false;
                }

                lanes[lane] = value;
            }

            guid = new Guid128(lanes);
            return true;
        }

        /// <summary>Describes an entity the way the console reports it: name plus GUID.</summary>
        public static string Describe(VoxelEntity entity)
        {
            return entity == null
                ? "<none>"
                : $"{entity.name} [{entity.PersistentGuid}]";
        }
    }
}
