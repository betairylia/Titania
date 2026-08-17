using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace Titania.Interaction
{
    /// <summary>
    /// The stamp patterns the break/place tool can apply. Sizes are diameters (full extent), so
    /// size 1 is always a single voxel and every shape degenerates to the classic one-block cursor.
    /// </summary>
    public enum CursorShapeKind
    {
        /// <summary>A run of voxels along the hit face normal — a drill when breaking, a tower when placing.</summary>
        Line,

        /// <summary>A filled disc lying in the hit face plane.</summary>
        Circle,

        /// <summary>A filled square lying in the hit face plane.</summary>
        Quad,

        /// <summary>A filled cube centred on the cursor voxel.</summary>
        Box,

        /// <summary>A filled ball centred on the cursor voxel.</summary>
        Sphere
    }

    /// <summary>
    /// Global cursor-shape state for the Titania interaction tools, plus the voxel generator that
    /// turns (shape, size, hit voxel, hit normal) into a set of entity-local voxel positions.
    ///
    /// The state is static because three unrelated owners read and write it — the ray-cast tool
    /// (Alt/Ctrl + wheel), the dev console (<c>/cursor-shape</c>), and the HUD — and none of them
    /// is a natural parent for the others. <see cref="Changed"/> lets those owners refresh without
    /// polling.
    ///
    /// Nothing here allocates per call: <see cref="Generate"/> fills a caller-owned list.
    /// </summary>
    public static class CursorShape
    {
        /// <summary>Smallest cursor size. One voxel — the classic single-block cursor.</summary>
        public const int MinSize = 1;

        /// <summary>
        /// Largest cursor size. A Box at this size stamps 8000 voxels in one click, which is already
        /// far past comfortable; the cap exists to keep a mis-scrolled wheel from freezing the game.
        /// </summary>
        public const int MaxSize = 20;

        /// <summary>Cycle order for Ctrl + wheel and for <c>/cursor-shape list</c>.</summary>
        public static readonly CursorShapeKind[] AllKinds =
        {
            CursorShapeKind.Line,
            CursorShapeKind.Circle,
            CursorShapeKind.Quad,
            CursorShapeKind.Box,
            CursorShapeKind.Sphere
        };

        private static CursorShapeKind kind = CursorShapeKind.Quad;
        private static int size = 1;

        /// <summary>Raised whenever the shape or the size changes.</summary>
        public static event Action Changed;

        public static CursorShapeKind Kind
        {
            get => kind;
            set
            {
                if (kind == value)
                {
                    return;
                }

                kind = value;
                Changed?.Invoke();
            }
        }

        public static int Size
        {
            get => size;
            set
            {
                int clamped = Mathf.Clamp(value, MinSize, MaxSize);
                if (size == clamped)
                {
                    return;
                }

                size = clamped;
                Changed?.Invoke();
            }
        }

        /// <summary>True when the cursor covers exactly one voxel, whatever the shape is.</summary>
        public static bool IsSingleVoxel => size <= 1;

        // Static state survives play-mode entry when domain reload is disabled, which would leave a
        // stale shape from the previous session. Reset it before the scene loads.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            kind = CursorShapeKind.Quad;
            size = 1;
            Changed = null;
        }

        /// <summary>Steps the shape forwards (or backwards) through <see cref="AllKinds"/>, wrapping.</summary>
        public static void CycleKind(int offset)
        {
            if (offset == 0)
            {
                return;
            }

            int index = Array.IndexOf(AllKinds, kind);
            if (index < 0)
            {
                index = 0;
            }

            int count = AllKinds.Length;
            Kind = AllKinds[((index + offset) % count + count) % count];
        }

        /// <summary>Grows or shrinks the cursor, clamped to [<see cref="MinSize"/>, <see cref="MaxSize"/>].</summary>
        public static void Resize(int delta)
        {
            Size = size + delta;
        }

        /// <summary>Parses a shape name (case-insensitive, also accepts "square" and "ball").</summary>
        public static bool TryParseKind(string text, out CursorShapeKind parsed)
        {
            parsed = CursorShapeKind.Quad;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            switch (text.Trim().ToLowerInvariant())
            {
                case "line": parsed = CursorShapeKind.Line; return true;
                case "circle": case "disc": case "disk": parsed = CursorShapeKind.Circle; return true;
                case "quad": case "square": parsed = CursorShapeKind.Quad; return true;
                case "box": case "cube": parsed = CursorShapeKind.Box; return true;
                case "sphere": case "ball": parsed = CursorShapeKind.Sphere; return true;
                default: return false;
            }
        }

        /// <summary>Short "Circle 5" label for the HUD and the console.</summary>
        public static string Describe()
        {
            return $"{kind} {size}";
        }

        /// <summary>
        /// Fills <paramref name="into"/> with the entity-local voxel positions the cursor covers.
        /// The list is cleared first.
        /// </summary>
        /// <param name="basePosition">
        /// Anchor voxel. For breaking this is the hit voxel; for placing it is the voxel in front of
        /// the hit face (hit + normal).
        /// </param>
        /// <param name="normal">Hit face normal in entity-local space, pointing out of the surface.</param>
        /// <param name="intoSurface">
        /// True for a break stamp, false for a place stamp. Only <see cref="CursorShapeKind.Line"/>
        /// cares: it runs from the anchor into the surface when breaking and away from it when
        /// placing, so the same size always means "this many voxels deep/tall".
        /// </param>
        public static void Generate(List<int3> into, int3 basePosition, int3 normal, bool intoSurface)
        {
            into.Clear();

            int extent = Mathf.Clamp(size, MinSize, MaxSize);
            int3 axis = math.all(normal == int3.zero) ? new int3(0, 1, 0) : normal;

            if (kind == CursorShapeKind.Line)
            {
                int3 direction = intoSurface ? -axis : axis;
                for (int i = 0; i < extent; i++)
                {
                    into.Add(basePosition + direction * i);
                }

                return;
            }

            // Offsets run over [low, low + extent - 1]. For odd sizes that is symmetric around the
            // anchor; for even sizes the anchor sits on the lower half, and the float centre below
            // keeps the round shapes centred on the true middle of that span rather than on a voxel.
            int low = -((extent - 1) / 2);
            float centre = low + (extent - 1) * 0.5f;
            float radius = extent * 0.5f;
            float radiusSquared = radius * radius;

            if (kind == CursorShapeKind.Circle || kind == CursorShapeKind.Quad)
            {
                GetPlaneAxes(axis, out int3 u, out int3 v);
                bool round = kind == CursorShapeKind.Circle;

                for (int a = 0; a < extent; a++)
                for (int b = 0; b < extent; b++)
                {
                    float du = low + a - centre;
                    float dv = low + b - centre;
                    if (round && du * du + dv * dv > radiusSquared)
                    {
                        continue;
                    }

                    into.Add(basePosition + u * (low + a) + v * (low + b));
                }

                return;
            }

            bool ball = kind == CursorShapeKind.Sphere;
            for (int x = 0; x < extent; x++)
            for (int y = 0; y < extent; y++)
            for (int z = 0; z < extent; z++)
            {
                float dx = low + x - centre;
                float dy = low + y - centre;
                float dz = low + z - centre;
                if (ball && dx * dx + dy * dy + dz * dz > radiusSquared)
                {
                    continue;
                }

                into.Add(basePosition + new int3(low + x, low + y, low + z));
            }
        }

        /// <summary>
        /// Picks the two grid axes that span the plane of a face. <paramref name="normal"/> is always
        /// an axis vector here, so this is a three-way choice, not a general orthonormal basis.
        /// </summary>
        public static void GetPlaneAxes(int3 normal, out int3 u, out int3 v)
        {
            if (math.abs(normal.x) != 0)
            {
                u = new int3(0, 1, 0);
                v = new int3(0, 0, 1);
            }
            else if (math.abs(normal.y) != 0)
            {
                u = new int3(1, 0, 0);
                v = new int3(0, 0, 1);
            }
            else
            {
                u = new int3(1, 0, 0);
                v = new int3(0, 1, 0);
            }
        }
    }
}
