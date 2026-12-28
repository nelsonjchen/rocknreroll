// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Godot;
using U=UnityEngine;
namespace KatamariReroll.Host.Render;

// Opt-in checks of the standalone constellation-line backend. This synthetic
// fixture is not an original-game screenshot or a pixel-parity reference.
public partial class LineContract : Node3D
{
    readonly List<string> checks=new();
    U.LineRenderer line;
    LineBridge bridge;
    Camera3D camera;
    string directory;
    int frames;
    void Check(bool value,string name){if(!value)throw new Exception(name);checks.Add(name);}
    public override void _Ready()
    {
        try
        {
            AudioServer.SetBusMute(0,true);GetWindow().Unfocusable=true;
            KatamariReroll.Platform.WindowService.AllowFullscreen=false;
            var args=OS.GetCmdlineUserArgs();
            for(int i=0;i<args.Length-1;i++)if(args[i] is "--qa-output" or "--capture-title")directory=args[i+1];
            line=new U.GameObject("constellation-line").AddComponent<U.LineRenderer>();
            line.sharedMaterials=new U.Material[]{null};
            var material=line.material;
            Check(material!=null && line.material==material,"Empty line material slot has a stable standalone instance");
            material.SetColor("color",new U.Color(255,255,163));
            Check(material.color==U.Color.white,"Literal color property does not alias _Color or normalize floats");
            var explicitMaterial=new U.Material(U.Shader.Find("Unlit/Color")){color=U.Color.red};
            var other=new U.GameObject("explicit-line").AddComponent<U.LineRenderer>();other.sharedMaterial=explicitMaterial;
            Check(other.material!=explicitMaterial && other.material.color==U.Color.red,"Explicit line material is retained and instantiated");
            var meshRenderer=new U.GameObject("empty-mesh").AddComponent<U.MeshRenderer>();
            Check(meshRenderer.material==null,"Missing mesh materials are not replaced with line defaults");
            line.SetPositions(new[]{new U.Vector3(-2,0,5),new U.Vector3(2,0,5)});line.startWidth=line.endWidth=.25f;
            var arrays=LineBridge.Geometry(line); using var own = arrays.Own();
            var vertices=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var widths=arrays[(int)Mesh.ArrayType.TexUV2].AsVector2Array();
            Check(vertices.Length==4 && vertices[0]==new Vector3(-2,0,-5) && vertices[3]==new Vector3(2,0,-5),"Ribbon endpoints preserve Unity world space and mirror Z once");
            Check(widths[0].X==-.125f && widths[1].X==.125f,"Line width expands half to either side in world units");
            int revision=line.version;line.SetPosition(1,line.GetPosition(1));Check(line.version==revision,"Completed original endpoint does not republish identical geometry");
            line.endWidth=.5f;Check(line.version!=revision,"Live width changes invalidate ribbon geometry");line.endWidth=.25f;
            var clone=U.Object.Instantiate(line.gameObject).GetComponent<U.LineRenderer>();
            Check(clone.startWidth==.25f && clone.positionCount==2 && clone.GetPosition(1)==line.GetPosition(1),"Repeated result clone preserves line geometry and widths");
            clone.SetPosition(1,U.Vector3.zero);clone.material.color=U.Color.green;
            Check(line.GetPosition(1)==new U.Vector3(2,0,5) && line.material.color==U.Color.white,"Cloned line positions and material edits are independent");
            if(DisplayServer.GetName()=="headless"){GD.Print($"LINE_CONTRACT_PASS {checks.Count}");GetTree().Quit();return;}
            if(directory==null)throw new Exception("Native line checks require guarded explicit output");
            AddChild(new WorldEnvironment{Environment=new Godot.Environment{BackgroundMode=Godot.Environment.BGMode.Color,BackgroundColor=Colors.Black,TonemapMode=Godot.Environment.ToneMapper.Linear}});
            camera=new Camera3D{Projection=Camera3D.ProjectionType.Orthogonal,Size=8,Current=true};AddChild(camera);
            // World-space lines must ignore this owner offset.
            line.transform.position=new U.Vector3(100,100,100);
            bridge=new LineBridge(line,GetWorld3D().Scenario);bridge.Flush(1);
        }
        catch(Exception e){GD.PushError(e.ToString());GetTree().Quit(1);}
    }
    public override void _Process(double delta)
    {
        if(bridge==null)return;
        try
        {
            bridge.Flush(1);
            if(++frames is not (10 or 20 or 30 or 40 or 50))return;
            RenderingServer.ForceDraw();
            using var image=KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());
            image.SavePng(Path.Combine(directory,$"line-state-{frames}.png"));
            int w=image.GetWidth(),h=image.GetHeight();
            bool White(int x,int y)=>image.GetPixel(x,y).R>.8f;
            bool Black(int x,int y)=>image.GetPixel(x,y).R<.05f;
            if(frames==10)
            {
                Check(White(w/2,h/2) && White(w/2,h/2+8) && Black(w/2,h/2+16),"Native world-unit width and world-space owner independence");
                image.SavePng(Path.Combine(directory,"line-initial.png"));
                line.SetPosition(1,new U.Vector3(0,0,5));
            }
            else if(frames==20)
            {
                Check(White(w/2-90,h/2) && Black(w/2+90,h/2),"Native endpoint animation updates ribbon extent");
                line.enabled=false;bridge.Hide();
            }
            else if(frames==30)
            {
                Check(Black(w/2-90,h/2),"Disabling line hides native geometry");
                line.enabled=true;line.useWorldSpace=false;line.transform.position=U.Vector3.zero;
                line.material.color=U.Color.red;
            }
            else if(frames==40)
            {
                var pixel=image.GetPixel(w/2-90,h/2);
                Check(pixel.R>.8f && pixel.G<.05f,"Reenabled local-space line publishes material edits");
                camera.Rotation=new Vector3(0,0,MathF.PI/2);
            }
            else
            {
                Check(White(w/2,h/2-90) && White(w/2+8,h/2-90) && Black(w/2+16,h/2-90),"View-facing world width follows camera rotation");
                image.SavePng(Path.Combine(directory,"title.png"));
                File.WriteAllText(Path.Combine(directory,"line-contract.json"),JsonSerializer.Serialize(new{passed=true,scope="synthetic line rendering, not original pixel parity",checks},new JsonSerializerOptions{WriteIndented=true}));
                bridge.Dispose();bridge=null;GD.Print($"LINE_CONTRACT_PASS {checks.Count}");GetTree().Quit();
            }
        }
        catch(Exception e){bridge?.Dispose();bridge=null;GD.PushError(e.ToString());GetTree().Quit(1);}
    }
}
