// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

// TextMesh Pro surface used by Reroll: TextMeshProUGUI labels in a few
// dialogs and the HUD. Drawn by the UI host like UI.Text.
namespace TMPro
{
    public enum TextAlignmentOptions
    {
        TopLeft = 257, Top = 258, TopRight = 260, Left = 513, Center = 514, Right = 516,
        BottomLeft = 1025, Bottom = 1026, BottomRight = 1028, Midline = 4610, Justified = 520, Flush = 528,
    }

    public enum TextOverflowModes { Overflow, Ellipsis, Masking, Truncate, ScrollRect, Page, Linked }
    [Flags] public enum FontStyles { Normal = 0, Bold = 1, Italic = 2, Underline = 4, LowerCase = 8, UpperCase = 16, SmallCaps = 32, Strikethrough = 64 }

    public class TMP_FontAsset : ScriptableObject
    {
        [Serializable] public class FaceInfo
        {
            public string Name;
            public float PointSize, Scale = 1, LineHeight, Baseline, Ascender, Descender, Padding, AtlasWidth, AtlasHeight;
        }
        [Serializable] public class GlyphInfo
        {
            public int id;
            public float x, y, width, height, xOffset, yOffset, xAdvance, scale = 1;
        }
        public FaceInfo m_fontInfo = new();
        public List<GlyphInfo> m_glyphInfoList = new();
        public Texture2D atlas;
        public List<TMP_FontAsset> fallbackFontAssets = new();
        public float normalStyle, normalSpacingOffset, boldStyle = .75f, boldSpacing = 7, italicStyle = 35;
        public Font sourceFontFile;
        public Material material;
    }

    // Inline <sprite> sources (TMP 1.x layout): pixel rects on spriteSheet with
    // glyph-style offsets/advance, scaled to the text's font ascender.
    [Serializable] public class TMP_Sprite
    {
        public int id, hashCode, unicode;
        public float x, y, width, height, xOffset, yOffset, xAdvance, scale = 1;
        public string name;
        public Vector2 pivot;
        public Sprite sprite;
    }
    public class TMP_SpriteAsset : ScriptableObject
    {
        public int hashCode;
        public Material material;
        public Texture spriteSheet;
        public List<TMP_Sprite> spriteInfoList = new();
        public List<TMP_SpriteAsset> fallbackSpriteAssets = new();
    }

    public struct TMP_CharacterInfo
    {
        public char character;
        public bool isVisible;
        public int index;
    }

    public class TMP_TextInfo
    {
        public int characterCount;
        public int lineCount = 1;
        public TMP_CharacterInfo[] characterInfo = Array.Empty<TMP_CharacterInfo>();
    }

    public abstract class TMP_Text : MaskableGraphic, ILayoutElement
    {
        [SerializeField] protected string m_text = "";
        [SerializeField] protected Color m_fontColor = Color.white;
        public override Color color {get=>m_fontColor;set{m_fontColor=value;SetVerticesDirty();}}
        [SerializeField] protected TMP_FontAsset m_fontAsset;
        [SerializeField] protected TMP_SpriteAsset m_spriteAsset;
        public TMP_SpriteAsset spriteAsset { get => m_spriteAsset; set { m_spriteAsset = value; SetVerticesDirty(); } }
        [SerializeField] protected Material m_sharedMaterial;
        [SerializeField] protected float m_fontSize = 36f;
        [SerializeField] protected TextAlignmentOptions m_textAlignment = TextAlignmentOptions.TopLeft;
        [SerializeField] protected bool m_enableWordWrapping = true;
        [SerializeField] protected bool m_isRichText = true;
        [SerializeField] protected bool m_enableAutoSizing;
        [SerializeField] protected FontStyles m_fontStyle;
        [SerializeField] protected TextOverflowModes m_overflowMode;
        [SerializeField] protected float m_characterSpacing, m_lineSpacing;
        [NonSerialized] readonly TMP_TextInfo info = new();

        public virtual string text
        {
            get => m_text;
            set
            {
                value ??= "";
                if (m_text == value) return;
                m_text = value;
                SetVerticesDirty();
            }
        }

        public TMP_FontAsset font { get => m_fontAsset; set { m_fontAsset = value; SetAllDirty(); } }
        public Material fontSharedMaterial { get => m_sharedMaterial; set { m_sharedMaterial = value; SetMaterialDirty(); } }
        public Material fontMaterial { get => m_sharedMaterial; set { m_sharedMaterial = value; SetMaterialDirty(); } }
        public float fontSize { get => m_fontSize; set { m_fontSize = value; SetVerticesDirty(); } }
        public TextAlignmentOptions alignment { get => m_textAlignment; set { m_textAlignment = value; SetVerticesDirty(); } }
        public bool enableWordWrapping { get => m_enableWordWrapping; set => m_enableWordWrapping = value; }
        public bool richText { get => m_isRichText; set => m_isRichText = value; }
        public bool enableAutoSizing { get => m_enableAutoSizing; set => m_enableAutoSizing = value; }
        public FontStyles fontStyle { get => m_fontStyle; set { m_fontStyle = value; SetVerticesDirty(); } }
        public TextOverflowModes overflowMode { get => m_overflowMode; set => m_overflowMode = value; }
        public float characterSpacing { get => m_characterSpacing; set => m_characterSpacing = value; }
        public float lineSpacing { get => m_lineSpacing; set => m_lineSpacing = value; }
        [SerializeField] protected int m_maxVisibleCharacters = 99999, m_maxVisibleLines = 99999;
        public int maxVisibleCharacters { get => m_maxVisibleCharacters; set {m_maxVisibleCharacters=value;SetVerticesDirty();} }
        public int maxVisibleLines { get => m_maxVisibleLines; set {m_maxVisibleLines=value;SetVerticesDirty();} }
        public bool isTextOverflowing => false;
        public float preferredWidth => TextMetrics.Width(m_fontAsset?.sourceFontFile, (int)m_fontSize, m_text);
        public float preferredHeight => TextMetrics.Height(m_fontAsset?.sourceFontFile, (int)m_fontSize, m_text, 1f);

        public TMP_TextInfo textInfo
        {
            get
            {
                ForceMeshUpdate();
                return info;
            }
        }

        public void ForceMeshUpdate()
        {
            var visible = TextMetrics.Strip(m_text);
            info.characterCount = visible.Length;
            info.lineCount = visible.Split('\n').Length;
            if (info.characterInfo.Length < visible.Length) info.characterInfo = new TMP_CharacterInfo[visible.Length];
            for (var i = 0; i < visible.Length; i++)
                info.characterInfo[i] = new TMP_CharacterInfo { character = visible[i], isVisible = !char.IsWhiteSpace(visible[i]), index = i };
        }

        public void SetText(string sourceText) => text = sourceText;
        public void SetText(string sourceText, float arg0) => text = sourceText.Replace("{0}", arg0.ToString());
        public Vector2 GetPreferredValues() => new(preferredWidth, preferredHeight);
        public Vector2 GetPreferredValues(string value) => new(TextMetrics.Width(m_fontAsset?.sourceFontFile, (int)m_fontSize, value), TextMetrics.Height(m_fontAsset?.sourceFontFile, (int)m_fontSize, value, 1f));
    }

    public class TextMeshProUGUI : TMP_Text { }

    public class TextMeshPro : TMP_Text { }

    public class TMP_InputField : Selectable
    {
        [Serializable] public class SubmitEvent : UnityEvent<string> { }
        [Serializable] public class OnChangeEvent : UnityEvent<string> { }

        [SerializeField] TMP_Text m_TextComponent;
        [SerializeField] protected string m_Text = "";
        [SerializeField] SubmitEvent m_OnEndEdit = new();
        [SerializeField] SubmitEvent m_OnSubmit = new();
        [SerializeField] OnChangeEvent m_OnValueChanged = new();

        public TMP_Text textComponent { get => m_TextComponent; set => m_TextComponent = value; }
        public SubmitEvent onEndEdit { get => m_OnEndEdit; set => m_OnEndEdit = value; }
        public SubmitEvent onSubmit { get => m_OnSubmit; set => m_OnSubmit = value; }
        public OnChangeEvent onValueChanged { get => m_OnValueChanged; set => m_OnValueChanged = value; }
        public bool isFocused { get; private set; }

        public string text
        {
            get => m_Text;
            set
            {
                value ??= "";
                if (m_Text == value) return;
                m_Text = value;
                if (m_TextComponent != null) m_TextComponent.text = value;
                m_OnValueChanged.Invoke(value);
            }
        }

        public void ActivateInputField() => isFocused = true;

        public void DeactivateInputField()
        {
            isFocused = false;
            m_OnEndEdit.Invoke(m_Text);
        }
    }
}
