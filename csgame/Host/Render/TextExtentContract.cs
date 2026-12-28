// SPDX-License-Identifier: MIT
using System;
using System.IO;
using System.Linq;
using Godot;
using U=UnityEngine;
using UI=UnityEngine.UI;
namespace KatamariReroll.Host.Render;

// Opt-in regression: scrolling must not reshape unchanged original-font text.
public partial class TextExtentContract:Node
{
    public override void _Ready()
    {
        try
        {
            int checks=0,layouts=0;
            void Check(bool value,string why){checks++;if(!value)throw new Exception(why);}
            var import=System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT");
            var file=Directory.EnumerateFiles(import,"*.ttf",SearchOption.AllDirectories).OrderBy(p=>p,StringComparer.Ordinal).First();
            using var font=new FontFile{Data=File.ReadAllBytes(file)};
            using var otherFont=new FontFile{Data=File.ReadAllBytes(file)};
            var root=new U.GameObject("text extent root",true);root.AddComponent<U.Canvas>();
            var moving=new U.GameObject("scrolling credits",true);moving.transform.SetParent(root.transform,false);
            var go=new U.GameObject("credit line",true);go.transform.SetParent(moving.transform,false);
            var rect=(U.RectTransform)go.transform;rect.sizeDelta=new U.Vector2(330,42);
            var text=go.AddComponent<UI.Text>();text.font=new U.Font{godotFont=font};text.fontSize=24;
            text.text="<size=30>Director</size>";text.alignment=U.TextAnchor.MiddleCenter;
            Check(Mathf.Abs(text.preferredWidth-font.GetStringSize("Director",HorizontalAlignment.Left,-1,30).X)<=1,"Preferred width uses the size tag");
            var canvas=new NativeCanvas();AddChild(canvas);
            NativeCanvas.DebugGraphicDetails=m=>{if(m.Stage==NativeCanvas.DrawStage.TextLayout&&m.Graphic==text)layouts++;};
            void Draw(){canvas.Refresh(1280,720);canvas._Draw();}
            Draw();Check(layouts==1,"Initial layout");
            for(int i=0;i<256;i++)
            {
                moving.transform.localPosition=new U.Vector3(i*.01337f,17.413f-i*.731f,0);
                Draw();Check(layouts==1,"Translation must reuse the shaped paragraph");
            }
            void Invalidates(Action change,string why){int before=layouts;change();Draw();Check(layouts==before+1,why);}
            Invalidates(()=>text.text="<size=32>New Director</size>","Text invalidates");
            Invalidates(()=>rect.sizeDelta=new U.Vector2(347,42),"Width invalidates");
            Invalidates(()=>rect.sizeDelta=new U.Vector2(347,49),"Height invalidates");
            Invalidates(()=>text.font=new U.Font{godotFont=otherFont},"Font invalidates");
            Invalidates(()=>text.fontSize=26,"Font size invalidates");
            Invalidates(()=>text.alignment=U.TextAnchor.LowerRight,"Alignment invalidates");
            Invalidates(()=>text.horizontalOverflow=UI.HorizontalWrapMode.Overflow,"Wrap invalidates");
            Invalidates(()=>text.lineSpacing=1.25f,"Spacing invalidates");
            Invalidates(()=>moving.transform.localScale=new U.Vector3(1.1f,.9f,1),"Scale invalidates");
            int cached=layouts;text.color=new U.Color(.2f,.6f,.9f,1);Draw();Check(layouts==cached,"Tint is independent of shaping");
            var ownRoot=U.Application.UserRoot;var folder=Path.Combine(Path.GetTempPath(),"katamari-extent-"+Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(folder);
                U.Application.UserRoot=folder;
                Platform.GameSettings.TrySet("preset","chef");Draw();
                Invalidates(()=>Platform.GameSettings.TrySet("preset","original"),"Original REROLL, which breaks words, invalidates");
                text.text="<size=32>Another Director</size>";Draw(); // a layout made before is kept, and used again
                Invalidates(()=>Platform.GameSettings.TrySet("preset","chef"),"and so does Chef's choice");
                cached=layouts;Draw();Check(layouts==cached,"once");
            }
            finally{U.Application.UserRoot=ownRoot;Directory.Delete(folder,true);}
            var matrix=U.Matrix4x4.identity;matrix.m00=1;matrix.m01=.25f;matrix.m10=-.5f;matrix.m11=2;
            var expected=new Vector2((80-.25f*42)*.75f,(.5f*80+2*42)*.75f);
            foreach(float translation in new[]{0f,.01337f,1000f,100000000f})
            {
                matrix.m03=translation;matrix.m13=-translation;
                Check(new CanvasSpace(matrix,new U.Rect(-640,-360,1280,720),.75f).Extent(80,42)==expected,"Shear extent is translation independent");
            }
            matrix=U.Matrix4x4.identity;matrix.m00=0;matrix.m01=-1;matrix.m10=1;matrix.m11=0;
            Check(new CanvasSpace(matrix,default,1).Extent(80,42)==new Vector2(42,-80),"Rotation keeps the signed diagonal");
            matrix=U.Matrix4x4.identity;matrix.m00=-1;matrix.m11=-1;
            Check(new CanvasSpace(matrix,default,1).Extent(80,42)==new Vector2(-80,-42),"Mirror keeps the signed diagonal");
            NativeCanvas.DebugGraphicDetails=null;canvas.Free();
            GD.Print($"TEXT_EXTENT_CONTRACT_PASS {checks} layouts={layouts}");GetTree().Quit();
        }
        catch(Exception error){NativeCanvas.DebugGraphicDetails=null;GD.PushError(error.ToString());GetTree().Quit(1);}
    }
}
