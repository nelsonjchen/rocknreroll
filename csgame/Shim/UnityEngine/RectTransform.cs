// SPDX-License-Identifier: MIT
using System;

namespace UnityEngine
{
    /// uGUI layout rectangle. Anchors, pivot, anchoredPosition and sizeDelta
    /// are the source of truth; localPosition.xy is derived from them and the
    /// parent rect, and updates anchoredPosition when written directly.
    public sealed class RectTransform : Transform
    {
        public enum Edge { Left, Right, Top, Bottom }
        public enum Axis { Horizontal, Vertical }

        [SerializeField] Vector2 m_AnchorMin = new(0.5f, 0.5f);
        [SerializeField] Vector2 m_AnchorMax = new(0.5f, 0.5f);
        [SerializeField] Vector2 m_AnchoredPosition;
        [SerializeField] Vector2 m_SizeDelta = new(100f, 100f);
        [SerializeField] Vector2 m_Pivot = new(0.5f, 0.5f);
        [NonSerialized] bool syncing;

        public static event Action<RectTransform> reapplyDrivenProperties;

        internal RectTransform() { }

        public Vector2 anchorMin { get => m_AnchorMin; set { m_AnchorMin = value; Relayout(); } }
        public Vector2 anchorMax { get => m_AnchorMax; set { m_AnchorMax = value; Relayout(); } }
        public Vector2 pivot { get => m_Pivot; set { m_Pivot = value; Relayout(); } }
        public Vector2 sizeDelta { get => m_SizeDelta; set { m_SizeDelta = value; Relayout(); } }

        public Vector2 anchoredPosition
        {
            get => m_AnchoredPosition;
            set { m_AnchoredPosition = value; Relayout(); }
        }

        public Vector3 anchoredPosition3D
        {
            get => new(m_AnchoredPosition.x, m_AnchoredPosition.y, localPosition.z);
            set
            {
                m_AnchoredPosition = value;
                SetLocalZ(value.z);
                Relayout();
            }
        }

        public Vector2 offsetMin
        {
            get => m_AnchoredPosition - Vector2.Scale(m_SizeDelta, m_Pivot);
            set => SpanCorners(value, offsetMax);
        }

        public Vector2 offsetMax
        {
            get => m_AnchoredPosition + Vector2.Scale(m_SizeDelta, Vector2.one - m_Pivot);
            set => SpanCorners(offsetMin, value);
        }

        Rect ParentRect => parentInternal is RectTransform parentRect ? parentRect.rect : new Rect(0f, 0f, 0f, 0f);

        public Rect rect
        {
            get
            {
                var parentSize = ParentRect.size;
                var size = Vector2.Scale(parentSize, m_AnchorMax - m_AnchorMin) + m_SizeDelta;
                return new Rect(-m_Pivot.x * size.x, -m_Pivot.y * size.y, size.x, size.y);
            }
        }

        Vector2 AnchorReference()
        {
            var parent = ParentRect;
            var anchor = m_AnchorMin + Vector2.Scale(m_AnchorMax - m_AnchorMin, m_Pivot);
            return parent.min + Vector2.Scale(parent.size, anchor);
        }

        void SetLocalZ(float z)
        {
            var p = localPosition;
            if (p.z == z) return;
            syncing = true;
            localPosition = new Vector3(p.x, p.y, z);
            syncing = false;
        }

        /// Recompute the derived localPosition and propagate size changes.
        internal void Relayout()
        {
            var reference = parentInternal is RectTransform ? AnchorReference() : Vector2.zero;
            var p = localPosition;
            syncing = true;
            localPosition = new Vector3(reference.x + m_AnchoredPosition.x, reference.y + m_AnchoredPosition.y, p.z);
            syncing = false;
            NotifyDimensions();
            foreach (var child in children)
                if (child is RectTransform rt) rt.Relayout();
        }

        void NotifyDimensions()
        {
            var go = gameObject;
            if (go == null) return;
            foreach (var c in go.components)
                if (c is MonoBehaviour b && !b.destroyed && b.lifecycle != null) Lifecycle.Safe(b.lifecycle.messages.OnRectTransformDimensionsChange, b);
        }

        internal override void LocalPositionWritten()
        {
            if (syncing) return;
            var reference = parentInternal is RectTransform ? AnchorReference() : Vector2.zero;
            var p = localPosition;
            m_AnchoredPosition = new Vector2(p.x - reference.x, p.y - reference.y);
        }

        // Reparenting keeps localPosition (world-stays already adjusted it),
        // so anchoredPosition follows it; children see the new parent size.
        internal override void ParentAssigned()
        {
            LocalPositionWritten();
            NotifyDimensions();
            foreach (var child in children)
                if (child is RectTransform rt) rt.Relayout();
        }

        public void GetLocalCorners(Vector3[] fourCornersArray)
        {
            var r = rect;
            fourCornersArray[0] = new Vector3(r.xMin, r.yMin, 0f);
            fourCornersArray[1] = new Vector3(r.xMin, r.yMax, 0f);
            fourCornersArray[2] = new Vector3(r.xMax, r.yMax, 0f);
            fourCornersArray[3] = new Vector3(r.xMax, r.yMin, 0f);
        }

        public void GetWorldCorners(Vector3[] fourCornersArray)
        {
            GetLocalCorners(fourCornersArray);
            var m = localToWorldMatrix;
            for (var i = 0; i < 4; i++) fourCornersArray[i] = m.MultiplyPoint3x4(fourCornersArray[i]);
        }

        /// Size and place from both corner offsets, in one layout pass.
        void SpanCorners(Vector2 lower, Vector2 upper)
        {
            m_SizeDelta = upper - lower;
            m_AnchoredPosition = lower + Vector2.Scale(m_SizeDelta, m_Pivot);
            Relayout();
        }

        public void SetSizeWithCurrentAnchors(Axis axis, float size)
        {
            int along = axis == Axis.Horizontal ? 0 : 1;
            // The anchors already give a share of the parent; the rest has to come from sizeDelta.
            m_SizeDelta[along] = size - ParentRect.size[along] * (m_AnchorMax[along] - m_AnchorMin[along]);
            Relayout();
        }

        public void SetInsetAndSizeFromParentEdge(Edge edge, float inset, float size)
        {
            int along = edge is Edge.Left or Edge.Right ? 0 : 1;
            bool far = edge is Edge.Right or Edge.Top;
            m_AnchorMin[along] = m_AnchorMax[along] = far ? 1f : 0f;
            m_SizeDelta[along] = size;
            // From the edge inwards: the inset, then the part of the rectangle that lies before its pivot.
            float pivotShare = m_Pivot[along];
            m_AnchoredPosition[along] = far ? -(inset + size * (1f - pivotShare)) : inset + size * pivotShare;
            Relayout();
        }

        public void ForceUpdateRectTransforms() => Relayout();
    }

    public static class RectTransformUtility
    {
        public static bool ScreenPointToLocalPointInRectangle(RectTransform rect, Vector2 screenPoint, Camera cam, out Vector2 localPoint)
        {
            Vector3 world;
            if (cam == null) world = screenPoint;
            else world = cam.ScreenToWorldPoint(new Vector3(screenPoint.x, screenPoint.y, Vector3.Dot(rect.position - cam.transform.position, cam.transform.forward)));
            localPoint = rect.InverseTransformPoint(world);
            return true;
        }

        public static bool RectangleContainsScreenPoint(RectTransform rect, Vector2 screenPoint) => RectangleContainsScreenPoint(rect, screenPoint, null);

        public static bool RectangleContainsScreenPoint(RectTransform rect, Vector2 screenPoint, Camera cam)
        {
            ScreenPointToLocalPointInRectangle(rect, screenPoint, cam, out var local);
            return rect.rect.Contains(local);
        }

        public static Vector2 WorldToScreenPoint(Camera cam, Vector3 worldPoint) =>
            cam == null ? new Vector2(worldPoint.x, worldPoint.y) : (Vector2)cam.WorldToScreenPoint(worldPoint);
    }

    public enum RenderMode { ScreenSpaceOverlay, ScreenSpaceCamera, WorldSpace }

    public sealed class Canvas : HostedBehaviour
    {
        public RenderMode renderMode;
        public Camera worldCamera;
        public float planeDistance = 100f;
        public float scaleFactor = 1f;
        public float referencePixelsPerUnit = 100f;
        public bool overrideSorting;
        public int sortingOrder;
        public int sortingLayerID;
        public string sortingLayerName = "Default";
        public bool pixelPerfect;
        public int targetDisplay;
        public bool isRootCanvas => transform.parentInternal == null || transform.parentInternal.GetComponentInParent<Canvas>() == null;
        public Canvas rootCanvas
        {
            get
            {
                var root = this;
                for (var t = transform.parentInternal; t != null; t = t.parentInternal)
                {
                    var c = t.gameObject.GetComponent<Canvas>();
                    if (c != null) root = c;
                }
                return root;
            }
        }
        public Rect pixelRect => new(0f, 0f, Screen.width, Screen.height);
        public AdditionalCanvasShaderChannels additionalShaderChannels;

        public static void ForceUpdateCanvases() { }
    }

    [Flags] public enum AdditionalCanvasShaderChannels { None = 0, TexCoord1 = 1, TexCoord2 = 2, TexCoord3 = 4, Normal = 8, Tangent = 16 }

    public sealed class CanvasGroup : Behaviour
    {
        [SerializeField] float m_Alpha = 1f;

        public float alpha
        {
            get => m_Alpha;
            set => m_Alpha = Mathf.Clamp01(value);
        }

        public bool interactable = true;
        public bool blocksRaycasts = true;
        public bool ignoreParentGroups;
    }

    public sealed class CanvasRenderer : Component
    {
        [NonSerialized] float alpha_ = 1f;
        [NonSerialized] Color color_ = Color.white;

        public bool cull { get; set; }
        public bool cullTransparentMesh { get; set; }
        public int absoluteDepth { get; internal set; }

        public float GetAlpha() => alpha_;
        public void SetAlpha(float alpha) => alpha_ = alpha;
        public Color GetColor() => color_;
        public void SetColor(Color color) => color_ = color;
        public void Clear() { alpha_ = 1f; color_ = Color.white; }
    }
}
