using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace Titania.Interaction
{
    /// <summary>
    /// Identifies what a cursor preview is currently showing. The preview mesh is rebuilt only when
    /// this changes, so turning the camera inside one voxel costs nothing and a 20-wide box stamp
    /// does not re-tessellate every frame.
    /// </summary>
    public readonly struct CursorPreviewKey : IEquatable<CursorPreviewKey>
    {
        private readonly EntityId spaceId;
        private readonly int3 anchor;
        private readonly int3 normal;
        private readonly int mode;
        private readonly int shape;
        private readonly int size;
        private readonly int payloadVersion;
        private readonly int3 orientation;

        /// <param name="orientation">
        /// Anything else that changes the drawn shape but is not implied by the fields above — the
        /// paste preview passes the view-aligned turn here, since that follows the camera.
        /// </param>
        public CursorPreviewKey(
            EntityId spaceId,
            int3 anchor,
            int3 normal,
            int mode,
            CursorShapeKind shape,
            int size,
            int payloadVersion,
            int3 orientation = default)
        {
            this.orientation = orientation;
            this.spaceId = spaceId;
            this.anchor = anchor;
            this.normal = normal;
            this.mode = mode;
            this.shape = (int)shape;
            this.size = size;
            this.payloadVersion = payloadVersion;
        }

        public bool Equals(CursorPreviewKey other)
        {
            return spaceId.Equals(other.spaceId)
                && math.all(anchor == other.anchor)
                && math.all(normal == other.normal)
                && mode == other.mode
                && shape == other.shape
                && size == other.size
                && payloadVersion == other.payloadVersion
                && math.all(orientation == other.orientation);
        }

        public override bool Equals(object obj) => obj is CursorPreviewKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = spaceId.GetHashCode();
                hash = hash * 397 ^ anchor.GetHashCode();
                hash = hash * 397 ^ normal.GetHashCode();
                hash = hash * 397 ^ mode;
                hash = hash * 397 ^ shape;
                hash = hash * 397 ^ size;
                hash = hash * 397 ^ payloadVersion;
                hash = hash * 397 ^ orientation.GetHashCode();
                return hash;
            }
        }
    }

    /// <summary>
    /// Draws the set of voxels an interaction tool is about to affect.
    ///
    /// This replaces the engine's single-cube "PlayerSelection" marker, which cannot describe a
    /// shaped stamp or a pasted entity. Every marked voxel becomes an unfilled wireframe cube;
    /// faces shared with another marked voxel are dropped, so a solid stamp reads as one hull with
    /// the voxel grid drawn on it, and the world stays visible straight through it.
    ///
    /// The whole preview is one mesh with one material and one draw call. It is rebuilt only when
    /// the <see cref="CursorPreviewKey"/> changes; between rebuilds the object just follows the
    /// target entity's transform, so previews stay glued to moving bodies.
    ///
    /// Typical use per frame:
    /// <code>
    /// if (preview.BeginIfChanged(key)) { preview.Add(...); preview.Build(); }
    /// preview.Show(entity.transform);
    /// </code>
    /// </summary>
    public sealed class VoxelCursorPreview : IDisposable
    {
        // Cubes are drawn very slightly oversized so a break preview sitting exactly inside solid
        // voxels does not z-fight with the surface it is highlighting.
        private const float HalfExtent = 0.504f;

        // Faces are drawn as an outline only — no fill. A filled hull reads as frosted glass and
        // hides the world behind it; an outline keeps the stamp legible over any terrain.
        // This is the inner edge of that outline, as a fraction of the face.
        private const float FrameInnerScale = 0.90f;

        private static readonly int3[] FaceNormals =
        {
            new int3(1, 0, 0), new int3(-1, 0, 0),
            new int3(0, 1, 0), new int3(0, -1, 0),
            new int3(0, 0, 1), new int3(0, 0, -1)
        };

        private readonly GameObject root;
        private readonly Mesh mesh;
        private readonly Material material;

        private readonly List<Vector3> vertices = new();
        private readonly List<Color32> colors = new();
        private readonly List<int> triangles = new();
        private readonly List<Cell> cells = new();
        private readonly HashSet<int3> filled = new();

        private CursorPreviewKey currentKey;
        private bool hasKey;
        private bool linearColorSpace;

        private readonly struct Cell
        {
            public readonly int3 Position;
            public readonly Color Color;

            public Cell(int3 position, Color color)
            {
                Position = position;
                Color = color;
            }
        }

        public VoxelCursorPreview(Transform parent)
        {
            linearColorSpace = QualitySettings.activeColorSpace == ColorSpace.Linear;

            root = new GameObject("Voxel Cursor Preview") { hideFlags = HideFlags.DontSave };
            root.transform.SetParent(parent, false);

            mesh = new Mesh
            {
                name = "Voxel Cursor Preview (Runtime)",
                hideFlags = HideFlags.DontSave,
                indexFormat = IndexFormat.UInt32
            };
            mesh.MarkDynamic();

            material = new Material(LoadShader())
            {
                name = "Voxel Cursor Preview (Runtime)",
                hideFlags = HideFlags.DontSave
            };

            MeshFilter meshFilter = root.AddComponent<MeshFilter>();
            meshFilter.sharedMesh = mesh;

            MeshRenderer meshRenderer = root.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterial = material;
            meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
            meshRenderer.receiveShadows = false;
            meshRenderer.lightProbeUsage = LightProbeUsage.Off;
            meshRenderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            meshRenderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;

            root.SetActive(false);
        }

        private static Shader LoadShader()
        {
            // Kept in Resources so it survives shader stripping in a player build: nothing in a
            // scene references it, the material is built here at runtime.
            Shader shader = Resources.Load<Shader>("VoxelCursorPreview");
            if (shader == null)
            {
                Debug.LogWarning(
                    "VoxelCursorPreview shader not found in Resources; falling back to Sprites/Default.");
                shader = Shader.Find("Sprites/Default");
            }

            return shader;
        }

        /// <summary>
        /// Starts a new preview if <paramref name="key"/> differs from what is already built.
        /// Returns true when the caller must re-add every cell and call <see cref="Build"/>.
        /// </summary>
        public bool BeginIfChanged(in CursorPreviewKey key)
        {
            if (hasKey && currentKey.Equals(key))
            {
                return false;
            }

            currentKey = key;
            hasKey = true;
            cells.Clear();
            filled.Clear();
            return true;
        }

        /// <summary>Marks one voxel. Repeats of the same position keep the first colour.</summary>
        public void Add(int3 position, Color color)
        {
            if (!filled.Add(position))
            {
                return;
            }

            cells.Add(new Cell(position, color));
        }

        /// <summary>Tessellates everything added since <see cref="BeginIfChanged"/>.</summary>
        public void Build()
        {
            vertices.Clear();
            colors.Clear();
            triangles.Clear();

            foreach (Cell cell in cells)
            {
                Vector3 centre = new Vector3(cell.Position.x + 0.5f, cell.Position.y + 0.5f, cell.Position.z + 0.5f);
                for (int face = 0; face < FaceNormals.Length; face++)
                {
                    int3 normal = FaceNormals[face];
                    if (filled.Contains(cell.Position + normal))
                    {
                        continue; // interior face: the neighbouring cell hides it
                    }

                    AppendFace(centre, normal, cell.Color);
                }
            }

            mesh.Clear();
            if (vertices.Count > 0)
            {
                mesh.SetVertices(vertices);
                mesh.SetColors(colors);
                mesh.SetTriangles(triangles, 0, true);
            }
        }

        /// <summary>Places the preview in <paramref name="space"/>'s local frame and shows it.</summary>
        public void Show(Transform space)
        {
            if (space == null || vertices.Count == 0)
            {
                Hide();
                return;
            }

            root.transform.SetPositionAndRotation(space.position, space.rotation);
            if (!root.activeSelf)
            {
                root.SetActive(true);
            }
        }

        public void Hide()
        {
            if (root != null && root.activeSelf)
            {
                root.SetActive(false);
            }
        }

        /// <summary>Forces the next <see cref="BeginIfChanged"/> to rebuild, whatever the key is.</summary>
        public void Invalidate()
        {
            hasKey = false;
        }

        public void Dispose()
        {
            if (root != null) UnityEngine.Object.Destroy(root);
            if (mesh != null) UnityEngine.Object.Destroy(mesh);
            if (material != null) UnityEngine.Object.Destroy(material);
        }

        // One face = a flat outline ring, uniform colour, no fill. Eight vertices, eight triangles.
        // Winding is irrelevant: the shader draws both sides so the hull reads the same from inside.
        private void AppendFace(Vector3 centre, int3 normal, Color color)
        {
            Vector3 n = new Vector3(normal.x, normal.y, normal.z);
            Vector3 t = Mathf.Abs(normal.x) != 0 ? Vector3.up : Vector3.right;
            Vector3 b = Vector3.Cross(n, t);

            Vector3 faceCentre = centre + n * HalfExtent;
            Vector3 outerT = t * HalfExtent;
            Vector3 outerB = b * HalfExtent;
            Vector3 innerT = outerT * FrameInnerScale;
            Vector3 innerB = outerB * FrameInnerScale;

            int baseIndex = vertices.Count;

            Color32 line = ToVertexColor(color);

            vertices.Add(faceCentre - outerT - outerB);
            vertices.Add(faceCentre + outerT - outerB);
            vertices.Add(faceCentre + outerT + outerB);
            vertices.Add(faceCentre - outerT + outerB);
            vertices.Add(faceCentre - innerT - innerB);
            vertices.Add(faceCentre + innerT - innerB);
            vertices.Add(faceCentre + innerT + innerB);
            vertices.Add(faceCentre - innerT + innerB);

            for (int i = 0; i < 8; i++) colors.Add(line);

            for (int corner = 0; corner < 4; corner++)
            {
                int next = (corner + 1) & 3;
                int outerA = baseIndex + corner;
                int outerBIdx = baseIndex + next;
                int innerA = baseIndex + 4 + corner;
                int innerBIdx = baseIndex + 4 + next;

                triangles.Add(outerA);
                triangles.Add(outerBIdx);
                triangles.Add(innerBIdx);
                triangles.Add(outerA);
                triangles.Add(innerBIdx);
                triangles.Add(innerA);
            }
        }

        // Vertex colours reach the shader unconverted, so authored (gamma) colours must be moved to
        // linear here or the preview reads far too bright in a linear-space project.
        private Color32 ToVertexColor(Color color)
        {
            return linearColorSpace ? (Color32)color.linear : (Color32)color;
        }
    }
}
