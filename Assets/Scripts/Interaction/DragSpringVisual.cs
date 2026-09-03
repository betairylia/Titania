using System;
using UnityEngine;

namespace Titania.Interaction
{
    /// <summary>
    /// A quiet programmer-art spring between the grabbed face and the camera-ray target.
    /// Endpoint rings make both attachment points clear without adding solid geometry.
    /// </summary>
    internal sealed class DragSpringVisual : IDisposable
    {
        private const int SpringSegments = 64;
        private const int RingSegments = 40;
        private const float SpringTurns = 8.0f;

        private readonly GameObject root;
        private readonly Material material;
        private readonly LineRenderer spring;
        private readonly LineRenderer bodyAnchor;
        private readonly LineRenderer targetAnchor;

        public DragSpringVisual(Transform parent)
        {
            root = new GameObject("Drag Spring Visual");
            root.hideFlags = HideFlags.DontSave;
            root.transform.SetParent(parent, false);

            Shader shader = Shader.Find("Sprites/Default");
            material = new Material(shader)
            {
                name = "Drag Spring Visual (Runtime)",
                hideFlags = HideFlags.DontSave
            };

            spring = CreateLine("Spring", new Color(0.52f, 0.82f, 0.86f, 0.62f), 0.025f);
            bodyAnchor = CreateLine("Body Anchor", new Color(0.72f, 0.82f, 0.84f, 0.58f), 0.018f);
            targetAnchor = CreateLine("Target Point", new Color(0.65f, 0.95f, 1.0f, 0.78f), 0.022f);

            bodyAnchor.loop = true;
            targetAnchor.loop = true;
            Hide();
        }

        public void Show()
        {
            if (root != null)
            {
                root.SetActive(true);
            }
        }

        public void Hide()
        {
            if (root != null)
            {
                root.SetActive(false);
            }
        }

        public void Update(Vector3 bodyPoint, Vector3 targetPoint, Camera camera)
        {
            if (root == null || camera == null)
            {
                return;
            }

            Vector3 delta = targetPoint - bodyPoint;
            float length = delta.magnitude;
            Vector3 axis = length > 0.0001f ? delta / length : camera.transform.forward;
            Vector3 side = Vector3.Cross(axis, camera.transform.up);
            if (side.sqrMagnitude < 0.0001f)
            {
                side = Vector3.Cross(axis, camera.transform.right);
            }

            side.Normalize();
            Vector3 coilUp = Vector3.Cross(axis, side).normalized;
            float coilRadius = Mathf.Clamp(length * 0.025f, 0.035f, 0.12f);

            spring.positionCount = SpringSegments + 1;
            for (int i = 0; i <= SpringSegments; i++)
            {
                float t = i / (float)SpringSegments;
                float phase = t * SpringTurns * Mathf.PI * 2.0f;
                float endTaper = Mathf.Sin(t * Mathf.PI);
                Vector3 coilOffset =
                    (side * Mathf.Cos(phase) + coilUp * Mathf.Sin(phase)) *
                    (coilRadius * endTaper);
                spring.SetPosition(i, Vector3.Lerp(bodyPoint, targetPoint, t) + coilOffset);
            }

            float targetDepth = Mathf.Max(0.01f, camera.WorldToScreenPoint(targetPoint).z);
            float targetRadius = Mathf.Clamp(targetDepth * 0.0065f, 0.04f, 0.12f);
            SetRing(targetAnchor, targetPoint, targetRadius, camera.transform.right, camera.transform.up);
            SetRing(bodyAnchor, bodyPoint, targetRadius * 0.62f, camera.transform.right, camera.transform.up);
        }

        public void Dispose()
        {
            if (root != null)
            {
                UnityEngine.Object.Destroy(root);
            }

            if (material != null)
            {
                UnityEngine.Object.Destroy(material);
            }
        }

        private LineRenderer CreateLine(string name, Color color, float width)
        {
            var lineObject = new GameObject(name);
            lineObject.hideFlags = HideFlags.DontSave;
            lineObject.transform.SetParent(root.transform, false);

            var line = lineObject.AddComponent<LineRenderer>();
            line.sharedMaterial = material;
            line.useWorldSpace = true;
            line.startColor = color;
            line.endColor = color;
            line.startWidth = width;
            line.endWidth = width;
            line.numCapVertices = 2;
            line.numCornerVertices = 2;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.textureMode = LineTextureMode.Stretch;
            return line;
        }

        private static void SetRing(
            LineRenderer line,
            Vector3 center,
            float radius,
            Vector3 right,
            Vector3 up)
        {
            line.positionCount = RingSegments;
            for (int i = 0; i < RingSegments; i++)
            {
                float angle = i / (float)RingSegments * Mathf.PI * 2.0f;
                line.SetPosition(
                    i,
                    center + right * (Mathf.Cos(angle) * radius) + up * (Mathf.Sin(angle) * radius));
            }
        }
    }
}
