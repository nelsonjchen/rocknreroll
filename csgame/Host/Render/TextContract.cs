// SPDX-License-Identifier: MIT
using System;
using System.IO;
using System.Linq;
using Godot;
namespace KatamariReroll.Host.Render;

public partial class TextContract : Node
{
    public override void _Ready()
    {
        try
        {
            int checks=0;
            void Check(bool condition,string message) { checks++; if (!condition) throw new Exception(message); }
            var repo=Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"),".."));
            var import=System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT") ?? Path.Combine(repo,"local/imported/cs");
            var fontPath=Directory.EnumerateFiles(import,"*.ttf",SearchOption.AllDirectories).OrderBy(p=>p,StringComparer.Ordinal).First();
            var font=UnityEngine.Font.FontFile(File.ReadAllBytes(fontPath));
            NativeTextLayout.Key Spec(string text,Vector2 box,bool wrap=false,bool truncate=false,float spacing=1,bool rich=false,bool fit=false,int min=8,int max=40)=>new(text,font,24,0,box,wrap,truncate,spacing,rich,fit,min,max);
            using var wrapped=new NativeTextLayout(Spec("MMMM MMMM MMMM MMMM",new Vector2(90,400),wrap:true));
            using var overflow=new NativeTextLayout(Spec("MMMM MMMM MMMM MMMM",new Vector2(90,400)));
            Check(wrapped.Paragraph.GetLineCount()>1 && overflow.Paragraph.GetLineCount()==1,"Wrap vs horizontal overflow");
            using var one=new NativeTextLayout(Spec("ONE",new Vector2(200,300)));
            using var two=new NativeTextLayout(Spec("ONE\nTWO",new Vector2(200,300)));
            using var spaced=new NativeTextLayout(Spec("ONE\nTWO",new Vector2(200,300),spacing:2));
            Check(two.Paragraph.GetLineCount()==2 && spaced.Height>two.Height,"Mandatory newlines and line spacing");
            float wordWidth=one.Paragraph.GetLineWidth(0);
            foreach(string newline in new[]{"\r\n","\n"})
            {
                using var right=new NativeTextLayout(two.Spec with { Text="ONE"+newline+newline+"TWO", Alignment=2 });
                Check(right.VisibleLines==3 && Math.Abs(right.Paragraph.GetLineWidth(0)-wordWidth)<.001f
                    && right.Paragraph.GetLineWidth(1)==0,"Hard breaks contribute no alignment advance and preserve blank lines");
                using var centered=new NativeTextLayout(one.Spec with { Text="ONE"+newline, Alignment=4, Wrap=true, Box=new Vector2(wordWidth+.01f,300) });
                Check(centered.VisibleLines==2 && centered.Height==two.Height && centered.Paragraph.GetLineWidth(1)==0
                    && Math.Abs(centered.Paragraph.GetLineWidth(0)-wordWidth)<.001f,"A trailing break adds an empty line without consuming wrap width");
            }
            using var carriageReturn=new NativeTextLayout(one.Spec with { Text="O\rNE\r" });
            Check(carriageReturn.VisibleLines==1 && carriageReturn.Height==one.Height
                && Math.Abs(carriageReturn.Paragraph.GetLineWidth(0)-wordWidth)<.001f,"CR contributes no width or line break by itself");
            using var withSpace=new NativeTextLayout(one.Spec with { Text="ONE \r\nTWO", Alignment=1 });
            Check(withSpace.Paragraph.GetLineWidth(0)>wordWidth,"An authored space before a hard break keeps its advance");
            // The space a line wraps at is not part of the line Unity centres or right-aligns.
            foreach(int alignment in new[]{0,1,2,4,5,8})
            foreach(var (words,first,tagged) in new[]{("MMMM MMMM","MMMM",false),("MMMM  MMMM","MMMM",false),("<color=red>MMMM</color><size=\"40\"> </size>MMMM","MMMM",true)})
            {
                using var seen=new NativeTextLayout(Spec(first,new Vector2(900,400)));
                float width=seen.Paragraph.GetLineWidth(0);
                using var wrappedAt=new NativeTextLayout(Spec(words,new Vector2(width*1.5f,400),wrap:true,rich:tagged) with { Alignment=alignment });
                Check(wrappedAt.VisibleLines==2 && wrappedAt.Paragraph.GetLineWidth(0)>width,"The line itself keeps the space it wraps at");
                Check(alignment%3==0 || Math.Abs(wrappedAt.AlignedWidth(0)-width)<.001f && Math.Abs(wrappedAt.AlignedWidth(1)-width)<.001f,
                    $"'{words}', alignment {alignment}: aligned by {wrappedAt.AlignedWidth(0)} px, its letters are {width}");
            }
            // Spaces before a break of the text's own, on the last line, and without wrapping stay.
            using var ownBreak=new NativeTextLayout(withSpace.Spec with { Text="ONE \r\nTWO ", Wrap=true });
            Check(ownBreak.AlignedWidth(0)>wordWidth && ownBreak.AlignedWidth(0)==ownBreak.Paragraph.GetLineWidth(0) && ownBreak.AlignedWidth(1)==ownBreak.Paragraph.GetLineWidth(1)
                && withSpace.AlignedWidth(0)==withSpace.Paragraph.GetLineWidth(0),"Only the space a line wraps at is left out");
            // Only that space: a tab or no-break space counts, also in a font that draws them with the space's glyph.
            var ending=UnityEngine.Font.FontFile(File.ReadAllBytes(Path.Combine(import,"bundle__ui_ending/BuildPlayer-UI_Ending.sharedAssets.227.ttf")));
            foreach(var (words,trimmed) in new[]{("one\u00a0",0),("one\t",0),("one\t ",1),("one ",1),("\U00020000 ",1)})
            foreach(string tag in new[]{"","<color=red>"})
            {
                using var alone=new NativeTextLayout(Spec(words,new Vector2(900,400),rich:true) with { Font=ending });
                using var space=new NativeTextLayout(alone.Spec with { Text=" " });
                using var narrow=new NativeTextLayout(alone.Spec with { Text=tag+words+"MMMMMMMM"+(tag=="" ? "" : "</color>"), Box=new Vector2(alone.Paragraph.GetLineWidth(0)+1,400), Alignment=1, Wrap=true });
                int broken=narrow.Paragraph.GetLineRange(0).Y;
                Check(broken==words.EnumerateRunes().Count(),$"The line '{words}' ends after its spaces ({broken})");
                float expected=narrow.Paragraph.GetLineWidth(0)-trimmed*space.Paragraph.GetLineWidth(0);
                Check(Math.Abs(narrow.AlignedWidth(0)-expected)<.001f,$"'{tag}{words.Replace("\t","\\t").Replace("\u00a0","<nbsp>")}': aligned by {narrow.AlignedWidth(0)} px, not {expected}");
            }
            using var trailingRich=new NativeTextLayout(one.Spec with { Text="<color=red>ONE\n</color>", Rich=true });
            Check(trailingRich.VisibleLines==2 && trailingRich.Paragraph.GetLineWidth(1)==0,"A closing rich-text tag after the break leaves the final line empty");
            // Unity adds whole-pixel glyph advances, without kerning or ligatures.
            foreach(string file in Directory.EnumerateFiles(Path.Combine(import,"resources.assets"),"*.ttf"))
            {
                var unity=UnityEngine.Font.FontFile(File.ReadAllBytes(file));
                foreach(int pixels in new[]{21,32,36,46})
                foreach(string sample in new[]{"Attribution des touches","AVATAR To. office","Prince 1,111"})
                {
                    if(sample.Any(c=>!unity.HasChar(c))) continue;
                    using var whole=new NativeTextLayout(Spec(sample,new Vector2(4000,300)) with { Font=unity, Size=pixels });
                    float sum=sample.Sum(c=>{ using var single=new NativeTextLayout(whole.Spec with { Text=c.ToString() }); return single.Paragraph.GetLineSize(0).X; });
                    Check(whole.Paragraph.GetLineSize(0).X==sum && sum==MathF.Round(sum),$"{Path.GetFileName(file)} {pixels}px '{sample}' is {whole.Paragraph.GetLineSize(0).X} px wide, its glyphs add up to {sum}");
                }
            }
            // The French Options row fits its 400-pixel button in REROLL; kerning made it wrap and lose its last word.
            var seurat=UnityEngine.Font.FontFile(File.ReadAllBytes(Path.Combine(import,"resources.assets/resources.assets.1175.ttf")));
            using var frenchRow=new NativeTextLayout(Spec("Attribution des touches",new Vector2(400,60),wrap:true,truncate:true) with { Font=seurat, Size=32 });
            Check(frenchRow.VisibleLines==1 && frenchRow.Paragraph.GetLineSize(0).X==399,"French key assignment stays on one line");
            // At 2160 lines the same row is 800 pixels and the words need more: they shrink rather than lose "touches".
            var doubled=frenchRow.Spec with { Size=64, Box=new Vector2(800,120), PixelScale=2 };
            using var rowCut=new NativeTextLayout(doubled);
            using var rowWhole=new NativeTextLayout(doubled with { Authored=32 });
            Check(rowCut.VisibleLines<rowCut.Paragraph.GetLineCount() && rowWhole.Paragraph.GetLineCount()==1 && rowWhole.FontSize is >=62 and <64,"Text that fits at 1080 lines is whole at 2160");
            // German "Meeresschneckenzucht" needs 356 of the 350 units of its Locations sign: its last letter stood alone on a second line.
            foreach(var (size,scale) in new[]{(28,1f),(18,2/3f),(56,2f)})
            {
                using var sign=new NativeTextLayout(Spec("Meeresschneckenzucht",new Vector2(350,50)*scale,wrap:true) with { Font=seurat, Size=size, PixelScale=scale, Authored=28 });
                Check(sign.Paragraph.GetLineCount()==1 && sign.FontSize>=size*.9f,$"A word a little too wide for its box is not broken in the middle ({size} px: {sign.Paragraph.GetLineCount()} lines at {sign.FontSize})");
            }
            // German "Überspr." needs 147 of the 146.78 units of the Skip label after a level: its full stop stood alone on a second line.
            NativeTextLayout.Key Skip(float scale)=>Spec("Überspr.",new Vector2(146.78f,101)*scale,wrap:true,truncate:true) with { Font=seurat, Size=(int)(32*scale), PixelScale=scale, Authored=32, Alignment=4, SourceLineRatio=2 };
            foreach(float scale in new[]{2/3f,1f,4/3f,1.5f,2f})
            {
                using var skip=new NativeTextLayout(Skip(scale));
                Check(skip.Paragraph.GetLineCount()==1 && skip.FontSize>=(int)(32*scale)-2,$"The full stop of \"Überspr.\" stays with its word (at {scale:0.##}: {skip.Paragraph.GetLineCount()} lines at {skip.FontSize})");
            }
            using var marks=new NativeTextLayout(Spec("、、……、、……",new Vector2(100,300),wrap:true) with { Font=seurat, Size=28, Authored=28 });
            Check(marks.Paragraph.GetLineCount()>1 && marks.FontSize==28,"Marks without a word before them wrap at their own size");
            // "See you again soon!" needs 523 of the 518.5 units of the goodbye screen, whose second line has no room.
            NativeTextLayout.Key Goodbye(string text,float scale)=>Spec(text,new Vector2(518.5f,109.7f)*scale,wrap:true,truncate:true) with { Font=seurat, Size=(int)(48*scale), PixelScale=scale, Authored=48, Alignment=4, SourceLineRatio=2 };
            foreach(float scale in new[]{2/3f,900/1080f,1f,4/3f,1600/1080f,1800/1080f,2f})
            {
                using var goodbye=new NativeTextLayout(Goodbye("See you again soon!",scale));
                Check(goodbye.VisibleLines==goodbye.Paragraph.GetLineCount() && goodbye.FontSize>=(int)(48*scale)-3,$"The goodbye screen shows its whole text (at {scale:0.##}: {goodbye.VisibleLines} of {goodbye.Paragraph.GetLineCount()} lines at {goodbye.FontSize})");
            }
            using var breakAtEnd=new NativeTextLayout(Goodbye("See you again\n",1));
            Check(breakAtEnd.FontSize==48,"An empty last line that is cut off costs no size");
            using var farTooLong=new NativeTextLayout(Goodbye("See you again soon, and again after that!",1));
            Check(farTooLong.FontSize==48 && farTooLong.VisibleLines==1,"A text far too long is cut at its own size, as in REROLL");
            // One line of room, and a word a little too wide before others: the word is still not broken, though the rest is cut.
            using var both=new NativeTextLayout(Spec("Meeresschneckenzucht und noch viel mehr davon",new Vector2(350,40),wrap:true,truncate:true) with { Font=seurat, Size=28, Authored=28 });
            Check(both.VisibleLines==1 && both.Paragraph.GetLineRange(1).X==21,$"A word a little too wide stays whole where the words after it are cut (line 2 begins at {both.Paragraph.GetLineRange(1).X}, size {both.FontSize})");
            // The layout that is kept after its text is gone.
            NativeTextLayout Kept() { var layout=NativeCanvas.SharedTextLayouts.Acquire(Goodbye("See you again soon!",1),null,null); NativeCanvas.SharedTextLayouts.Release(layout); return layout; }
            Check(Kept().VisibleLines==Kept().Paragraph.GetLineCount() && Kept()==Kept(),"The kept goodbye is whole, and kept");
            var ownRoot=UnityEngine.Application.UserRoot; var signFolder=Path.Combine(Path.GetTempPath(),"katamari-text-"+Guid.NewGuid().ToString("N"));
            try
            {
                UnityEngine.Application.UserRoot=signFolder; Platform.GameSettings.TrySet("preset","original");
                using var shipped=new NativeTextLayout(Spec("Meeresschneckenzucht",new Vector2(350,50),wrap:true) with { Font=seurat, Size=28, Authored=28 });
                Check(shipped.Paragraph.GetLineCount()==2 && shipped.FontSize==28,"Original REROLL breaks the German sign as REROLL does");
                using var shippedSkip=new NativeTextLayout(Skip(1));
                Check(shippedSkip.Paragraph.GetLineCount()==2 && shippedSkip.FontSize==32,"and its Skip label");
                using var shippedGoodbye=new NativeTextLayout(Goodbye("See you again soon!",1));
                Check(shippedGoodbye.VisibleLines==1 && shippedGoodbye.Paragraph.GetLineCount()==2 && shippedGoodbye.FontSize==48,"and cuts its goodbye");
                Check(Kept().VisibleLines==1 && Kept().FontSize==48,"also when Chef's choice has drawn it before");
            }
            finally { UnityEngine.Application.UserRoot=ownRoot; if (Directory.Exists(signFolder)) Directory.Delete(signFolder,true); }
            Check(Kept().Paragraph.GetLineCount()==1 && Kept().FontSize<48,"and back in Chef's choice it is whole again");
            // REROLL's own numbers for the size comparison's sentence, aligned by geometry: 332 x 62.
            var image=UnityEngine.Font.FontFile(File.ReadAllBytes(Path.Combine(import,"resources.assets/resources.assets.1176.ttf")));
            using var byInk=new NativeTextLayout(Spec("<size=\"90\">44</size> 個分の大きさ",new Vector2(0,100),rich:true) with { Font=image, Size=36, Alignment=2, ByInk=true });
            Check(byInk.Ink.Size==new Vector2(332,62) && byInk.Ink.End.Y==4,$"The glyphs of the size comparison's sentence measure {byInk.Ink}, 332 x 62 in REROLL");
            using var tooLong=new NativeTextLayout(Spec("Meeresschneckenzucht",new Vector2(200,50),wrap:true) with { Font=seurat, Size=28, Authored=28 });
            Check(tooLong.Paragraph.GetLineCount()==2 && tooLong.FontSize==28,"A word far too wide breaks at its own size");
            using var kana=new NativeTextLayout(Spec("ウミウシボクジョウ",new Vector2(200,50),wrap:true) with { Font=seurat, Size=28, Authored=28 });
            Check(kana.Paragraph.GetLineCount()==2 && kana.FontSize==28,"Japanese text wraps between any two characters at its own size");
            // A box measured from its text holds it at the window's scale (a 1920x1080 canvas on 1280x720).
            var measuredRoot=new UnityEngine.GameObject("measured canvas",true);measuredRoot.AddComponent<UnityEngine.Canvas>();
            var scaler=measuredRoot.AddComponent<UnityEngine.UI.CanvasScaler>();scaler.uiScaleMode=UnityEngine.UI.CanvasScaler.ScaleMode.ScaleWithScreenSize;scaler.referenceResolution=new UnityEngine.Vector2(1920,1080);
            var measuredText=new UnityEngine.GameObject("measured text",true).AddComponent<UnityEngine.UI.Text>();measuredText.transform.SetParent(measuredRoot.transform,false);
            measuredText.font=new UnityEngine.Font {godotFont=seurat};
            float unit=UnityEngine.Screen.height/1080f;int oldTooNarrow=0;
            foreach(int points in new[]{20,24,28,32,36,40})
            foreach(string sample in new[]{"Attribution des touches","Commandes habituelles","Steuerungseinstellungen","Objets collectés","Impostazioni schermo"})
            {
                measuredText.fontSize=points;measuredText.text=sample;
                var drawn=new NativeTextLayout.Key(sample,seurat,(int)(points*unit),0,default,true,false,1,false,false,1,40,PixelScale:unit);
                using var held=new NativeTextLayout(drawn with { Box=new Vector2(measuredText.preferredWidth*unit,4000) });
                Check(held.Paragraph.GetLineCount()==1,$"'{sample}' at {points} stays on one line in a box of its own width");
                using var old=new NativeTextLayout(drawn with { Box=new Vector2(seurat.GetStringSize(sample,HorizontalAlignment.Left,-1,points).X*unit,4000) });
                if(old.Paragraph.GetLineCount()>1) oldTooNarrow++;
            }
            GD.Print($"measured at 1080 lines instead, {oldTooNarrow} of 30 would wrap");
            using var truncated=new NativeTextLayout(Spec("ONE\nTWO",new Vector2(200,one.Height*1.1f),truncate:true));
            Check(truncated.VisibleLines==1,"Vertical truncation retains only complete fitting lines");
            using var fit=new NativeTextLayout(Spec("MMMMMMMM",new Vector2(80,40),fit:true));
            Check(fit.FontSize>=8 && fit.FontSize<40 && fit.Paragraph.GetLineSize(0).X<=80.001f && fit.Height<=40.001f,"Best fit respects bounds and size range");
            using var rich=new NativeTextLayout(Spec("<b>A</b>",new Vector2(300,100),rich:true));
            using var literal=new NativeTextLayout(Spec("<b>A</b>",new Vector2(300,100)));
            Check(literal.Paragraph.GetLineSize(0).X>rich.Paragraph.GetLineSize(0).X,"Rich-text disabled preserves literal markup");
            using var originalSpacing=new NativeTextLayout(Spec("ONE\nTWO",new Vector2(200,300),spacing:.54f) with { Size=28, SourceLineRatio=2 });
            Check(Math.Abs(originalSpacing.Height-font.GetHeight(28)-30.24f)<.001f,"Serialized font baseline advance scales by original font size and UI spacing");
            var unityFont=new UnityEngine.Font {godotFont=font};
            var generator=new UnityEngine.UI.TextGenerator();
            var generation=new UnityEngine.UI.TextGenerationSettings {font=unityFont,fontSize=24,lineSpacing=1,richText=false,generationExtents=new UnityEngine.Vector2(90,400),horizontalOverflow=UnityEngine.UI.HorizontalWrapMode.Wrap};
            float measured=generator.GetPreferredHeight("MMMM MMMM MMMM MMMM",generation);
            Check(generator.lineCount==wrapped.Paragraph.GetLineCount() && Math.Abs(measured-wrapped.Height)<.001f,"Layout generator and native drawing agree on wrapped line count and height");
            var layoutRoot=new UnityEngine.GameObject("vertical-layout-contract",true);
            var layoutRect=(UnityEngine.RectTransform)layoutRoot.transform;layoutRect.sizeDelta=new UnityEngine.Vector2(200,100);
            var group=layoutRoot.AddComponent<UnityEngine.UI.VerticalLayoutGroup>();group.spacing=5;group.childForceExpandHeight=false;group.childForceExpandWidth=false;
            group.padding=new UnityEngine.RectOffset(10,10,7,9);
            var fitter=layoutRoot.AddComponent<UnityEngine.UI.ContentSizeFitter>();fitter.verticalFit=UnityEngine.UI.ContentSizeFitter.FitMode.PreferredSize;
            UnityEngine.RectTransform Row(float height)
            {
                var row=new UnityEngine.GameObject("row",true);row.transform.SetParent(layoutRect,false);
                var element=row.AddComponent<UnityEngine.UI.LayoutElement>();element.preferredHeight=height;element.preferredWidth=180;
                return (UnityEngine.RectTransform)row.transform;
            }
            var row1=Row(30);var row2=Row(40);
            NativeLayout.Rebuild(layoutRect);
            Check(Math.Abs(layoutRect.rect.height-91)<.001f && row1.rect.height==30 && row2.rect.height==40,"Vertical layout fits content padding, spacing and preferred child heights");
            Check(Math.Abs((row1.localPosition.y+row1.rect.yMax)-(layoutRect.rect.yMax-7))<.001f && Math.Abs((row1.localPosition.y+row1.rect.yMin)-(row2.localPosition.y+row2.rect.yMax)-5)<.001f,"Vertical layout stacks children from top edge with pivots");
            // Ending credits use a narrow parent and wider, right-aligned rows.
            // Pin the visible edges, including overflow, on both layout axes.
            foreach(bool vertical in new[]{true,false})
            {
                var container=new UnityEngine.GameObject("overflow-layout",true);
                var parent=(UnityEngine.RectTransform)container.transform;parent.sizeDelta=new UnityEngine.Vector2(100,100);
                UnityEngine.UI.HorizontalOrVerticalLayoutGroup overflowGroup=vertical
                    ?container.AddComponent<UnityEngine.UI.VerticalLayoutGroup>()
                    :container.AddComponent<UnityEngine.UI.HorizontalLayoutGroup>();
                overflowGroup.childControlWidth=overflowGroup.childControlHeight=false;
                overflowGroup.childForceExpandWidth=overflowGroup.childForceExpandHeight=false;
                var child=(UnityEngine.RectTransform)new UnityEngine.GameObject("oversized-row",true).transform;
                child.SetParent(parent,false);child.pivot=new UnityEngine.Vector2(0,.5f);
                child.sizeDelta=vertical?new UnityEngine.Vector2(183,36):new UnityEngine.Vector2(36,183);
                overflowGroup.childAlignment=UnityEngine.TextAnchor.MiddleCenter;
                NativeLayout.Rebuild(parent);
                float center=vertical?child.localPosition.x+child.rect.center.x:child.localPosition.y+child.rect.center.y;
                Check(Math.Abs(center)<.001f,"Oversized cross-axis child remains centered");
                overflowGroup.childAlignment=UnityEngine.TextAnchor.LowerRight;
                NativeLayout.Rebuild(parent);
                float end=vertical?child.localPosition.x+child.rect.xMax:child.localPosition.y+child.rect.yMin;
                Check(Math.Abs(end-(vertical?50:-50))<.001f,"Oversized cross-axis child retains the parent's end edge");
                float start=vertical?child.localPosition.y+child.rect.yMax:child.localPosition.x+child.rect.xMin;
                Check(Math.Abs(start-(vertical?-14:14))<.001f,"Along-axis fitting content retains end alignment");
                child.sizeDelta=new UnityEngine.Vector2(183,183);
                NativeLayout.Rebuild(parent);
                start=vertical?child.localPosition.y+child.rect.yMax:child.localPosition.x+child.rect.xMin;
                Check(Math.Abs(start-(vertical?50:-50))<.001f,"Oversized main-axis content starts at padding");
            }
            using var smallUnit=new NativeTextLayout(Spec("10<size=\"12\">m</size>",new Vector2(300,100),rich:true));
            using var fullUnit=new NativeTextLayout(Spec("10m",new Vector2(300,100),rich:true));
            Check(smallUnit.Paragraph.GetLineWidth(0)<fullUnit.Paragraph.GetLineWidth(0),"Quoted rich size tags preserve smaller unit advance");
            using var largeUnit=new NativeTextLayout(Spec("<size=48>44</size> units",new Vector2(600,150),rich:true));
            Check(largeUnit.Height>fullUnit.Height,"Rich large glyph sets line height");
            var spans=NativeRichText.Sizes("A<size=12>B<size=18>C</size>D</size>E",24,2);
            Check(spans.Count==5 && spans[1].Size==24 && spans[2].Size==36 && spans[3].Size==24 && spans[4].Size==24,"Nested size stack restores source sizes and canvas scale");
            var scaled=new NativeTextLayout.Key("<size=34>A</size>\r\n\r\nB",font,20,2,new Vector2(200,300),
                false,false,.6f,true,false,1,20,SourceLineRatio:2,PixelScale:2f/3f);
            using var scaledHeading=new NativeTextLayout(scaled);
            using var expectedHeading=new NativeTextLayout(scaled with { Text="A", Size=22, Rich=false });
            Check(scaledHeading.VisibleLines==3 && scaledHeading.Paragraph.GetLineWidth(1)==0
                && Math.Abs(scaledHeading.Paragraph.GetLineWidth(0)-expectedHeading.Paragraph.GetLineWidth(0))<.001f
                && Math.Abs(scaledHeading.Height-font.GetHeight(20)-2*.6f*(22+20))<.001f,
                "A 34-unit rich heading at two-thirds scale uses 22 pixels for both width and line advance");
            foreach(float transformScale in new[]{.9999851f,.9999933f,1.000015f})
            {
                float rasterScale=NativeCanvas.TextRasterScale(2f/3f,transformScale);
                var role=NativeRichText.Sizes("<size=30>A</size>",22,rasterScale);
                Check(role[0].Size==20,"A near-unit RectTransform preserves the canvas raster size");
            }
            Check(Math.Abs(NativeCanvas.TextRasterScale(2f/3f,.15f)-.1f)<.001f,"An intentionally scaled Text still follows its transform");
            using var growingLines=new NativeTextLayout(Spec("A\n<size=72>B</size>",new Vector2(400,400),rich:true));
            Check(Math.Abs(growingLines.Height-font.GetHeight(24)-font.GetHeight(72))<.001f,"Mixed-size line bounds include last line full height");
            using var growingTruncated=new NativeTextLayout(Spec("A\n<size=72>B</size>",new Vector2(400,font.GetHeight(24)*2.1f),truncate:true,rich:true));
            Check(growingTruncated.VisibleLines==1,"Large rich second line truncates at actual ink height");
            var tmpFont=new TMPro.TMP_FontAsset(); tmpFont.m_fontInfo.PointSize=100;tmpFont.m_fontInfo.LineHeight=120;
            foreach(char c in "AB ") tmpFont.m_glyphInfoList.Add(new TMPro.TMP_FontAsset.GlyphInfo {id=c,xAdvance=c==' '?25:50,width=40,height=80});
            var tmp=new UnityEngine.GameObject("atlas-layout",true).AddComponent<TMPro.TextMeshProUGUI>();tmp.font=tmpFont;tmp.fontSize=20;tmp.characterSpacing=5;tmp.text="AB AB";
            var tmpLayout=NativeCanvas.LayoutTmp(tmp,35);
            Check(tmpLayout.Widths.Count==2 && tmpLayout.Glyphs.Count==4 && Math.Abs(tmpLayout.Glyphs[1].X-11)<.001f,"TMP source advances, character spacing and word wrapping");
            tmp.maxVisibleCharacters=1;tmpLayout=NativeCanvas.LayoutTmp(tmp,200);
            Check(tmpLayout.Glyphs.Count==1,"TMP visible character limit");
            tmp.maxVisibleCharacters=99999;tmp.richText=false;tmp.text="A\nB";tmpLayout=NativeCanvas.LayoutTmp(tmp,200);
            Check(tmpLayout.Widths.Count==2 && Math.Abs(tmpLayout.Advance-24)<.001f,"TMP explicit newline and source line height");
            GD.Print($"TEXT_CONTRACT_PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
