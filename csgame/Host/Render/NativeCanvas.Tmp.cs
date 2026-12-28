// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using TMPro;
using U=UnityEngine;
using UI=UnityEngine.UI;
namespace KatamariReroll.Host.Render;

public partial class NativeCanvas
{
    static readonly ConditionalWeakTable<TMP_FontAsset,Dictionary<int,TMP_FontAsset.GlyphInfo>> tmpGlyphIndices=new();
    readonly ConditionalWeakTable<TMP_Text,TmpCachedLayout> tmpLayouts=new();
    sealed class TmpCachedLayout {public (string,TMP_FontAsset,float,float,float,float,bool,bool,FontStyles,int,int) Key;public TmpLayout Layout;}
    static int TmpAlignment(TextAlignmentOptions alignment)
    {
        int bits=(int)alignment;
        return ((bits&0x400)!=0?2:(bits&0x200)!=0?1:0)*3+((bits&4)!=0?2:(bits&2)!=0?1:0);
    }
    // Static TMP atlases carry their own glyph advances and baseline; they do not
    // require the original development TTF to be present in a retail build.
    internal readonly record struct TmpGlyph(TMP_FontAsset Font,TMP_FontAsset.GlyphInfo Glyph,float X,int Line);
    internal readonly record struct TmpInlineSprite(TMP_SpriteAsset Asset,TMP_Sprite Sprite,float X,int Line,float Scale,bool Tint);
    internal sealed record TmpLayout(List<TmpGlyph> Glyphs,List<float> Widths,float Scale,float Advance)
    {
        public List<TmpInlineSprite> Sprites { get; init; } = new();
    }
    // Rich-text <sprite> tags become private-use markers before the other tags
    // are stripped, so they keep their place in wrapping and alignment.
    const char SpriteMarker='\uE000';
    static readonly System.Text.RegularExpressions.Regex spriteTag=new(@"<sprite(?:=(?:""(?<asset>[^""]*)""|(?<value>[^\s>]+)))?(?<attributes>[^>]*)>",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    static readonly System.Text.RegularExpressions.Regex spriteAttribute=new(@"(?<key>index|name|tint)\s*=\s*(?:""(?<value>[^""]*)""|(?<value>[^\s>]+))",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    static readonly Dictionary<string,TMP_SpriteAsset> namedSpriteAssets=new();
    static TMP_SpriteAsset SpriteAsset(string name)
    {
        // TMP_Settings.defaultSpriteAssetPath is "Sprite Assets/".
        if(!namedSpriteAssets.TryGetValue(name,out var asset)) namedSpriteAssets[name]=asset=U.Resources.Load<TMP_SpriteAsset>("Sprite Assets/"+name);
        return asset;
    }
    static (TMP_SpriteAsset Asset,TMP_Sprite Sprite,bool Tint) ResolveSprite(TMP_Text text,System.Text.RegularExpressions.Match tag)
    {
        string assetName=tag.Groups["asset"].Success?tag.Groups["asset"].Value:null,value=tag.Groups["value"].Success?tag.Groups["value"].Value:null;
        int index=-1;string spriteName=null;bool tint=false;
        if(assetName==null && value!=null){if(int.TryParse(value,out var direct))index=direct;else assetName=value;}
        foreach(System.Text.RegularExpressions.Match attribute in spriteAttribute.Matches(tag.Groups["attributes"].Value))
        {
            if(attribute.Groups["key"].Value.Equals("index",StringComparison.OrdinalIgnoreCase))int.TryParse(attribute.Groups["value"].Value,out index);
            else if(attribute.Groups["key"].Value.Equals("tint",StringComparison.OrdinalIgnoreCase))tint=attribute.Groups["value"].Value=="1";
            else spriteName=attribute.Groups["value"].Value;
        }
        var asset=assetName!=null?SpriteAsset(assetName):text.spriteAsset??SpriteAsset("Default Sprite Asset");
        if(asset==null)return default;
        var sprite=spriteName!=null?asset.spriteInfoList.Find(e=>e.name==spriteName):index>=0&&index<asset.spriteInfoList.Count?asset.spriteInfoList[index]:null;
        return sprite==null?default:(asset,sprite,tint);
    }
    internal static TmpLayout LayoutTmp(TMP_Text text,float width)
    {
        var font=text.font; var face=font.m_fontInfo;
        float scale=text.fontSize/Math.Max(1,face.PointSize)*(face.Scale==0?1:face.Scale);
        var glyphs=new List<TmpGlyph>();var widths=new List<float>();float x=0;int line=0;
        var inline=new List<(TMP_SpriteAsset Asset,TMP_Sprite Sprite,bool Tint)>();
        string content=text.text??"";
        if(text.richText && content.IndexOf("<sprite",StringComparison.OrdinalIgnoreCase)>=0)
            content=spriteTag.Replace(content,m=>{var found=ResolveSprite(text,m);if(found.Sprite==null)return "";inline.Add(found);return ((char)(SpriteMarker+inline.Count-1)).ToString();});
        if(text.richText)content=UI.TextMetrics.Strip(content);
        // TMP scales inline sprites to the font ascender (TMP_Text sprite path).
        float SpriteScale(TMP_Sprite sprite)=>face.Ascender/Math.Max(1,sprite.height)*sprite.scale*scale;
        bool IsSprite(char c)=>c>=SpriteMarker && c<SpriteMarker+inline.Count;
        var sprites=new List<TmpInlineSprite>();
        if((text.fontStyle&FontStyles.UpperCase)!=0) content=content.ToUpperInvariant();
        if((text.fontStyle&FontStyles.LowerCase)!=0) content=content.ToLowerInvariant();
        // Keep a word together when it fits; overlong words wrap at glyph edges.
        float WordWidth(int start)
        {
            float result=0;
            for(int j=start;j<content.Length && !char.IsWhiteSpace(content[j]);j++)
            {if(IsSprite(content[j])){var placed=inline[content[j]-SpriteMarker];result+=placed.Sprite.xAdvance*SpriteScale(placed.Sprite)+text.characterSpacing*scale;continue;}var found=FindTmpGlyph(font,content[j],new());if(found.Glyph!=null) result+=(found.Glyph.xAdvance+text.characterSpacing+found.Font.normalSpacingOffset)*text.fontSize/Math.Max(1,found.Font.m_fontInfo.PointSize)*(found.Font.m_fontInfo.Scale==0?1:found.Font.m_fontInfo.Scale);}
            return result;
        }
        void NewLine(){widths.Add(Math.Max(0,x-text.characterSpacing*scale));x=0;line++;}
        for(int i=0;i<content.Length && i<text.maxVisibleCharacters;i++)
        {
            char c=content[i]; if(c=='\r')continue;if(c=='\n'){NewLine();continue;}
            if(text.enableWordWrapping && x>0 && !char.IsWhiteSpace(c) && (i==0||char.IsWhiteSpace(content[i-1])))
            {float word=WordWidth(i);if(word<=width && x+word>width)NewLine();}
            if(IsSprite(c))
            {
                var placed=inline[c-SpriteMarker];float spriteScale=SpriteScale(placed.Sprite),spriteAdvance=placed.Sprite.xAdvance*spriteScale+text.characterSpacing*scale;
                if(text.enableWordWrapping && x>0 && x+spriteAdvance>width)NewLine();
                if(line>=text.maxVisibleLines)break;
                sprites.Add(new(placed.Asset,placed.Sprite,x,line,spriteScale,placed.Tint));x+=spriteAdvance;continue;
            }
            var found=FindTmpGlyph(font,c,new());var glyph=found.Glyph;
            float advance=glyph!=null?(glyph.xAdvance+text.characterSpacing+found.Font.normalSpacingOffset)*text.fontSize/Math.Max(1,found.Font.m_fontInfo.PointSize)*(found.Font.m_fontInfo.Scale==0?1:found.Font.m_fontInfo.Scale):char.IsWhiteSpace(c)?text.fontSize*.25f:0;
            if(text.enableWordWrapping && x>0 && x+advance>width && !char.IsWhiteSpace(c))NewLine();
            if(line>=text.maxVisibleLines)break;
            if(glyph!=null && !char.IsWhiteSpace(c))glyphs.Add(new(found.Font,glyph,x,line));
            x+=advance;
        }
        widths.Add(Math.Max(0,x-text.characterSpacing*scale));
        return new(glyphs,widths,scale,(face.LineHeight+text.lineSpacing)*scale){Sprites=sprites};
    }
    static (TMP_FontAsset Font,TMP_FontAsset.GlyphInfo Glyph) FindTmpGlyph(TMP_FontAsset font,int code,HashSet<TMP_FontAsset> visited)
    {
        if(font==null||!visited.Add(font))return default;
        var index=tmpGlyphIndices.GetValue(font,f=>{var result=new Dictionary<int,TMP_FontAsset.GlyphInfo>();foreach(var g in f.m_glyphInfoList)result.TryAdd(g.id,g);return result;});
        if(index.TryGetValue(code,out var glyph))return(font,glyph);
        foreach(var fallback in font.fallbackFontAssets){var found=FindTmpGlyph(fallback,code,visited);if(found.Glyph!=null)return found;}
        return default;
    }
    void DrawTmpAtlas(TMP_Text text,U.Rect rect,Func<float,float,Vector2> point,Color color)
    {
        var cache=tmpLayouts.GetValue(text,_=>new());
        var key=(text.text,text.font,text.fontSize,text.characterSpacing,text.lineSpacing,rect.width,text.enableWordWrapping,text.richText,text.fontStyle,text.maxVisibleCharacters,text.maxVisibleLines);
        if(cache.Layout==null || cache.Key!=key){cache.Key=key;cache.Layout=LayoutTmp(text,rect.width);}
        var faceMaterial=text.fontSharedMaterial ?? text.font.material;
        if(faceMaterial!=null && faceMaterial.properties.ContainsKey(U.Shader.PropertyToID("_FaceColor")))color*=MeshBridge.Color(faceMaterial.GetColor("_FaceColor"));
        var layout=cache.Layout;var face=text.font.m_fontInfo;float s=layout.Scale;
        int alignment=TmpAlignment(text.alignment);
        float height=(face.Ascender-face.Descender)*s+(layout.Widths.Count-1)*layout.Advance;
        float top=rect.yMax-(alignment/3==1?(rect.height-height)/2:alignment/3==2?rect.height-height:0);
        foreach(var placed in layout.Glyphs)
        {
            var g=placed.Glyph;var atlas=placed.Font.atlas?.godotTexture;if(atlas==null)continue;
            float pad=placed.Font.m_fontInfo.Padding,gs=text.fontSize/Math.Max(1,placed.Font.m_fontInfo.PointSize)*(placed.Font.m_fontInfo.Scale==0?1:placed.Font.m_fontInfo.Scale)*(g.scale==0?1:g.scale);
            float offset=alignment%3==1?(rect.width-layout.Widths[placed.Line])/2:alignment%3==2?rect.width-layout.Widths[placed.Line]:0;
            float x=rect.xMin+offset+placed.X+(g.xOffset-pad)*gs;
            float y=top-face.Ascender*s-placed.Line*layout.Advance+(g.yOffset+pad)*gs;
            float w=(g.width+2*pad)*gs,h=(g.height+2*pad)*gs;
            float u=(g.x-pad)/atlas.GetWidth(),v=1-(g.y+g.height+pad)/atlas.GetHeight();
            float uw=(g.width+2*pad)/atlas.GetWidth(),vh=(g.height+2*pad)/atlas.GetHeight();
            DrawPolygon(new[]{point(x,y),point(x+w,y),point(x+w,y-h),point(x,y-h)},new[]{placed.Font.atlas.FieldInRed?new Color(color,-color.A):color},new[]{new Vector2(u,v+vh),new Vector2(u+uw,v+vh),new Vector2(u+uw,v),new Vector2(u,v)},atlas);
        }
        foreach(var placed in layout.Sprites)
        {
            // Sprite rects are bottom-up pixels on the sheet; vertex colour is
            // white with the text's alpha, or the text's with tint=1 (no Reroll tag has it).
            var sheet=placed.Asset.spriteSheet?.godotTexture;if(sheet==null)continue;
            var sp=placed.Sprite;float ss=placed.Scale;
            float offset=alignment%3==1?(rect.width-layout.Widths[placed.Line])/2:alignment%3==2?rect.width-layout.Widths[placed.Line]:0;
            float x=rect.xMin+offset+placed.X+sp.xOffset*ss,y=top-face.Ascender*s-placed.Line*layout.Advance+sp.yOffset*ss;
            float w=sp.width*ss,h=sp.height*ss;
            float u=sp.x/sheet.GetWidth(),v=sp.y/sheet.GetHeight(),uw=sp.width/sheet.GetWidth(),vh=sp.height/sheet.GetHeight();
            DrawPolygon(new[]{point(x,y),point(x+w,y),point(x+w,y-h),point(x,y-h)},new[]{placed.Tint?color:new Color(1,1,1,color.A)},new[]{new Vector2(u,v+vh),new Vector2(u+uw,v+vh),new Vector2(u+uw,v),new Vector2(u,v)},sheet);
        }
    }
}
