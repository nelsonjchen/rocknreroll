// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using UnityEngine.Events;
using UnityEngine.EventSystems;

namespace UnityEngine.UI
{
    public struct UIVertex
    {
        public Vector3 position;
        public Vector3 normal;
        public Color32 color;
        public Vector2 uv0, uv1;
        public Vector4 tangent;
        public static UIVertex simpleVert => new() { color = new Color32(255, 255, 255, 255), normal = Vector3.back };
    }

    public sealed class VertexHelper : IDisposable
    {
        readonly List<UIVertex> vertices = new();
        readonly List<int> indices = new();

        public int currentVertCount => vertices.Count;
        public int currentIndexCount => indices.Count;
        public void Clear() { vertices.Clear(); indices.Clear(); }
        public void AddVert(UIVertex v) => vertices.Add(v);
        public void AddVert(Vector3 position, Color32 color, Vector2 uv0) => vertices.Add(new UIVertex { position = position, color = color, uv0 = uv0, normal = Vector3.back });
        public void AddTriangle(int idx0, int idx1, int idx2) { indices.Add(idx0); indices.Add(idx1); indices.Add(idx2); }
        public void PopulateUIVertex(ref UIVertex vertex, int i) => vertex = vertices[i];
        public void SetUIVertex(UIVertex vertex, int i) => vertices[i] = vertex;
        public void GetUIVertexStream(List<UIVertex> stream)
        {
            stream.Clear();
            foreach (var i in indices) stream.Add(vertices[i]);
        }
        public void AddUIVertexTriangleStream(List<UIVertex> verts)
        {
            for (var i = 0; i < verts.Count; i++) { indices.Add(vertices.Count); vertices.Add(verts[i]); }
        }
        public void Dispose() => Clear();
    }

    public interface IMeshModifier { void ModifyMesh(VertexHelper verts); }
    public interface IMaterialModifier { Material GetModifiedMaterial(Material baseMaterial); }
    public interface ILayoutElement { float preferredWidth { get; } float preferredHeight { get; } }
    public interface ICanvasElement { Transform transform { get; } }

    /// Base of everything uGUI draws. The UI host reads color, alpha (including
    /// CanvasRenderer and CanvasGroup), material and the rect each frame.
    [RequireComponent(typeof(CanvasRenderer))]
    public abstract class Graphic : UIBehaviour, ICanvasElement
    {
        [SerializeField] protected Material m_Material;
        [SerializeField] Color m_Color = Color.white;
        [SerializeField] bool m_RaycastTarget = true;
        [NonSerialized] internal int version;
        [NonSerialized] public object hostData;

        public static Material defaultGraphicMaterial { get; } = new(Shader.Find("UI/Default")) { name = "Default UI Material" };

        public virtual Color color
        {
            get => m_Color;
            set
            {
                if (m_Color == value && m_Color.Equals(value)) return;
                m_Color = value;
                SetVerticesDirty();
            }
        }

        public virtual Material material
        {
            get => m_Material != null ? m_Material : defaultMaterial;
            set { m_Material = value; SetMaterialDirty(); }
        }

        public virtual Material defaultMaterial => defaultGraphicMaterial;
        public virtual Material materialForRendering => material;
        public virtual Texture mainTexture => Texture2D.whiteTexture;
        public bool raycastTarget { get => m_RaycastTarget; set => m_RaycastTarget = value; }
        public int depth => canvasRenderer.absoluteDepth;
        public RectTransform rectTransform => transform as RectTransform;
        public Canvas canvas => GetComponentInParent<Canvas>();

        CanvasRenderer renderer_;
        public CanvasRenderer canvasRenderer
        {
            get
            {
                if (renderer_ == null) renderer_ = GetComponent<CanvasRenderer>() ?? gameObject.AddComponent<CanvasRenderer>();
                return renderer_;
            }
        }

        public virtual void SetAllDirty() => version++;
        public virtual void SetVerticesDirty() => version++;
        public virtual void SetMaterialDirty() => version++;
        public virtual void SetLayoutDirty() => version++;
        public virtual void Rebuild(CanvasUpdate update) { }
        public virtual void GraphicUpdateComplete() { }
        public virtual void LayoutComplete() { }
        public virtual void SetNativeSize() { }
        protected virtual void OnPopulateMesh(VertexHelper vh) { }
        protected virtual void UpdateGeometry() { }
        protected virtual void UpdateMaterial() { }
        public virtual bool Raycast(Vector2 sp, Camera eventCamera) => m_RaycastTarget;

        protected override void OnEnable() => SetAllDirty();
        // Unity's Graphic.OnDisable clears its CanvasRenderer, which drops the
        // SetAlpha/SetColor tint: GlobalManager's fade toggles its overlay off
        // and on to reset an alpha the hub zeroed (StartsMover.StartFadeIn).
        protected override void OnDisable() { canvasRenderer.Clear(); SetAllDirty(); }

        public void CrossFadeColor(Color targetColor, float duration, bool ignoreTimeScale, bool useAlpha) =>
            CrossFadeColor(targetColor, duration, ignoreTimeScale, useAlpha, true);

        public void CrossFadeColor(Color targetColor, float duration, bool ignoreTimeScale, bool useAlpha, bool useRGB)
        {
            var start = canvasRenderer.GetColor();
            if (!useRGB) targetColor = new Color(start.r, start.g, start.b, targetColor.a);
            if (!useAlpha) targetColor.a = start.a;
            Tween(duration, ignoreTimeScale, t =>
            {
                canvasRenderer.SetColor(Color.Lerp(start, targetColor, t));
                version++;
            });
        }

        public void CrossFadeAlpha(float alpha, float duration, bool ignoreTimeScale)
        {
            var start = canvasRenderer.GetAlpha();
            Tween(duration, ignoreTimeScale, t =>
            {
                canvasRenderer.SetAlpha(Mathf.Lerp(start, alpha, t));
                version++;
            });
        }

        [NonSerialized] int tweenId;

        void Tween(float duration, bool ignoreTimeScale, Action<float> apply)
        {
            var id = ++tweenId;
            if (duration <= 0f || !isActiveAndEnabled)
            {
                apply(1f);
                return;
            }
            var elapsed = 0f;
            PlayerLoop.AddTicker(() =>
            {
                if (id != tweenId || this == null) return false;
                elapsed += ignoreTimeScale ? Time.unscaledDeltaTime : Time.deltaTime;
                var t = Mathf.Clamp01(elapsed / duration);
                apply(t);
                return t < 1f;
            });
        }
    }

    public enum CanvasUpdate { Prelayout, Layout, PostLayout, PreRender, LatePreRender, MaxUpdateValue }

    public abstract class MaskableGraphic : Graphic, IMaterialModifier
    {
        [SerializeField] bool m_Maskable = true;
        public bool maskable { get => m_Maskable; set => m_Maskable = value; }
        public virtual Material GetModifiedMaterial(Material baseMaterial) => baseMaterial;
        public virtual void RecalculateMasking() { }
        public virtual void RecalculateClipping() { }
        public CullStateChangedEvent onCullStateChanged = new();

        [Serializable] public class CullStateChangedEvent : UnityEvent<bool> { }
    }

    public enum HorizontalWrapMode { Wrap, Overflow }
    public enum VerticalWrapMode { Truncate, Overflow }

    [Serializable]
    public class FontData
    {
        public Font m_Font;
        public int m_FontSize = 14;
        public FontStyle m_FontStyle;
        public bool m_BestFit;
        public int m_MinSize = 10, m_MaxSize = 40;
        public TextAnchor m_Alignment;
        public bool m_AlignByGeometry;
        public bool m_RichText = true;
        public HorizontalWrapMode m_HorizontalOverflow;
        public VerticalWrapMode m_VerticalOverflow;
        public float m_LineSpacing = 1f;
    }

    public sealed class TextGenerator
    {
        public int lineCount { get; internal set; } = 1;
        public int characterCount { get; internal set; }
        public int characterCountVisible => characterCount;
        public float GetPreferredWidth(string str, TextGenerationSettings settings) => TextMetrics.Width(str, settings);
        public float GetPreferredHeight(string str, TextGenerationSettings settings)
        {
            var measured = TextMetrics.Measure(str, settings);
            lineCount = measured.lines; characterCount = str?.Length ?? 0;
            return measured.height;
        }
    }

    public struct TextGenerationSettings
    {
        public Font font;
        public int fontSize;
        public float lineSpacing;
        public bool richText;
        public Vector2 generationExtents;
        public HorizontalWrapMode horizontalOverflow;
        public float scaleFactor;
    }

    /// Measures text with the Godot font backing a Unity Font. With settings
    /// the results are pixels at their scaleFactor, the size the text is drawn at.
    internal static class TextMetrics
    {
        static (float scale, int size) Pixels(TextGenerationSettings settings)
        {
            var scale = settings.scaleFactor > 0 ? settings.scaleFactor : 1f;
            return (scale, Math.Max(1, (int)(settings.fontSize * scale)));
        }
        internal static (float height, int lines) Measure(string text, TextGenerationSettings settings)
        {
            var (scale, size) = Pixels(settings);
            if (settings.font?.godotFont == null)
                return (Height(settings.font, size, text, settings.lineSpacing), (text ?? "").Split('\n').Length);
            using var layout = new KatamariReroll.Host.Render.NativeTextLayout(new(
                text ?? "", settings.font.godotFont, size, 0,
                new Godot.Vector2(settings.generationExtents.x > 0 ? settings.generationExtents.x * scale : float.MaxValue, float.MaxValue),
                settings.horizontalOverflow == HorizontalWrapMode.Wrap && settings.generationExtents.x > 0,
                false, settings.lineSpacing, settings.richText, false, 1, size,
                KatamariReroll.Host.Render.NativeTextLayout.LineRatio(settings.font), scale));
            return (layout.Height, layout.Paragraph.GetLineCount());
        }
        // Size tags change the width, so measure those lines as they are drawn.
        internal static float Width(string text, TextGenerationSettings settings)
        {
            var (scale, size) = Pixels(settings);
            if (settings.font?.godotFont == null || !settings.richText || text?.Contains("<size", StringComparison.OrdinalIgnoreCase) != true)
                return Width(settings.font, size, text);
            using var layout = new KatamariReroll.Host.Render.NativeTextLayout(new(
                text, settings.font.godotFont, size, 0, new Godot.Vector2(float.MaxValue, float.MaxValue),
                false, false, settings.lineSpacing, true, false, 1, size, PixelScale: scale));
            var widest = 0f;
            for (var line = 0; line < layout.Paragraph.GetLineCount(); line++) widest = Math.Max(widest, layout.Paragraph.GetLineWidth(line));
            return widest;
        }

        public static float Width(Font font, int size, string text)
        {
            if (string.IsNullOrEmpty(text)) return 0f;
            var widest = 0f;
            foreach (var line in Strip(text).Split('\n'))
            {
                var w = font?.godotFont != null ? font.godotFont.GetStringSize(line, Godot.HorizontalAlignment.Left, -1, size).X : line.Length * size * 0.5f;
                widest = Math.Max(widest, w);
            }
            return widest;
        }

        public static float Height(Font font, int size, string text, float lineSpacing)
        {
            var lines = string.IsNullOrEmpty(text) ? 1 : Strip(text).Split('\n').Length;
            var lineHeight = font?.godotFont != null ? font.godotFont.GetHeight(size) : size * 1.15f;
            return lineHeight * (1f + (lines - 1) * lineSpacing);
        }

        // Rich-text tags don't contribute to measured size.
        internal static string Strip(string text)
        {
            if (text.IndexOf('<') < 0) return text;
            var sb = new System.Text.StringBuilder(text.Length);
            var inTag = false;
            foreach (var c in text)
            {
                if (c == '<') inTag = true;
                else if (c == '>' && inTag) inTag = false;
                else if (!inTag) sb.Append(c);
            }
            return sb.ToString();
        }
    }

    public class Text : MaskableGraphic, ILayoutElement
    {
        [SerializeField] FontData m_FontData = new();
        [TextArea(3, 10)] [SerializeField] protected string m_Text = "";

        public virtual string text
        {
            get => m_Text;
            set
            {
                value ??= "";
                if (m_Text == value) return;
                m_Text = value;
                SetVerticesDirty();
            }
        }

        public Font font { get => m_FontData.m_Font; set { m_FontData.m_Font = value; SetAllDirty(); } }
        public int fontSize { get => m_FontData.m_FontSize; set { m_FontData.m_FontSize = value; SetVerticesDirty(); } }
        public FontStyle fontStyle { get => m_FontData.m_FontStyle; set { m_FontData.m_FontStyle = value; SetVerticesDirty(); } }
        public TextAnchor alignment { get => m_FontData.m_Alignment; set { m_FontData.m_Alignment = value; SetVerticesDirty(); } }
        public bool alignByGeometry { get => m_FontData.m_AlignByGeometry; set => m_FontData.m_AlignByGeometry = value; }
        public float lineSpacing { get => m_FontData.m_LineSpacing; set { m_FontData.m_LineSpacing = value; SetVerticesDirty(); } }
        public bool supportRichText { get => m_FontData.m_RichText; set { m_FontData.m_RichText = value; SetVerticesDirty(); } }
        public bool resizeTextForBestFit { get => m_FontData.m_BestFit; set { m_FontData.m_BestFit = value; SetVerticesDirty(); } }
        public int resizeTextMinSize { get => m_FontData.m_MinSize; set => m_FontData.m_MinSize = value; }
        public int resizeTextMaxSize { get => m_FontData.m_MaxSize; set => m_FontData.m_MaxSize = value; }
        public HorizontalWrapMode horizontalOverflow { get => m_FontData.m_HorizontalOverflow; set { m_FontData.m_HorizontalOverflow = value; SetVerticesDirty(); } }
        public VerticalWrapMode verticalOverflow { get => m_FontData.m_VerticalOverflow; set { m_FontData.m_VerticalOverflow = value; SetVerticesDirty(); } }
        /// The scale of the canvas that draws this text: it is measured at the pixels it is drawn at.
        public float pixelsPerUnit => KatamariReroll.Host.Render.NativeCanvas.PixelsPerUnit(transform);
        public override Texture mainTexture => null;

        public float preferredWidth => generator.GetPreferredWidth(m_Text, GetGenerationSettings(Vector2.zero)) / pixelsPerUnit;
        public float preferredHeight => generator.GetPreferredHeight(m_Text, GetGenerationSettings(rectTransform?.rect.size ?? Vector2.zero)) / pixelsPerUnit;
        public float minWidth => 0f;
        public float minHeight => 0f;

        readonly TextGenerator generator = new();

        public TextGenerator cachedTextGenerator
        {
            get
            {
                generator.characterCount = m_Text.Length;
                generator.GetPreferredHeight(m_Text, GetGenerationSettings(rectTransform?.rect.size ?? Vector2.zero));
                return generator;
            }
        }

        public TextGenerator cachedTextGeneratorForLayout => cachedTextGenerator;

        public TextGenerationSettings GetGenerationSettings(Vector2 extents) =>
            new() { font = font, fontSize = fontSize, lineSpacing = lineSpacing, richText = supportRichText, generationExtents = extents, horizontalOverflow = horizontalOverflow, scaleFactor = pixelsPerUnit };

        public override void SetNativeSize() => rectTransform.sizeDelta = new Vector2(preferredWidth, preferredHeight);
    }

    public class Image : MaskableGraphic, ILayoutElement
    {
        public enum Type { Simple, Sliced, Tiled, Filled }
        public enum FillMethod { Horizontal, Vertical, Radial90, Radial180, Radial360 }
        public enum OriginHorizontal { Left, Right }
        public enum OriginVertical { Bottom, Top }
        public enum Origin90 { BottomLeft, TopLeft, TopRight, BottomRight }
        public enum Origin180 { Bottom, Left, Top, Right }
        public enum Origin360 { Bottom, Right, Top, Left }

        [SerializeField] Sprite m_Sprite;
        [NonSerialized] Sprite m_OverrideSprite;
        [SerializeField] Type m_Type;
        [SerializeField] bool m_PreserveAspect;
        [SerializeField] bool m_FillCenter = true;
        [SerializeField] FillMethod m_FillMethod = FillMethod.Radial360;
        [Range(0f, 1f)] [SerializeField] float m_FillAmount = 1f;
        [SerializeField] bool m_FillClockwise = true;
        [SerializeField] int m_FillOrigin;

        public Sprite sprite { get => m_Sprite; set { if (m_Sprite == value) return; m_Sprite = value; SetAllDirty(); } }
        public Sprite overrideSprite { get => m_OverrideSprite != null ? m_OverrideSprite : m_Sprite; set { m_OverrideSprite = value; SetAllDirty(); } }
        public Type type { get => m_Type; set { m_Type = value; SetVerticesDirty(); } }
        public bool preserveAspect { get => m_PreserveAspect; set { m_PreserveAspect = value; SetVerticesDirty(); } }
        public bool fillCenter { get => m_FillCenter; set { m_FillCenter = value; SetVerticesDirty(); } }
        public FillMethod fillMethod { get => m_FillMethod; set { m_FillMethod = value; SetVerticesDirty(); } }
        public float fillAmount { get => m_FillAmount; set { m_FillAmount = Mathf.Clamp01(value); SetVerticesDirty(); } }
        public bool fillClockwise { get => m_FillClockwise; set { m_FillClockwise = value; SetVerticesDirty(); } }
        public int fillOrigin { get => m_FillOrigin; set { m_FillOrigin = value; SetVerticesDirty(); } }
        public float alphaHitTestMinimumThreshold { get; set; }
        public bool hasBorder => overrideSprite != null && overrideSprite.border.sqrMagnitude > 0f;
        public override Texture mainTexture => overrideSprite?.texture ?? Texture2D.whiteTexture;
        public float pixelsPerUnit => 1f;

        public float preferredWidth => overrideSprite != null ? overrideSprite.rect.width : 0f;
        public float preferredHeight => overrideSprite != null ? overrideSprite.rect.height : 0f;

        public override void SetNativeSize()
        {
            var s = overrideSprite;
            if (s == null) return;
            rectTransform.anchorMax = rectTransform.anchorMin;
            rectTransform.sizeDelta = new Vector2(s.rect.width, s.rect.height);
        }
    }

    public class RawImage : MaskableGraphic
    {
        [SerializeField] Texture m_Texture;
        [SerializeField] Rect m_UVRect = new(0f, 0f, 1f, 1f);

        public Texture texture { get => m_Texture; set { if (m_Texture == value) return; m_Texture = value; SetAllDirty(); } }
        public Rect uvRect { get => m_UVRect; set { m_UVRect = value; SetVerticesDirty(); } }
        public override Texture mainTexture => m_Texture ?? Texture2D.whiteTexture;

        public override void SetNativeSize()
        {
            if (m_Texture == null) return;
            rectTransform.anchorMax = rectTransform.anchorMin;
            rectTransform.sizeDelta = new Vector2(m_Texture.width * uvRect.width, m_Texture.height * uvRect.height);
        }
    }

    [Serializable]
    public struct ColorBlock
    {
        public Color m_NormalColor, m_HighlightedColor, m_PressedColor, m_DisabledColor;
        public float m_ColorMultiplier, m_FadeDuration;

        public Color normalColor { get => m_NormalColor; set => m_NormalColor = value; }
        public Color highlightedColor { get => m_HighlightedColor; set => m_HighlightedColor = value; }
        public Color pressedColor { get => m_PressedColor; set => m_PressedColor = value; }
        public Color disabledColor { get => m_DisabledColor; set => m_DisabledColor = value; }
        public float colorMultiplier { get => m_ColorMultiplier; set => m_ColorMultiplier = value; }
        public float fadeDuration { get => m_FadeDuration; set => m_FadeDuration = value; }

        public static ColorBlock defaultColorBlock => new()
        {
            m_NormalColor = new Color32(255, 255, 255, 255),
            m_HighlightedColor = new Color32(245, 245, 245, 255),
            m_PressedColor = new Color32(200, 200, 200, 255),
            m_DisabledColor = new Color32(200, 200, 200, 128),
            m_ColorMultiplier = 1f,
            m_FadeDuration = 0.1f,
        };
    }

    [Serializable]
    public struct SpriteState
    {
        public Sprite m_HighlightedSprite, m_PressedSprite, m_DisabledSprite;
        public Sprite highlightedSprite { get => m_HighlightedSprite; set => m_HighlightedSprite = value; }
        public Sprite pressedSprite { get => m_PressedSprite; set => m_PressedSprite = value; }
        public Sprite disabledSprite { get => m_DisabledSprite; set => m_DisabledSprite = value; }
    }

    [Serializable]
    public class AnimationTriggers
    {
        public string m_NormalTrigger = "Normal", m_HighlightedTrigger = "Highlighted", m_PressedTrigger = "Pressed", m_DisabledTrigger = "Disabled";
    }

    [Serializable]
    public struct Navigation
    {
        [Flags] public enum Mode { None = 0, Horizontal = 1, Vertical = 2, Automatic = 3, Explicit = 4 }

        public Mode m_Mode;
        public Selectable m_SelectOnUp, m_SelectOnDown, m_SelectOnLeft, m_SelectOnRight;

        public Mode mode { get => m_Mode; set => m_Mode = value; }
        public Selectable selectOnUp { get => m_SelectOnUp; set => m_SelectOnUp = value; }
        public Selectable selectOnDown { get => m_SelectOnDown; set => m_SelectOnDown = value; }
        public Selectable selectOnLeft { get => m_SelectOnLeft; set => m_SelectOnLeft = value; }
        public Selectable selectOnRight { get => m_SelectOnRight; set => m_SelectOnRight = value; }
        public static Navigation defaultNavigation => new() { m_Mode = Mode.Automatic };
    }

    public class Selectable : UIBehaviour, IMoveHandler, ISelectHandler, IDeselectHandler, IPointerDownHandler, IPointerUpHandler, IPointerEnterHandler, IPointerExitHandler
    {
        public enum Transition { None, ColorTint, SpriteSwap, Animation }
        protected enum SelectionState { Normal, Highlighted, Pressed, Disabled }

        static readonly List<Selectable> all = new();
        public static List<Selectable> allSelectables => all;

        [SerializeField] Navigation m_Navigation = Navigation.defaultNavigation;
        [SerializeField] Transition m_Transition = Transition.ColorTint;
        [SerializeField] ColorBlock m_Colors = ColorBlock.defaultColorBlock;
        [SerializeField] SpriteState m_SpriteState;
        [SerializeField] AnimationTriggers m_AnimationTriggers = new();
        [SerializeField] bool m_Interactable = true;
        [SerializeField] Graphic m_TargetGraphic;

        bool selected, pressed, pointerInside;

        public Navigation navigation { get => m_Navigation; set => m_Navigation = value; }
        public Transition transition { get => m_Transition; set => m_Transition = value; }
        public ColorBlock colors { get => m_Colors; set { m_Colors = value; Apply(true); } }
        public SpriteState spriteState { get => m_SpriteState; set => m_SpriteState = value; }
        public AnimationTriggers animationTriggers { get => m_AnimationTriggers; set => m_AnimationTriggers = value; }
        public Graphic targetGraphic { get => m_TargetGraphic; set => m_TargetGraphic = value; }
        public Image image { get => m_TargetGraphic as Image; set => m_TargetGraphic = value; }
        public Animator animator => GetComponent<Animator>();

        public bool interactable
        {
            get => m_Interactable;
            set
            {
                if (m_Interactable == value) return;
                m_Interactable = value;
                if (!value && EventSystem.current != null && EventSystem.current.currentSelectedGameObject == gameObject)
                    EventSystem.current.SetSelectedGameObject(null);
                Apply(false);
            }
        }

        public virtual bool IsInteractable()
        {
            if (!m_Interactable) return false;
            for (var t = transform; t != null; t = t.parent)
            {
                var group = t.gameObject.GetComponent<CanvasGroup>();
                if (group != null && group.enabled)
                {
                    if (!group.interactable) return false;
                    if (group.ignoreParentGroups) break;
                }
            }
            return true;
        }

        protected override void Awake()
        {
            if (m_TargetGraphic == null) m_TargetGraphic = GetComponent<Graphic>();
        }

        protected override void OnEnable()
        {
            all.Add(this);
            Apply(true);
        }

        protected override void OnDisable()
        {
            all.Remove(this);
            selected = pressed = pointerInside = false;
            Apply(true);
        }

        protected SelectionState currentSelectionState =>
            !IsInteractable() ? SelectionState.Disabled : pressed && pointerInside ? SelectionState.Pressed : selected || pointerInside || pressed ? SelectionState.Highlighted : SelectionState.Normal;

        void Apply(bool instant)
        {
            var state = currentSelectionState;
            switch (m_Transition)
            {
                case Transition.ColorTint when m_TargetGraphic != null:
                    var tint = state switch
                    {
                        SelectionState.Highlighted => m_Colors.highlightedColor,
                        SelectionState.Pressed => m_Colors.pressedColor,
                        SelectionState.Disabled => m_Colors.disabledColor,
                        _ => m_Colors.normalColor,
                    } * m_Colors.colorMultiplier;
                    m_TargetGraphic.CrossFadeColor(tint, instant ? 0f : m_Colors.fadeDuration, true, true);
                    break;
                case Transition.SpriteSwap when m_TargetGraphic is Image img:
                    img.overrideSprite = state switch
                    {
                        SelectionState.Highlighted => m_SpriteState.highlightedSprite,
                        SelectionState.Pressed => m_SpriteState.pressedSprite,
                        SelectionState.Disabled => m_SpriteState.disabledSprite,
                        _ => null,
                    };
                    break;
                case Transition.Animation when animator != null && animator.isActiveAndEnabled && animator.runtimeAnimatorController != null:
                    animator.SetTrigger(state switch
                    {
                        SelectionState.Highlighted => m_AnimationTriggers.m_HighlightedTrigger,
                        SelectionState.Pressed => m_AnimationTriggers.m_PressedTrigger,
                        SelectionState.Disabled => m_AnimationTriggers.m_DisabledTrigger,
                        _ => m_AnimationTriggers.m_NormalTrigger,
                    });
                    break;
            }
        }

        public virtual void Select()
        {
            if (EventSystem.current == null || EventSystem.current.alreadySelecting) return;
            EventSystem.current.SetSelectedGameObject(gameObject);
        }

        public virtual void OnSelect(BaseEventData eventData) { selected = true; Apply(false); }
        public virtual void OnDeselect(BaseEventData eventData) { selected = false; Apply(false); }
        // Unity: a left press selects an interactable, navigable Selectable; the
        // pointer inside/down flags drive the highlighted and pressed states.
        public virtual void OnPointerDown(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left) return;
            if (IsInteractable() && m_Navigation.mode != Navigation.Mode.None && EventSystem.current != null)
                EventSystem.current.SetSelectedGameObject(gameObject, eventData);
            pressed = true; Apply(false);
        }
        public virtual void OnPointerUp(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left) return;
            pressed = false; Apply(false);
        }
        public virtual void OnPointerEnter(PointerEventData eventData) { pointerInside = true; Apply(false); }
        public virtual void OnPointerExit(PointerEventData eventData) { pointerInside = false; Apply(false); }

        public virtual void OnMove(AxisEventData eventData)
        {
            var next = eventData.moveDir switch
            {
                MoveDirection.Left => FindSelectableOnLeft(),
                MoveDirection.Right => FindSelectableOnRight(),
                MoveDirection.Up => FindSelectableOnUp(),
                MoveDirection.Down => FindSelectableOnDown(),
                _ => null,
            };
            if (next != null && next.IsActive())
            {
                eventData.selectedObject = next.gameObject;
                eventData.Use();
            }
        }

        public virtual Selectable FindSelectableOnLeft() => m_Navigation.mode == Navigation.Mode.Explicit ? m_Navigation.selectOnLeft : (m_Navigation.mode & Navigation.Mode.Horizontal) != 0 ? FindSelectable(transform.rotation * Vector3.left) : null;
        public virtual Selectable FindSelectableOnRight() => m_Navigation.mode == Navigation.Mode.Explicit ? m_Navigation.selectOnRight : (m_Navigation.mode & Navigation.Mode.Horizontal) != 0 ? FindSelectable(transform.rotation * Vector3.right) : null;
        public virtual Selectable FindSelectableOnUp() => m_Navigation.mode == Navigation.Mode.Explicit ? m_Navigation.selectOnUp : (m_Navigation.mode & Navigation.Mode.Vertical) != 0 ? FindSelectable(transform.rotation * Vector3.up) : null;
        public virtual Selectable FindSelectableOnDown() => m_Navigation.mode == Navigation.Mode.Explicit ? m_Navigation.selectOnDown : (m_Navigation.mode & Navigation.Mode.Vertical) != 0 ? FindSelectable(transform.rotation * Vector3.down) : null;

        // Unity's automatic navigation: best score of dot / distance² among
        // interactable selectables in the direction.
        public Selectable FindSelectable(Vector3 dir)
        {
            dir = dir.normalized;
            var origin = transform.position;
            Selectable best = null;
            var bestScore = float.NegativeInfinity;
            foreach (var s in all)
            {
                if (s == this || !s.IsInteractable() || s.m_Navigation.mode == Navigation.Mode.None) continue;
                var toward = s.transform.position - origin;
                var dot = Vector3.Dot(dir, toward);
                if (dot <= 0f) continue;
                var score = dot / toward.sqrMagnitude;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = s;
                }
            }
            return best;
        }

        protected bool IsHighlighted(BaseEventData eventData) => selected;
        protected bool IsPressed() => pressed;
        protected virtual void DoStateTransition(SelectionState state, bool instant) => Apply(instant);
    }

    public class Button : Selectable, IPointerClickHandler, ISubmitHandler
    {
        [Serializable] public class ButtonClickedEvent : UnityEvent { }

        [SerializeField] ButtonClickedEvent m_OnClick = new();

        public ButtonClickedEvent onClick { get => m_OnClick; set => m_OnClick = value; }

        void Press()
        {
            if (!IsActive() || !IsInteractable()) return;
            m_OnClick.Invoke();
        }

        public virtual void OnPointerClick(PointerEventData eventData)
        {
            if (eventData.button == PointerEventData.InputButton.Left) Press();
        }

        public virtual void OnSubmit(BaseEventData eventData) => Press();
    }

    public class Toggle : Selectable, IPointerClickHandler, ISubmitHandler
    {
        public enum ToggleTransition { None, Fade }
        [Serializable] public class ToggleEvent : UnityEvent<bool> { }

        [SerializeField] bool m_IsOn;
        [SerializeField] ToggleGroup m_Group;
        public ToggleTransition toggleTransition = ToggleTransition.Fade;
        public Graphic graphic;
        public ToggleEvent onValueChanged = new();

        public ToggleGroup group
        {
            get => m_Group;
            set
            {
                m_Group?.UnregisterToggle(this);
                m_Group = value;
                if (isActiveAndEnabled) m_Group?.RegisterToggle(this);
            }
        }

        public bool isOn
        {
            get => m_IsOn;
            set => Set(value, true);
        }

        void Set(bool value, bool sendCallback)
        {
            if (m_IsOn == value) return;
            m_IsOn = value;
            if (m_Group != null && isActiveAndEnabled && m_IsOn) m_Group.NotifyToggleOn(this);
            if (graphic != null) graphic.canvasRenderer.SetAlpha(m_IsOn ? 1f : 0f);
            if (sendCallback) onValueChanged.Invoke(m_IsOn);
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            m_Group?.RegisterToggle(this);
            if (graphic != null) graphic.canvasRenderer.SetAlpha(m_IsOn ? 1f : 0f);
        }

        protected override void OnDisable()
        {
            m_Group?.UnregisterToggle(this);
            base.OnDisable();
        }

        void InternalToggle()
        {
            if (!IsActive() || !IsInteractable()) return;
            isOn = !isOn;
        }

        public virtual void OnPointerClick(PointerEventData eventData) => InternalToggle();
        public virtual void OnSubmit(BaseEventData eventData) => InternalToggle();
    }

    public class ToggleGroup : UIBehaviour
    {
        [SerializeField] bool m_AllowSwitchOff;
        readonly List<Toggle> toggles = new();

        public bool allowSwitchOff { get => m_AllowSwitchOff; set => m_AllowSwitchOff = value; }

        internal void RegisterToggle(Toggle toggle) { if (!toggles.Contains(toggle)) toggles.Add(toggle); }
        internal void UnregisterToggle(Toggle toggle) => toggles.Remove(toggle);

        public void NotifyToggleOn(Toggle toggle)
        {
            foreach (var t in toggles.ToArray())
                if (t != toggle) t.isOn = false;
        }

        public bool AnyTogglesOn() => toggles.Exists(t => t.isOn);
        public IEnumerable<Toggle> ActiveToggles() => toggles.FindAll(t => t.isOn);
        public void SetAllTogglesOff() { foreach (var t in toggles.ToArray()) t.isOn = false; }
    }

    public class Slider : Selectable, IDragHandler
    {
        public enum Direction { LeftToRight, RightToLeft, BottomToTop, TopToBottom }
        [Serializable] public class SliderEvent : UnityEvent<float> { }

        [SerializeField] RectTransform m_FillRect;
        [SerializeField] RectTransform m_HandleRect;
        [SerializeField] Direction m_Direction;
        [SerializeField] float m_MinValue;
        [SerializeField] float m_MaxValue = 1f;
        [SerializeField] bool m_WholeNumbers;
        [SerializeField] protected float m_Value;
        [SerializeField] SliderEvent m_OnValueChanged = new();

        public RectTransform fillRect { get => m_FillRect; set { m_FillRect = value; UpdateVisuals(); } }
        public RectTransform handleRect { get => m_HandleRect; set { m_HandleRect = value; UpdateVisuals(); } }
        public Direction direction { get => m_Direction; set { m_Direction = value; UpdateVisuals(); } }
        public float minValue { get => m_MinValue; set { m_MinValue = value; Set(m_Value); } }
        public float maxValue { get => m_MaxValue; set { m_MaxValue = value; Set(m_Value); } }
        public bool wholeNumbers { get => m_WholeNumbers; set { m_WholeNumbers = value; Set(m_Value); } }
        public SliderEvent onValueChanged { get => m_OnValueChanged; set => m_OnValueChanged = value; }

        public virtual float value
        {
            get => m_WholeNumbers ? Mathf.Round(m_Value) : m_Value;
            set => Set(value);
        }

        public float normalizedValue
        {
            get => Mathf.Approximately(m_MinValue, m_MaxValue) ? 0f : Mathf.InverseLerp(m_MinValue, m_MaxValue, value);
            set => this.value = Mathf.Lerp(m_MinValue, m_MaxValue, value);
        }

        float Clamp(float input)
        {
            var v = Mathf.Clamp(input, m_MinValue, m_MaxValue);
            return m_WholeNumbers ? Mathf.Round(v) : v;
        }

        protected virtual void Set(float input, bool sendCallback = true)
        {
            var v = Clamp(input);
            if (m_Value == v) return;
            m_Value = v;
            UpdateVisuals();
            if (sendCallback) m_OnValueChanged.Invoke(v);
        }

        public void SetValueWithoutNotify(float input) => Set(input, false);

        void UpdateVisuals()
        {
            var n = normalizedValue;
            var reverse = m_Direction is Direction.RightToLeft or Direction.TopToBottom;
            var axis = m_Direction is Direction.BottomToTop or Direction.TopToBottom ? 1 : 0;
            if (m_FillRect != null)
            {
                Vector2 min = m_FillRect.anchorMin, max = m_FillRect.anchorMax;
                if (reverse) { min[axis] = 1f - n; max[axis] = 1f; }
                else { min[axis] = 0f; max[axis] = n; }
                m_FillRect.anchorMin = min;
                m_FillRect.anchorMax = max;
            }
            if (m_HandleRect != null)
            {
                Vector2 min = m_HandleRect.anchorMin, max = m_HandleRect.anchorMax;
                min[axis] = max[axis] = reverse ? 1f - n : n;
                m_HandleRect.anchorMin = min;
                m_HandleRect.anchorMax = max;
            }
        }

        Vector2 grabOffset;

        public override void OnPointerDown(PointerEventData eventData)
        {
            base.OnPointerDown(eventData);
            if (!IsActive() || !IsInteractable()) return;
            var camera = PointerCamera();
            if (m_HandleRect != null && RectTransformUtility.RectangleContainsScreenPoint(m_HandleRect, eventData.position, camera))
            {
                // Held where it was grabbed: the value waits for the first drag.
                RectTransformUtility.ScreenPointToLocalPointInRectangle(m_HandleRect, eventData.position, camera, out grabOffset);
                return;
            }
            grabOffset = Vector2.zero;
            FollowPointer(eventData.position, camera);
        }

        public virtual void OnDrag(PointerEventData eventData)
        {
            if (IsActive() && IsInteractable()) FollowPointer(eventData.position, PointerCamera());
        }

        /// Gives the slider the value that lies under the pointer.
        void FollowPointer(Vector2 screenPoint, Camera camera)
        {
            var moving = m_HandleRect != null ? m_HandleRect : m_FillRect;
            if (moving == null || moving.parent is not RectTransform bar) return;
            int axis = m_Direction is Direction.BottomToTop or Direction.TopToBottom ? 1 : 0;
            var area = bar.rect;
            float length = area.size[axis];
            if (length <= 0f) return;
            RectTransformUtility.ScreenPointToLocalPointInRectangle(bar, screenPoint, camera, out var local);
            float share = Mathf.Clamp01((local[axis] - area.position[axis] - grabOffset[axis]) / length);
            normalizedValue = m_Direction is Direction.RightToLeft or Direction.TopToBottom ? 1f - share : share;
        }

        Camera PointerCamera() => GetComponentInParent<Canvas>()?.rootCanvas is { renderMode: not RenderMode.ScreenSpaceOverlay } root ? root.worldCamera : null;

        public override void OnMove(AxisEventData eventData)
        {
            if (!IsActive() || !IsInteractable())
            {
                base.OnMove(eventData);
                return;
            }
            var horizontal = m_Direction is Direction.LeftToRight or Direction.RightToLeft;
            var step = m_WholeNumbers ? 1f : (m_MaxValue - m_MinValue) * 0.1f;
            var sign = m_Direction is Direction.RightToLeft or Direction.TopToBottom ? -1f : 1f;
            switch (eventData.moveDir)
            {
                case MoveDirection.Left when horizontal: Set(value - step * sign); break;
                case MoveDirection.Right when horizontal: Set(value + step * sign); break;
                case MoveDirection.Down when !horizontal: Set(value - step * sign); break;
                case MoveDirection.Up when !horizontal: Set(value + step * sign); break;
                default: base.OnMove(eventData); break;
            }
        }
    }

    public class Scrollbar : Selectable
    {
        public enum Direction { LeftToRight, RightToLeft, BottomToTop, TopToBottom }
        [Serializable] public class ScrollEvent : UnityEvent<float> { }

        [SerializeField] RectTransform m_HandleRect;
        [SerializeField] Direction m_Direction;
        [SerializeField] float m_Value;
        [SerializeField] float m_Size = 0.2f;
        [SerializeField] int m_NumberOfSteps;
        [SerializeField] ScrollEvent m_OnValueChanged = new();

        public RectTransform handleRect { get => m_HandleRect; set { m_HandleRect = value; PlaceHandle(); } }
        public Direction direction { get => m_Direction; set { m_Direction = value; PlaceHandle(); } }
        public float size { get => m_Size; set { m_Size = Mathf.Clamp01(value); PlaceHandle(); } }
        public int numberOfSteps { get => m_NumberOfSteps; set { m_NumberOfSteps = value; Set(m_Value); PlaceHandle(); } }
        public ScrollEvent onValueChanged { get => m_OnValueChanged; set => m_OnValueChanged = value; }

        public float value
        {
            get => m_NumberOfSteps > 1 ? Mathf.Round(m_Value * (m_NumberOfSteps - 1)) / (m_NumberOfSteps - 1) : m_Value;
            set => Set(value);
        }

        public void SetValueWithoutNotify(float input) => Set(input, false);

        protected virtual void Set(float input, bool sendCallback = true)
        {
            float storedBefore = m_Value;
            m_Value = Mathf.Clamp01(input);
            // The stepped value against the unstepped one from before: between two steps this can report a value twice.
            if (value == storedBefore) return;
            PlaceHandle();
            if (sendCallback) m_OnValueChanged.Invoke(value);
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            Set(m_Value, false);
            PlaceHandle();
        }

        /// Stretches the handle over its share of the bar.
        void PlaceHandle()
        {
            if (m_HandleRect == null || m_HandleRect.parent is not RectTransform) return;
            int axis = m_Direction is Direction.BottomToTop or Direction.TopToBottom ? 1 : 0;
            float start = value * (1f - m_Size);
            if (m_Direction is Direction.RightToLeft or Direction.TopToBottom) start = 1f - m_Size - start;
            Vector2 low = Vector2.zero, high = Vector2.one;
            low[axis] = start;
            high[axis] = start + m_Size;
            m_HandleRect.anchorMin = low;
            m_HandleRect.anchorMax = high;
        }

    }

    public class ScrollRect : UIBehaviour
    {
        public enum MovementType { Unrestricted, Elastic, Clamped }
        public enum ScrollbarVisibility { Permanent, AutoHide, AutoHideAndExpandViewport }
        [Serializable] public class ScrollRectEvent : UnityEvent<Vector2> { }

        [SerializeField] RectTransform m_Content;
        [SerializeField] RectTransform m_Viewport;
        [SerializeField] bool m_Horizontal = true;
        [SerializeField] bool m_Vertical = true;
        [SerializeField] MovementType m_MovementType = MovementType.Elastic;
        [SerializeField] Scrollbar m_HorizontalScrollbar;
        [SerializeField] Scrollbar m_VerticalScrollbar;
        [SerializeField] ScrollRectEvent m_OnValueChanged = new();

        public RectTransform content { get => m_Content; set => m_Content = value; }
        public RectTransform viewport { get => m_Viewport; set => m_Viewport = value; }
        public bool horizontal { get => m_Horizontal; set => m_Horizontal = value; }
        public bool vertical { get => m_Vertical; set => m_Vertical = value; }
        public MovementType movementType { get => m_MovementType; set => m_MovementType = value; }
        public Scrollbar horizontalScrollbar { get => m_HorizontalScrollbar; set => m_HorizontalScrollbar = value; }
        public Scrollbar verticalScrollbar { get => m_VerticalScrollbar; set => m_VerticalScrollbar = value; }
        public ScrollRectEvent onValueChanged { get => m_OnValueChanged; set => m_OnValueChanged = value; }
        public Vector2 velocity { get; set; }

        RectTransform ViewRect => m_Viewport != null ? m_Viewport : (RectTransform)transform;

        float Normalized(int axis)
        {
            if (m_Content == null) return 0f;
            var view = ViewRect.rect.size[axis];
            var contentSize = m_Content.rect.size[axis];
            var range = contentSize - view;
            if (range <= 0f) return 0f;
            var offset = m_Content.anchoredPosition[axis];
            return axis == 1 ? 1f - Mathf.Clamp01(offset / range) : Mathf.Clamp01(-offset / range);
        }

        void SetNormalized(int axis, float value)
        {
            if (m_Content == null) return;
            var range = m_Content.rect.size[axis] - ViewRect.rect.size[axis];
            if (range <= 0f) return;
            var position = m_Content.anchoredPosition;
            position[axis] = axis == 1 ? (1f - value) * range : -value * range;
            m_Content.anchoredPosition = position;
            m_OnValueChanged.Invoke(normalizedPosition);
        }

        public float horizontalNormalizedPosition { get => Normalized(0); set => SetNormalized(0, value); }
        public float verticalNormalizedPosition { get => Normalized(1); set => SetNormalized(1, value); }
        public Vector2 normalizedPosition
        {
            get => new(horizontalNormalizedPosition, verticalNormalizedPosition);
            set { horizontalNormalizedPosition = value.x; verticalNormalizedPosition = value.y; }
        }

        public void StopMovement() => velocity = Vector2.zero;
    }

    public class InputField : Selectable, ISubmitHandler
    {
        public enum ContentType { Standard, Autocorrected, IntegerNumber, DecimalNumber, Alphanumeric, Name, EmailAddress, Password, Pin, Custom }
        public enum LineType { SingleLine, MultiLineSubmit, MultiLineNewline }
        [Serializable] public class SubmitEvent : UnityEvent<string> { }
        [Serializable] public class OnChangeEvent : UnityEvent<string> { }

        [SerializeField] Text m_TextComponent;
        [SerializeField] Graphic m_Placeholder;
        [SerializeField] ContentType m_ContentType;
        [SerializeField] LineType m_LineType;
        [SerializeField] int m_CharacterLimit;
        [SerializeField] protected string m_Text = "";
        [SerializeField] SubmitEvent m_OnEndEdit = new();
        [SerializeField] OnChangeEvent m_OnValueChanged = new();

        public Text textComponent { get => m_TextComponent; set => m_TextComponent = value; }
        public Graphic placeholder { get => m_Placeholder; set => m_Placeholder = value; }
        public ContentType contentType { get => m_ContentType; set => m_ContentType = value; }
        public LineType lineType { get => m_LineType; set => m_LineType = value; }
        public int characterLimit { get => m_CharacterLimit; set => m_CharacterLimit = value; }
        public SubmitEvent onEndEdit { get => m_OnEndEdit; set => m_OnEndEdit = value; }
        public OnChangeEvent onValueChanged { get => m_OnValueChanged; set => m_OnValueChanged = value; }
        public bool isFocused { get; private set; }
        public bool readOnly { get; set; }
        public int caretPosition { get; set; }

        public string text
        {
            get => m_Text;
            set
            {
                value ??= "";
                if (m_CharacterLimit > 0 && value.Length > m_CharacterLimit) value = value.Substring(0, m_CharacterLimit);
                if (m_Text == value) return;
                m_Text = value;
                if (m_TextComponent != null) m_TextComponent.text = value;
                m_OnValueChanged.Invoke(value);
            }
        }

        public void ActivateInputField() => isFocused = true;

        public void DeactivateInputField()
        {
            if (!isFocused) return;
            isFocused = false;
            m_OnEndEdit.Invoke(m_Text);
        }

        public virtual void OnSubmit(BaseEventData eventData)
        {
            if (isFocused) DeactivateInputField();
            else ActivateInputField();
        }
    }

    public class Dropdown : Selectable, IPointerClickHandler, ISubmitHandler, ICancelHandler
    {
        [Serializable]
        public class OptionData
        {
            [SerializeField] string m_Text;
            [SerializeField] Sprite m_Image;
            public OptionData() { }
            public OptionData(string text) { m_Text = text; }
            public OptionData(Sprite image) { m_Image = image; }
            public OptionData(string text, Sprite image) { m_Text = text; m_Image = image; }
            public string text { get => m_Text; set => m_Text = value; }
            public Sprite image { get => m_Image; set => m_Image = value; }
        }

        [Serializable]
        public class OptionDataList
        {
            [SerializeField] List<OptionData> m_Options = new();
            public List<OptionData> options { get => m_Options; set => m_Options = value; }
        }

        [Serializable] public class DropdownEvent : UnityEvent<int> { }

        [SerializeField] RectTransform m_Template;
        [SerializeField] Text m_CaptionText;
        [SerializeField] Image m_CaptionImage;
        [SerializeField] Text m_ItemText;
        [SerializeField] Image m_ItemImage;
        [SerializeField] int m_Value;
        [SerializeField] OptionDataList m_Options = new();
        [SerializeField] DropdownEvent m_OnValueChanged = new();

        public RectTransform template { get => m_Template; set => m_Template = value; }
        public Text captionText { get => m_CaptionText; set => m_CaptionText = value; }
        public Image captionImage { get => m_CaptionImage; set => m_CaptionImage = value; }
        public Text itemText { get => m_ItemText; set => m_ItemText = value; }
        public Image itemImage { get => m_ItemImage; set => m_ItemImage = value; }
        public List<OptionData> options { get => m_Options.options; set { m_Options.options = value; RefreshShownValue(); } }
        public DropdownEvent onValueChanged { get => m_OnValueChanged; set => m_OnValueChanged = value; }

        public int value
        {
            get => m_Value;
            set
            {
                var v = Mathf.Clamp(value, 0, Math.Max(0, options.Count - 1));
                if (m_Value == v) return;
                m_Value = v;
                RefreshShownValue();
                m_OnValueChanged.Invoke(v);
            }
        }

        public void RefreshShownValue()
        {
            var data = m_Value >= 0 && m_Value < options.Count ? options[m_Value] : null;
            if (m_CaptionText != null) m_CaptionText.text = data?.text ?? "";
            if (m_CaptionImage != null)
            {
                m_CaptionImage.sprite = data?.image;
                m_CaptionImage.enabled = data?.image != null;
            }
        }

        public void AddOptions(List<OptionData> newOptions) { options.AddRange(newOptions); RefreshShownValue(); }
        public void AddOptions(List<string> newOptions) { foreach (var o in newOptions) options.Add(new OptionData(o)); RefreshShownValue(); }
        public void AddOptions(List<Sprite> newOptions) { foreach (var o in newOptions) options.Add(new OptionData(o)); RefreshShownValue(); }
        public void ClearOptions() { options.Clear(); m_Value = 0; RefreshShownValue(); }
        public void Show() { }
        public void Hide() { }
        public virtual void OnPointerClick(PointerEventData eventData) => Show();
        public virtual void OnSubmit(BaseEventData eventData) => Show();
        public virtual void OnCancel(BaseEventData eventData) => Hide();
    }

    public class Mask : UIBehaviour
    {
        [SerializeField] bool m_ShowMaskGraphic = true;
        public bool showMaskGraphic { get => m_ShowMaskGraphic; set => m_ShowMaskGraphic = value; }
        public RectTransform rectTransform => transform as RectTransform;
        public virtual bool MaskEnabled() => IsActive() && GetComponent<Graphic>() != null;
    }

    public class RectMask2D : UIBehaviour
    {
        public RectTransform rectTransform => transform as RectTransform;
        public Rect canvasRect => rectTransform.rect;
    }

    public abstract class BaseMeshEffect : UIBehaviour, IMeshModifier
    {
        protected Graphic graphic => GetComponent<Graphic>();
        public abstract void ModifyMesh(VertexHelper vh);
        protected override void OnEnable() => graphic?.SetVerticesDirty();
        protected override void OnDisable() => graphic?.SetVerticesDirty();
    }

    public class Shadow : BaseMeshEffect
    {
        [SerializeField] Color m_EffectColor = new(0f, 0f, 0f, 0.5f);
        [SerializeField] Vector2 m_EffectDistance = new(1f, -1f);
        [SerializeField] bool m_UseGraphicAlpha = true;

        public Color effectColor { get => m_EffectColor; set { m_EffectColor = value; graphic?.SetVerticesDirty(); } }
        public Vector2 effectDistance { get => m_EffectDistance; set { m_EffectDistance = value; graphic?.SetVerticesDirty(); } }
        public bool useGraphicAlpha { get => m_UseGraphicAlpha; set => m_UseGraphicAlpha = value; }
        public override void ModifyMesh(VertexHelper vh) { }
    }

    public class Outline : Shadow { }
    public class PositionAsUV1 : BaseMeshEffect { public override void ModifyMesh(VertexHelper vh) { } }

    public class LayoutElement : UIBehaviour, ILayoutElement
    {
        [SerializeField] bool m_IgnoreLayout;
        [SerializeField] float m_MinWidth = -1f, m_MinHeight = -1f, m_PreferredWidth = -1f, m_PreferredHeight = -1f, m_FlexibleWidth = -1f, m_FlexibleHeight = -1f;

        public bool ignoreLayout { get => m_IgnoreLayout; set => m_IgnoreLayout = value; }
        public float minWidth { get => m_MinWidth; set => m_MinWidth = value; }
        public float minHeight { get => m_MinHeight; set => m_MinHeight = value; }
        public float preferredWidth { get => m_PreferredWidth; set => m_PreferredWidth = value; }
        public float preferredHeight { get => m_PreferredHeight; set => m_PreferredHeight = value; }
        public float flexibleWidth { get => m_FlexibleWidth; set => m_FlexibleWidth = value; }
        public float flexibleHeight { get => m_FlexibleHeight; set => m_FlexibleHeight = value; }
    }

    public abstract class LayoutGroup : UIBehaviour
    {
        [SerializeField] protected RectOffset m_Padding = new();
        [SerializeField] protected TextAnchor m_ChildAlignment;
        public RectOffset padding { get => m_Padding; set => m_Padding = value; }
        public TextAnchor childAlignment { get => m_ChildAlignment; set => m_ChildAlignment = value; }
        public virtual void CalculateLayoutInputHorizontal() { }
        public virtual void CalculateLayoutInputVertical() { }
        public virtual void SetLayoutHorizontal() { }
        public virtual void SetLayoutVertical() { }
    }

    public abstract class HorizontalOrVerticalLayoutGroup : LayoutGroup
    {
        [SerializeField] protected float m_Spacing;
        [SerializeField] protected bool m_ChildForceExpandWidth = true, m_ChildForceExpandHeight = true, m_ChildControlWidth = true, m_ChildControlHeight = true;
        public float spacing { get => m_Spacing; set => m_Spacing = value; }
        public bool childForceExpandWidth { get => m_ChildForceExpandWidth; set => m_ChildForceExpandWidth = value; }
        public bool childForceExpandHeight { get => m_ChildForceExpandHeight; set => m_ChildForceExpandHeight = value; }
        public bool childControlWidth { get => m_ChildControlWidth; set => m_ChildControlWidth = value; }
        public bool childControlHeight { get => m_ChildControlHeight; set => m_ChildControlHeight = value; }
    }

    public class HorizontalLayoutGroup : HorizontalOrVerticalLayoutGroup { }
    public class VerticalLayoutGroup : HorizontalOrVerticalLayoutGroup { }

    public class GridLayoutGroup : LayoutGroup
    {
        public enum Corner { UpperLeft, UpperRight, LowerLeft, LowerRight }
        public enum Axis { Horizontal, Vertical }
        public enum Constraint { Flexible, FixedColumnCount, FixedRowCount }

        [SerializeField] Corner m_StartCorner;
        [SerializeField] Axis m_StartAxis;
        [SerializeField] Vector2 m_CellSize = new(100f, 100f);
        [SerializeField] Vector2 m_Spacing;
        [SerializeField] Constraint m_Constraint;
        [SerializeField] int m_ConstraintCount = 2;
        public Corner startCorner { get => m_StartCorner; set => m_StartCorner = value; }
        public Axis startAxis { get => m_StartAxis; set => m_StartAxis = value; }
        public Vector2 cellSize { get => m_CellSize; set => m_CellSize = value; }
        public Vector2 spacing { get => m_Spacing; set => m_Spacing = value; }
        public Constraint constraint { get => m_Constraint; set => m_Constraint = value; }
        public int constraintCount { get => m_ConstraintCount; set => m_ConstraintCount = Mathf.Max(1, value); }
    }

    public class ContentSizeFitter : UIBehaviour
    {
        public enum FitMode { Unconstrained, MinSize, PreferredSize }
        [SerializeField] FitMode m_HorizontalFit, m_VerticalFit;
        public FitMode horizontalFit { get => m_HorizontalFit; set => m_HorizontalFit = value; }
        public FitMode verticalFit { get => m_VerticalFit; set => m_VerticalFit = value; }
        public virtual void SetLayoutHorizontal() { }
        public virtual void SetLayoutVertical() { }
    }

    public class AspectRatioFitter : UIBehaviour
    {
        public enum AspectMode { None, WidthControlsHeight, HeightControlsWidth, FitInParent, EnvelopeParent }
        [SerializeField] AspectMode m_AspectMode;
        [SerializeField] float m_AspectRatio = 1f;
        public AspectMode aspectMode { get => m_AspectMode; set => m_AspectMode = value; }
        public float aspectRatio { get => m_AspectRatio; set => m_AspectRatio = value; }
    }

    public class CanvasScaler : UIBehaviour
    {
        public enum ScaleMode { ConstantPixelSize, ScaleWithScreenSize, ConstantPhysicalSize }
        public enum ScreenMatchMode { MatchWidthOrHeight, Expand, Shrink }
        public enum Unit { Centimeters, Millimeters, Inches, Points, Picas }

        [SerializeField] ScaleMode m_UiScaleMode;
        [SerializeField] float m_ReferencePixelsPerUnit = 100f;
        [SerializeField] float m_ScaleFactor = 1f;
        [SerializeField] Vector2 m_ReferenceResolution = new(800f, 600f);
        [SerializeField] ScreenMatchMode m_ScreenMatchMode;
        [Range(0f, 1f)] [SerializeField] float m_MatchWidthOrHeight;

        public ScaleMode uiScaleMode { get => m_UiScaleMode; set => m_UiScaleMode = value; }
        public float referencePixelsPerUnit { get => m_ReferencePixelsPerUnit; set => m_ReferencePixelsPerUnit = value; }
        public float scaleFactor { get => m_ScaleFactor; set => m_ScaleFactor = Mathf.Max(0.01f, value); }
        public Vector2 referenceResolution { get => m_ReferenceResolution; set => m_ReferenceResolution = value; }
        public ScreenMatchMode screenMatchMode { get => m_ScreenMatchMode; set => m_ScreenMatchMode = value; }
        public float matchWidthOrHeight { get => m_MatchWidthOrHeight; set => m_MatchWidthOrHeight = value; }

        public float ComputeScale(float screenWidth, float screenHeight)
        {
            if (m_UiScaleMode != ScaleMode.ScaleWithScreenSize) return m_ScaleFactor;
            float wide = screenWidth / m_ReferenceResolution.x, high = screenHeight / m_ReferenceResolution.y;
            if (m_ScreenMatchMode == ScreenMatchMode.Expand) return Mathf.Min(wide, high);
            if (m_ScreenMatchMode == ScreenMatchMode.Shrink) return Mathf.Max(wide, high);
            // A weighted geometric mean, so that twice and half the size cancel out.
            float share = Mathf.Clamp01(m_MatchWidthOrHeight);
            return Mathf.Pow(wide, 1f - share) * Mathf.Pow(high, share);
        }
    }

    public class GraphicRaycaster : UIBehaviour
    {
        public enum BlockingObjects { None, TwoD, ThreeD, All }
        [SerializeField] bool m_IgnoreReversedGraphics = true;
        [SerializeField] BlockingObjects m_BlockingObjects;
        public bool ignoreReversedGraphics { get => m_IgnoreReversedGraphics; set => m_IgnoreReversedGraphics = value; }
        public BlockingObjects blockingObjects { get => m_BlockingObjects; set => m_BlockingObjects = value; }
        public virtual void Raycast(PointerEventData eventData, List<RaycastResult> resultAppendList)
        {
            var hits = new List<Hit>();
            Collect(this, eventData.position, hits);
            hits.Sort(Compare);
            foreach (var hit in hits) resultAppendList.Add(hit.Result);
        }

        readonly struct Hit
        {
            public readonly RaycastResult Result;
            public readonly bool Overlay;
            public readonly float CameraDepth;
            public readonly int SortingOrder, Depth;
            public Hit(RaycastResult result, bool overlay, float cameraDepth, int sortingOrder, int depth)
            { Result = result; Overlay = overlay; CameraDepth = cameraDepth; SortingOrder = sortingOrder; Depth = depth; }
        }

        // Unity's raycast order: overlay canvases above camera canvases, then
        // camera depth, canvas sorting order and the graphic's draw depth.
        static int Compare(Hit a, Hit b)
        {
            if (a.Overlay != b.Overlay) return a.Overlay ? -1 : 1;
            if (!a.Overlay && a.CameraDepth != b.CameraDepth) return b.CameraDepth.CompareTo(a.CameraDepth);
            if (a.SortingOrder != b.SortingOrder) return b.SortingOrder.CompareTo(a.SortingOrder);
            return b.Depth.CompareTo(a.Depth);
        }

        /// Every active GraphicRaycaster's hits at a screen position, topmost first.
        public static void RaycastAll(Vector2 position, List<RaycastResult> results)
        {
            var hits = new List<Hit>();
            foreach (var raycaster in Object.FindObjectsOfType<GraphicRaycaster>())
                if (raycaster.isActiveAndEnabled) Collect(raycaster, position, hits);
            hits.Sort(Compare);
            foreach (var hit in hits) results.Add(hit.Result);
        }

        // GraphicRaycaster.Raycast: the canvas's own graphics (not those of a
        // nested canvas) that are drawn, raycast targets, contain the point and
        // pass the CanvasGroup and mask filters above them.
        static void Collect(GraphicRaycaster raycaster, Vector2 position, List<Hit> hits)
        {
            var canvas = raycaster.GetComponent<Canvas>();
            if (canvas == null || !canvas.isActiveAndEnabled) return;
            // GraphicRaycaster.eventCamera: none for overlay (or a camera canvas
            // without a camera); a world-space canvas falls back to Camera.main.
            var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null
                : canvas.renderMode == RenderMode.WorldSpace ? canvas.worldCamera ?? Camera.main : canvas.worldCamera;
            if (canvas.renderMode == RenderMode.WorldSpace && camera == null) return;
            if (camera != null && !camera.pixelRect.Contains(position)) return;
            var sorting = canvas.overrideSorting || canvas.isRootCanvas ? canvas : canvas.rootCanvas;
            var graphics = canvas.GetComponentsInChildren<Graphic>();
            for (int i = 0; i < graphics.Length; i++)
            {
                var graphic = graphics[i];
                if (!graphic.raycastTarget || !graphic.isActiveAndEnabled || graphic.canvasRenderer.cull || graphic.canvas != canvas) continue;
                if (!RectTransformUtility.RectangleContainsScreenPoint(graphic.rectTransform, position, camera)) continue;
                if (!PassesFilters(graphic, position, camera)) continue;
                var result = new RaycastResult { gameObject = graphic.gameObject, depth = i, screenPosition = position,
                    distance = camera == null ? 0f : Vector3.Dot(graphic.transform.position - camera.transform.position, camera.transform.forward) };
                hits.Add(new Hit(result, camera == null, camera == null ? 0f : camera.depth, sorting.sortingOrder, i));
            }
        }

        static bool PassesFilters(Graphic graphic, Vector2 position, Camera camera)
        {
            bool groupsDone = false;
            for (var t = graphic.transform; t != null; t = t.parent)
            {
                var go = t.gameObject;
                if (!groupsDone && go.GetComponent<CanvasGroup>() is { enabled: true } group)
                {
                    if (!group.blocksRaycasts) return false;
                    if (group.ignoreParentGroups) groupsDone = true;
                }
                if (t != graphic.transform && t is RectTransform rect &&
                    (go.GetComponent<Mask>() is { } mask && mask.isActiveAndEnabled || go.GetComponent<RectMask2D>() is { } rectMask && rectMask.isActiveAndEnabled) &&
                    !RectTransformUtility.RectangleContainsScreenPoint(rect, position, camera)) return false;
                if (go.GetComponent<Canvas>() is { } c && c.isRootCanvas) break;
            }
            return true;
        }
    }

    public static class LayoutRebuilder
    {
        public static void ForceRebuildLayoutImmediate(RectTransform layoutRoot) => KatamariReroll.Host.Render.NativeLayout.Rebuild(layoutRoot);
        public static void MarkLayoutForRebuild(RectTransform rect) { }
    }

    public static class LayoutUtility
    {
        public static float GetPreferredWidth(RectTransform rect) => rect.GetComponent<ILayoutElement>()?.preferredWidth ?? rect.rect.width;
        public static float GetPreferredHeight(RectTransform rect) => rect.GetComponent<ILayoutElement>()?.preferredHeight ?? rect.rect.height;
    }
}
