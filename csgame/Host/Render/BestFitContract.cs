// SPDX-License-Identifier: MIT
using System;
using System.IO;
using System.Linq;
using Godot;

namespace KatamariReroll.Host.Render;

public partial class BestFitContract : Node
{
    // Independent exhaustive oracle: shape every integer size, with BestFit
    // disabled so it cannot use the production height prefilter.
    internal static NativeTextLayout Linear(NativeTextLayout.Key spec)
    {
        int min=Math.Max(1,spec.Min),max=Math.Max(min,spec.Max);
        for(int size=max;;size--)
        {
            var fixedSize=spec with { BestFit=false,Size=size,Truncate=false,
                PixelScale=spec.PixelScale*size/Math.Max(1,spec.Size) };
            var candidate=new NativeTextLayout(fixedSize);
            bool fits=candidate.Height<=spec.Box.Y+.001f;
            for(int line=0;line<candidate.Paragraph.GetLineCount();line++)
                if(candidate.Paragraph.GetLineSize(line).X>spec.Box.X+.001f) fits=false;
            if(fits || size==min)
            {
                if(!spec.Truncate) return candidate;
                candidate.Dispose();return new NativeTextLayout(fixedSize with { Truncate=true });
            }
            candidate.Dispose();
        }
    }
    public override void _Ready()
    {
        try
        {
            int checks=0,cases=0;
            void Check(bool yes,string message){checks++;if(!yes)throw new Exception(message);}
            var repo=Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"),".."));
            var import=System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT")??Path.Combine(repo,"local/imported/cs");
            var paths=Directory.EnumerateFiles(import,"*.ttf",SearchOption.AllDirectories).OrderBy(p=>p,StringComparer.Ordinal).Take(3).ToArray();
            var texts=new[]{" Die "," Short Screw "," Pushpin "," Long Screw ","MMMM MMMM MMMM", "A\nB", "A\r\nB", "A\tB", "", "   ", "\n", "<b></b>", "<b>Die</b>", "<size=48>A</size>B", "<size=8>A</size>\nB", "日本語", "A\0B"};
            foreach(var path in paths)
            {
                using var font=new FontFile {Data=File.ReadAllBytes(path)};
                foreach(string text in texts)
                foreach(var box in new[]{new Vector2(180,20),new Vector2(45,45),new Vector2(80,0),new Vector2(300,150)})
                foreach(bool wrap in new[]{false,true})
                {
                    int c=cases++;
                    var key=new NativeTextLayout.Key(text,font,24,c%9,box,wrap,c%2==0,c%3==0?.54f:1.2f,c%4!=0,true,c%5==0?0:8,c%7==0?6:48,c%3==0?2:0,c%2==0?1.3f:1);
                    using var expected=Linear(key);using var actual=new NativeTextLayout(key);
                    Check(actual.FontSize==expected.FontSize,$"Case{c}: chosen size differs ({actual.FontSize}/{expected.FontSize})");
                    Check(actual.VisibleLines==expected.VisibleLines&&actual.Paragraph.GetLineCount()==expected.Paragraph.GetLineCount(),$"Case{c}: visible/total lines differ");
                    Check(Math.Abs(actual.Height-expected.Height)<.001f,$"Case{c}: height differs");
                    for(int line=0;line<actual.Paragraph.GetLineCount();line++)
                        Check(actual.Paragraph.GetLineSize(line).IsEqualApprox(expected.Paragraph.GetLineSize(line)),$"Case{c}: line{line} size differs");
                }
            }
            Check(paths.Length>0,"At least one imported font exercised");
            GD.Print($"BEST_FIT_CONTRACT_PASS {checks} cases={cases} fonts={paths.Length}");GetTree().Quit();
        }
        catch(Exception error){GD.PushError(error.ToString());GetTree().Quit(1);}
    }
}
