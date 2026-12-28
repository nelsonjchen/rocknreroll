// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Text;
using Godot;
using U = UnityEngine;
using UI = UnityEngine.UI;
namespace KatamariReroll.Host.Render;

/// Shapes original-font text and authored size and colour spans in one paragraph.
sealed class NativeTextLayout : IDisposable
{
    internal readonly record struct Key(string Text, Font Font, int Size, int Alignment, Vector2 Box, bool Wrap, bool Truncate, float Spacing, bool Rich, bool BestFit, int Min, int Max, float SourceLineRatio = 0, float PixelScale = 1, Color? GraphicInk = null, int Authored = 0, bool ByInk = false, bool BreaksWords = false);
    readonly record struct Glyph(Rid Font, int Size, int Index, Vector2 Position, Color? Ink);
    // A string key makes a Variant per lookup, several for every glyph: keep them.
    internal static readonly Variant FontSizeKey="font_size", FontRidKey="font_rid", StartKey="start", IndexKey="index", RepeatKey="repeat", FlagsKey="flags", OffsetKey="offset", AdvanceKey="advance";
    sealed class FontHeights
    {
        readonly Dictionary<int, float> heights = new();
        internal FontHeights(Font font) => font.Changed += heights.Clear;
        internal float At(Font font, int pixels)
        {
            if (!heights.TryGetValue(pixels, out float height))
                heights.Add(pixels, height = font.GetHeight(pixels));
            return height;
        }
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Font, FontHeights> fontHeights = new();
    static FontHeights Heights(Font font) => fontHeights.GetValue(font, static source => new FontHeights(source));
    internal static void PrepareHeight(Font font, int pixels) => Heights(font).At(font, pixels);
    static float Advance(Key spec, int size, float fontHeight) => (spec.SourceLineRatio > 0 ? spec.SourceLineRatio * size : fontHeight) * spec.Spacing;
    internal static float LineRatio(U.Font font) => (U.RenderHost.Current as NativeRenderHost)?.FontLineRatio(font) ?? 0;
    public readonly Key Spec;
    public TextParagraph Paragraph { get; private set; }
    public int FontSize { get; private set; }
    public int VisibleLines { get; private set; }
    public float Height { get; private set; }
    int[] lineSizes;
    /// Text.alignByGeometry: each visible line's glyph pictures around its
    /// start on the baseline, y down. Null when the font's own lines align it.
    Rect2[] lineInk;
    internal Rect2 Ink => lineInk is {Length:>0} ? lineInk[0] : default;
    Glyph[][] colouredLines;
    NativeTextLayout effectLayout;
    float[] alignedWidths;
    /// The width a line is centred or right-aligned by.
    internal float AlignedWidth(int line)=>alignedWidths[line];
    bool ownsParagraph=true;
    static bool HasPlainGlyph(Key spec)
    {
        // With no rich tags, LineSize is exactly the trial size. A visible
        // character guarantees at least one paragraph line. Every visible
        // character must come from the primary font (no fallback font with
        // other metrics), so a line is never shorter than its height. This
        // covers accented names ('Café' tried 188 sizes, 55 ms). Keep empty or
        // control-only, rich and fallback-font text on the exhaustive path.
        if(spec.Text==null || (spec.Rich && spec.Text.IndexOf('<')>=0)) return false;
        bool visible=false;
        foreach(char c in spec.Text)
        {
            if(c is '\n' or '\r' or '\t' or ' ') continue;
            if(c<' ' || char.IsSurrogate(c) || !spec.Font.HasChar(c)) return false;
            visible=true;
        }
        return visible;
    }
    public NativeTextLayout(Key spec)
    {
        Spec=spec;
        long traceStart=MaterialBridge.TraceCompiles?System.Diagnostics.Stopwatch.GetTimestamp():0;int shapes=1;
        try
        {
            Build(spec, ref shapes);
            // Whole-pixel glyphs are a little wider for their size at some
            // window sizes: French "Attribution des touches" fits its row at
            // 1080 lines and lost its last word at 2160. Text that shows whole
            // at its authored size shows whole at every size, a pixel or two
            // smaller.
            if (spec.Authored > 0 && spec.PixelScale != 1 && Cut && !spec.BestFit)
            {
                using var authored = new NativeTextLayout(spec with { Size = spec.Authored, Box = spec.Box / spec.PixelScale, PixelScale = 1, Authored = 0 });
                for (int size = spec.Size - 1; !authored.Cut && Cut && size >= spec.Size * .9f; size--)
                {
                    Paragraph.Dispose(); colouredLines = null;
                    Build(spec with { Size = size }, ref shapes);
                }
                if (!authored.Cut && Cut) { Paragraph.Dispose(); colouredLines = null; Build(spec, ref shapes); }
            }
            // A word a little wider than its box is drawn a little smaller, not
            // broken: German "Meeresschneckenzucht" left its last letter alone
            // on a second line. Far too wide, it breaks as in REROLL, and in
            // Original REROLL always.
            // So is a text whose last words would be cut off: the goodbye
            // screen lost the "soon!" of "See you again soon!".
            if (spec.Authored > 0 && spec.Wrap && !spec.BestFit && (BreaksWord || LosesWords) && !spec.BreaksWords && Platform.GameSettings.WholeWords)
            {
                // The largest size with no word broken, for a text too long to show whole.
                int unbroken = BreaksWord ? 0 : FontSize, drawn = FontSize;
                for (int size = drawn - 1; (BreaksWord || LosesWords) && size >= spec.Size * .9f; size--)
                {
                    Paragraph.Dispose(); colouredLines = null;
                    Build(spec with { Size = size }, ref shapes);
                    if (unbroken == 0 && !BreaksWord) unbroken = size;
                }
                if (BreaksWord || LosesWords) { Paragraph.Dispose(); colouredLines = null; Build(spec with { Size = unbroken > 0 ? unbroken : drawn }, ref shapes); }
            }
        }
        finally
        {
            double ms=traceStart==0?0:(System.Diagnostics.Stopwatch.GetTimestamp()-traceStart)*1000.0/System.Diagnostics.Stopwatch.Frequency;
            if(ms>5)GD.Print($"[hitch] text layout {ms:0.0} ms: {shapes} shapes, size {FontSize} (best fit {spec.BestFit} {spec.Min}-{spec.Max}) '{spec.Text?.Replace('\n',' ')}' frame {Engine.GetProcessFrames()}");
        }
    }
    /// Truncation dropped lines.
    bool Cut => VisibleLines < Paragraph.GetLineCount();
    /// Truncation dropped a line with something on it. Plain text only.
    bool LosesWords
    {
        get
        {
            string text = Spec.Text;
            if (!Cut || (Spec.Rich && text.IndexOf('<') >= 0)) return false;
            text = text.Replace("\r", "");
            int start = Paragraph.GetLineRange(VisibleLines).X;
            return start < text.Length && !string.IsNullOrWhiteSpace(text[start..]);
        }
    }
    /// A line ends between two letters of one word, or between a word and
    /// the mark after it: German "Überspr." left its full stop alone.
    /// Plain text only.
    bool BreaksWord
    {
        get
        {
            int lines = Paragraph.GetLineCount();
            string text = Spec.Text;
            if (lines < 2 || (Spec.Rich && text.IndexOf('<') >= 0)) return false;
            text = text.Replace("\r", "");
            for (int line = 1; line < lines; line++)
            {
                int start = Paragraph.GetLineRange(line).X;
                if (start > 0 && start < text.Length && InWord(text[start - 1]) && (InWord(text[start]) || ClosingMarks.Contains(text[start]))) return true;
            }
            return false;
        }
    }
    const string ClosingMarks = ".,:;!?…)]»”’\"'";
    // Scripts written with spaces: Japanese (from U+2E80) may break anywhere.
    static bool InWord(char c) => c < 0x2E80 && char.IsLetter(c);
    void Build(Key spec, ref int shapes)
    {
        const char hardBreak='\u2029';
        int min=Math.Max(1,spec.Min), max=Math.Max(min,spec.Max);
        int size=spec.BestFit ? max : Math.Max(1,spec.Size);
        var heights = Heights(spec.Font);
        float HeightOf(int pixels) => heights.At(spec.Font, pixels);
        // Unity's legacy generator breaks on LF and skips CR. Godot gives LF
        // a space advance, so shape it as a zero-width paragraph separator
        // to preserve the hard break and bidi boundary even during wrapping.
        string text=spec.Text.Replace("\r", "").Replace('\n',hardBreak);
        bool hasTags = spec.Rich && text.IndexOf('<') >= 0;
        bool customSizes = hasTags && spec.Text.Contains("<size", StringComparison.OrdinalIgnoreCase);
        List<NativeRichText.Span> spans=null;
        void Shape(TextParagraph p, int pixels)
        {
            // A box measured from its text is that wide to within rounding.
            p.Width=Math.Max(.001f,spec.Box.X+.001f);
            p.Alignment=spec.Alignment%3==1 ? HorizontalAlignment.Center : spec.Alignment%3==2 ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            p.BreakFlags=TextServer.LineBreakFlag.Mandatory | (spec.Wrap ? TextServer.LineBreakFlag.WordBound | TextServer.LineBreakFlag.Adaptive : TextServer.LineBreakFlag.None);
            p.LineSpacing=(int)Math.Round(HeightOf(pixels)*(spec.Spacing-1));
            if(hasTags)
            {
                float richScale=spec.BestFit ? spec.PixelScale*pixels/Math.Max(1,spec.Size) : spec.PixelScale;
                spans=NativeRichText.Sizes(text,pixels,richScale);
                foreach(var span in spans) { GlyphPages.Prepare(spec.Font,span.Size); p.AddString(span.Text,spec.Font,span.Size); }
            }
            else if (!spec.Rich || text.Length > 0) { GlyphPages.Prepare(spec.Font,pixels); p.AddString(text,spec.Font,pixels); }
            // Unity supplies an implicit end-of-text break. If the text itself
            // ends with a break, keep the resulting empty line in Godot too.
            // Godot 4.8 shapes neighbouring strings alike in font, size and
            // language as one, which joins this mark to the break and loses
            // the line; a language of its own keeps it apart.
            string lastRun=hasTags ? (spans.Count==0 ? "" : spans[^1].Text) : text;
            if(lastRun.EndsWith(hardBreak)) p.AddString("\u200b",spec.Font,pixels,"en");
        }
        int LineSize(TextParagraph p,int line)
        {
            int largest=size;
            if(customSizes)
                foreach(var glyph in TextServerManager.GetPrimaryInterface().Glyphs(p.GetLineRid(line)))largest=Math.Max(largest,(int)glyph[FontSizeKey]);
            return largest;
        }
        bool Fits(TextParagraph p)
        {
            float height=0,top=0;
            for(int line=0;line<p.GetLineCount();line++)
            {
                int lineSize=LineSize(p,line);
                float fontHeight=HeightOf(lineSize);
                height=Math.Max(height,top+fontHeight);
                top+=Advance(spec,lineSize,fontHeight);
            }
            if (height>spec.Box.Y+.001f) return false;
            for (int i=0;i<p.GetLineCount();i++) if (p.GetLineSize(i).X>spec.Box.X+.001f) return false;
            return true;
        }
        // Every nonempty plain paragraph needs at least Font.GetHeight(size)
        // for its first line, independently of wrapping and line spacing.
        // Test that exact metric at each size; no monotonic/binary-search
        // assumption. Avoid shaping/rasterizing glyphs at guaranteed failures.
        if(spec.BestFit && size>min && HasPlainGlyph(spec))
            while(size>min && HeightOf(size)>spec.Box.Y+.001f) size--;
        var paragraph=new TextParagraph();
        Shape(paragraph, size);
        while (spec.BestFit && size>min && !Fits(paragraph))
        {
            paragraph.Clear();
            Shape(paragraph, --size);
            shapes++;
        }
        Paragraph=paragraph; FontSize=size;
        lineSizes=new int[paragraph.GetLineCount()];
        alignedWidths=new float[lineSizes.Length];
        // The letters as Godot numbers them, where alignment must leave spaces out.
        var runes=spec.Wrap && spec.Alignment%3!=0 && lineSizes.Length>1
            ? new List<Rune>((spans==null ? text : string.Concat(spans.ConvertAll(span=>span.Text))).EnumerateRunes()) : null;
        float height=0,top=0; int count=0;
        for (int i=0;i<paragraph.GetLineCount();i++)
        {
            lineSizes[i]=LineSize(paragraph,i);
            alignedWidths[i]=WidthToAlign(runes,paragraph,i);
            float line=HeightOf(lineSizes[i]);
            float next=Math.Max(height,top+line);
            if (spec.Truncate && next>spec.Box.Y+.001f) break;
            height=next;top+=Advance(spec,lineSizes[i],line); count++;
        }
        VisibleLines=count; Height=height;
        lineInk=null;
        if(spec.ByInk) MeasureInk();
        if(spans!=null && spans.Exists(span=>span.Ink.HasValue)) BuildColouredLines(spans);
    }
    // Unity aligns the glyphs' quads, and each quad has a pixel to spare around
    // its picture: REROLL's own "44 個分の大きさ" (sizes 90 and 36) measures 332 x 62.
    void MeasureInk()
    {
        var server=TextServerManager.GetPrimaryInterface();
        lineInk=new Rect2[VisibleLines];
        for(int line=0;line<VisibleLines;line++)
        {
            float x=0; bool any=false;
            foreach(var glyph in server.Glyphs(Paragraph.GetLineRid(line)))
            {
                var font=glyph[FontRidKey].AsRid();
                float advance=(float)glyph[AdvanceKey]*(int)glyph[RepeatKey];
                int index=(int)glyph[IndexKey];
                if(font.IsValid && index!=0) // 0: the places between Japanese letters where a line may break
                {
                    var bounds=GlyphInk(server,font,(int)glyph[FontSizeKey],index);
                    if(bounds.Size.X>0 && bounds.Size.Y>0)
                    {
                        bounds.Position+=new Vector2(x,0)+glyph[OffsetKey].AsVector2();
                        lineInk[line]=any ? lineInk[line].Merge(bounds) : bounds; any=true;
                    }
                }
                x+=advance;
            }
            if(any) lineInk[line]=lineInk[line].Grow(1);
        }
    }
    // The outline's bounds, y down, out to whole pixels. Godot fits outlines to
    // the pixels of the size asked for, which the drawn glyphs are not: ask for
    // a size so large that it makes no difference.
    static Rect2 GlyphInk(TextServer server,Rid font,int size,int index)
    {
        using var contours=server.FontGetGlyphContours(font,1000,index);
        if(!contours.TryGetValue("points",out var value)) return default;
        var points=value.AsVector3Array();
        if(points.Length==0) return default;
        float left=float.MaxValue,top=float.MaxValue,right=float.MinValue,bottom=float.MinValue;
        foreach(var point in points)
        {
            left=Math.Min(left,point.X);right=Math.Max(right,point.X);
            top=Math.Min(top,point.Y);bottom=Math.Max(bottom,point.Y);
        }
        float scale=size/1000f;
        left=MathF.Floor(left*scale);top=MathF.Floor(top*scale);
        return new Rect2(left,top,MathF.Ceiling(right*scale)-left,MathF.Ceiling(bottom*scale)-top);
    }
    void BuildColouredLines(List<NativeRichText.Span> spans)
    {
        // Godot glyph clusters index Unicode scalars in the full paragraph,
        // including when a wrapped line starts midway through a span.
        var inks=new List<Color?>();
        foreach(var span in spans)
            foreach(var rune in span.Text.EnumerateRunes()) inks.Add(span.Ink);
        var server=TextServerManager.GetPrimaryInterface();
        colouredLines=new Glyph[VisibleLines][];
        for(int line=0;line<VisibleLines;line++)
        {
            var rid=Paragraph.GetLineRid(line);
            var glyphs=new List<Glyph>();
            float x=0;
            bool preserveMissing=server.ShapedTextGetPreserveInvalid(rid) || server.ShapedTextGetPreserveControl(rid);
            foreach(var glyph in server.Glyphs(rid))
            {
                var font=glyph[FontRidKey].AsRid();
                int start=(int)glyph[StartKey], size=(int)glyph[FontSizeKey], index=(int)glyph[IndexKey], repeat=(int)glyph[RepeatKey];
                var flags=(TextServer.GraphemeFlag)(int)glyph[FlagsKey];
                var offset=glyph[OffsetKey].AsVector2();
                float advance=(float)glyph[AdvanceKey];
                for(int j=0;j<repeat;j++,x+=advance)
                    if(font.IsValid || preserveMissing && (flags & TextServer.GraphemeFlag.Virtual)==0)
                        glyphs.Add(new(font,size,index,new Vector2(x,0)+offset, start>=0 && start<inks.Count ? inks[start] : null));
            }
            colouredLines[line]=glyphs.ToArray();
        }
    }
    // Unity leaves the spaces a line wraps at out of centring and right
    // alignment: ASCII spaces, not tabs or no-break spaces, which some fonts draw
    // with the same glyph. Spaces before a newline and on the last line count.
    static float WidthToAlign(List<Rune> runes,TextParagraph paragraph,int line)
    {
        float width=paragraph.GetLineWidth(line);
        if(runes==null || line==paragraph.GetLineCount()-1) return width;
        float spaces=0;
        foreach(var glyph in TextServerManager.GetPrimaryInterface().Glyphs(paragraph.GetLineRid(line)))
        {
            if(((TextServer.GraphemeFlag)(int)glyph[FlagsKey] & TextServer.GraphemeFlag.BreakHard)!=0) return width;
            float advance=(float)glyph[AdvanceKey]*(int)glyph[RepeatKey];
            int start=(int)glyph[StartKey];
            if(start>=0 && start<runes.Count && runes[start].Value==' ') spaces+=advance;
            else if(advance>0) spaces=0;
        }
        return width-spaces;
    }
    public bool HasInlineColor => colouredLines != null;
    public NativeTextLayout ForEffects()
    {
        if(!HasInlineColor) return this;
        // Shadow and outline commands share the same metrics and glyphs. The
        // primary layout owns the paragraph and the uncoloured drawing view.
        if(effectLayout!=null) return effectLayout;
        effectLayout=(NativeTextLayout)MemberwiseClone();
        effectLayout.colouredLines=null;
        effectLayout.ownsParagraph=false;
        return effectLayout;
    }
    public void Draw(Rid item,Vector2 topLeft,Color color,Vector2 offset=default)
    {
        float y=topLeft.Y+(Spec.Alignment/3==1 ? (Spec.Box.Y-Height)/2 : Spec.Alignment/3==2 ? Spec.Box.Y-Height : 0);
        var server=TextServerManager.GetPrimaryInterface();
        var heights=Heights(Spec.Font);
        if(lineInk is {Length:>0})
        {
            // Top of the first line's glyphs to the bottom of the last line's.
            float last=0;
            for(int i=1;i<VisibleLines;i++) last+=Advance(Spec,lineSizes[i-1],heights.At(Spec.Font,lineSizes[i-1]))+Spec.Font.GetAscent(lineSizes[i])-Spec.Font.GetAscent(lineSizes[i-1]);
            float top=lineInk[0].Position.Y, bottom=last+lineInk[^1].End.Y;
            y=topLeft.Y+(Spec.Alignment/3==1 ? (Spec.Box.Y-bottom-top)/2 : Spec.Alignment/3==2 ? Spec.Box.Y-bottom : -top)-Spec.Font.GetAscent(lineSizes[0]);
        }
        for (int i=0;i<VisibleLines;i++)
        {
            float width=alignedWidths[i];
            float x=topLeft.X+(Spec.Alignment%3==1 ? (Spec.Box.X-width)/2 : Spec.Alignment%3==2 ? Spec.Box.X-width : 0);
            if(lineInk!=null)
                x=topLeft.X+(Spec.Alignment%3==1 ? (Spec.Box.X-lineInk[i].Position.X-lineInk[i].End.X)/2 : Spec.Alignment%3==2 ? Spec.Box.X-lineInk[i].End.X : -lineInk[i].Position.X);
            var baseline=new Vector2(x,y+Spec.Font.GetAscent(lineSizes[i]))+offset;
            if(colouredLines==null) server.ShapedTextDraw(Paragraph.GetLineRid(i),item,baseline,-1,-1,color);
            else
            {
                foreach(var glyph in colouredLines[i])
                {
                    var ink=color*(glyph.Ink ?? Spec.GraphicInk ?? Colors.White);
                    if(glyph.Font.IsValid) server.FontDrawGlyph(glyph.Font,item,glyph.Size,baseline+glyph.Position,glyph.Index,ink);
                    else server.DrawHexCodeBox(item,glyph.Size,baseline+glyph.Position,glyph.Index,ink);
                }
            }
            y+=Advance(Spec,lineSizes[i],heights.At(Spec.Font,lineSizes[i]));
        }
    }
    public void Dispose(){if(ownsParagraph)Paragraph.Dispose();}
}

public partial class NativeCanvas
{
    readonly Dictionary<UI.Text,NativeTextLayout> textLayouts=new();
    List<(Color Color,Vector2 Offset,bool Foreground)> textPasses=new(), previousTextPasses=new();
    void DrawOriginalText(UI.Text text,Rect2 bounds,Color color,float scale,float groupAlpha)
    {
        var font=text.font?.godotFont;
        if (font==null || string.IsNullOrEmpty(text.text)) return;
        Color? graphicInk=null;
        if(text.supportRichText && text.text.Contains("<color",StringComparison.OrdinalIgnoreCase))
        {
            var baseColor=MeshBridge.Color(text.color);
            baseColor.A=1;
            graphicInk=baseColor;
        }
        var spec=new NativeTextLayout.Key(text.text,font,(int)(text.fontSize*scale),(int)text.alignment,bounds.Size,
            text.horizontalOverflow==UI.HorizontalWrapMode.Wrap,text.verticalOverflow==UI.VerticalWrapMode.Truncate,
            text.lineSpacing,text.supportRichText,text.resizeTextForBestFit,(int)(text.resizeTextMinSize*scale),(int)(text.resizeTextMaxSize*scale),NativeTextLayout.LineRatio(text.font),scale,graphicInk,text.fontSize,text.alignByGeometry,!Platform.GameSettings.WholeWords);
        if (!textLayouts.TryGetValue(text,out var layout) || layout.Spec!=spec)
        {
            if (Cache)
            {
                var previous=layout;
                layout=SharedTextLayouts.Acquire(spec,this,text);
                if (previous!=null) SharedTextLayouts.Release(previous);
            }
            else if (DebugGraphicDetails == null) { layout?.Dispose(); layout=new NativeTextLayout(spec); }
            else layout=ReplaceTextLayoutMeasured(text,layout,spec);
            textLayouts[text]=layout;
        }
        bool hasEffects=false;
        if (Cache) { foreach (var effect in CanvasNode.Of(text.gameObject).Shadows) if (LiveOnActive(effect)) { hasEffects=true; break; } }
        else foreach (var component in text.gameObject.components) if (component is UI.Shadow { isActiveAndEnabled: true }) { hasEffects=true; break; }
        var foreground=color;
        if(layout.HasInlineColor)
        {
            foreground=MeshBridge.Color(text.canvasRenderer.GetColor());
            foreground.A=color.A;
        }
        if (!hasEffects) { currentItem.DrawText(layout,bounds.Position,foreground,default); return; }
        var passes=textPasses;
        passes.Clear(); passes.Add((foreground,Vector2.Zero,true));
        float inheritedAlpha=groupAlpha*text.canvasRenderer.GetAlpha()*text.canvasRenderer.GetColor().a;
        foreach (var component in text.gameObject.components)
        {
            if (component is not UI.Shadow effect || !effect.isActiveAndEnabled) continue;
            var distance=new Vector2(effect.effectDistance.x,-effect.effectDistance.y)*scale;
            var originals=passes; passes=previousTextPasses; previousTextPasses=originals;
            passes.Clear();
            int count=effect is UI.Outline ? 4 : 1;
            for(int i=0;i<count;i++)
            {
                var offset=i switch { 0=>distance, 1=>new Vector2(distance.X,-distance.Y), 2=>new Vector2(-distance.X,distance.Y), _=>-distance };
                foreach (var original in originals)
                {
                    var ink=MeshBridge.Color(effect.effectColor); ink.A*=effect.useGraphicAlpha ? original.Color.A : inheritedAlpha;
                    passes.Add((ink,original.Offset+offset,false));
                }
            }
            passes.AddRange(originals);
        }
        textPasses=passes;
        foreach (var pass in passes) currentItem.DrawText(pass.Foreground ? layout : layout.ForEffects(),bounds.Position,pass.Color,pass.Offset);
    }
    void RetireTextLayouts()
    {
        List<UI.Text> destroyed=null;
        foreach (var text in textLayouts.Keys) if (!text) (destroyed??=new()).Add(text);
        if (destroyed!=null) foreach (var text in destroyed) { ReleaseTextLayout(textLayouts[text]); textLayouts.Remove(text); }
        if (Cache) SharedTextLayouts.Trim();
    }
    internal static string SharedTextLayoutHits()
    {
        var text=$"{SharedTextLayouts.Hits}/{SharedTextLayouts.Hits+SharedTextLayouts.Misses}";
        SharedTextLayouts.Hits=SharedTextLayouts.Misses=0; return text;
    }
    static void ReleaseTextLayout(NativeTextLayout layout)
    {
        if (Cache) SharedTextLayouts.Release(layout); else layout.Dispose();
    }
    /// Text layouts shared by key across Texts and canvases. A layout depends
    /// on its key alone, so equal keys draw the same glyphs. The King's
    /// message pops each character in through the same run of sizes, so
    /// characters reuse layouts that earlier ones shaped. Layouts no Text uses
    /// stay for reuse, up to a bound, and the least recently used go first.
    internal static class SharedTextLayouts
    {
        sealed class Entry { public (NativeTextLayout.Key,bool) Key; public NativeTextLayout Layout; public int Refs; public long LastUse; }
        // WholeWords changes with the preset, also during a session.
        static readonly Dictionary<(NativeTextLayout.Key,bool),Entry> entries=new();
        static readonly Dictionary<NativeTextLayout,Entry> byLayout=new(ReferenceEqualityComparer.Instance);
        static long uses;
        static int unused;
        const int KeepUnused=512;
        public static int Hits, Misses;
        public static NativeTextLayout Acquire(NativeTextLayout.Key spec,NativeCanvas canvas,UI.Text text)
        {
            var key=(spec,Platform.GameSettings.WholeWords);
            if (entries.TryGetValue(key,out var entry)) Hits++;
            else
            {
                Misses++;
                var layout=DebugGraphicDetails==null ? new NativeTextLayout(spec) : canvas.ReplaceTextLayoutMeasured(text,null,spec);
                entries[key]=entry=new Entry { Key=key, Layout=layout };
                byLayout[layout]=entry;
                unused++;
            }
            if (entry.Refs++==0) unused--;
            entry.LastUse=++uses;
            return entry.Layout;
        }
        public static void Release(NativeTextLayout layout)
        {
            if (!byLayout.TryGetValue(layout,out var entry)) { layout.Dispose(); return; }
            if (--entry.Refs==0) { unused++; entry.LastUse=++uses; }
        }
        public static void Trim()
        {
            if (unused<=KeepUnused) return;
            var idle=new List<Entry>();
            foreach (var entry in entries.Values) if (entry.Refs==0) idle.Add(entry);
            idle.Sort((a,b)=>a.LastUse.CompareTo(b.LastUse));
            for (int i=0;i<idle.Count-KeepUnused/2;i++)
            {
                var entry=idle[i];
                entries.Remove(entry.Key); byLayout.Remove(entry.Layout);
                entry.Layout.Dispose(); unused--;
            }
        }
    }
}
