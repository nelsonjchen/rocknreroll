// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Godot;
using U = UnityEngine;
namespace KatamariReroll.Host.Render;

/// Explicit native diagnostic scene; synthetic registers/textures, not game parity.
public partial class MaterialContract : Node2D
{
    readonly List<(string Name, SubViewport View, Func<Color, bool> Accept)> cases = new();
    int frames;
    bool done;
    string directory;
    public override void _Ready()
    {
        AudioServer.SetBusMute(0, true); GetWindow().Unfocusable = true;
        KatamariReroll.Platform.WindowService.AllowFullscreen = false;
        var args = OS.GetCmdlineUserArgs();
        for (int i = 0; i < args.Length - 1; i++) if (args[i] == "--capture-title") directory = args[i + 1];
        if (directory == null) { GD.PushError("Diagnostic requires explicit ignored output via --capture-title"); GetTree().Quit(1); return; }
        U.Material Make(string shader, U.Color color, float textureAlpha = 1)
        {
            var tex = new U.Texture2D(1, 1); tex.SetPixel(0, 0, new U.Color(1, 1, 1, textureAlpha)); tex.Apply();
            return new U.Material(U.Shader.Find(shader)) { color = color, mainTexture = tex };
        }
        bool White(Color c) => c.R > .95f && c.G > .95f && c.B > .95f;
        bool Black(Color c) => c.R < .01f && c.G < .01f && c.B < .01f;
        void Case(string name, U.Material source, Func<Color, bool> accept,U.Light builtin=null,StandardProbe probe=default,float x=0,bool covered=false,bool halved=false,U.Material nearer=null,U.Material between=null,float ball=0,bool two=false)
        {
            int index = cases.Count;
            var vp = new SubViewport { Size = new Vector2I(96, 96), OwnWorld3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
            AddChild(vp);
            vp.AddChild(new WorldEnvironment { Environment = new Godot.Environment { BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = Colors.Black, TonemapMode = Godot.Environment.ToneMapper.Linear } });
            var camera = new Camera3D { Position = new Vector3(0, 0, 3), Projection = Camera3D.ProjectionType.Orthogonal, Size = 2 }; vp.AddChild(camera);
            if (covered) vp.AddChild(new MeshInstance3D { Position = new Vector3(0, 0, 1), Mesh = new QuadMesh { Size = new Vector2(2, 2) }, MaterialOverride = MaterialBridge.Material(Make("Unlit/Texture", U.Color.white)) });
            var body = new MeshInstance3D { Position = new Vector3(x, 0, 0), Mesh = new QuadMesh { Size = new Vector2(2, 2) }, MaterialOverride = builtin==null && probe==default?MaterialBridge.Material(source):MaterialBridge.Material(source,new U.MaterialPropertyBlock(),null,builtin,probe) };
            vp.AddChild(body);
            if (source.shader.name == "CustomOuji" && nearer != null)
            {
                // His ball, seen as a sphere of this size half way to the prop.
                body.MaterialOverlay = PrinceLead.Material(ball > 0 ? 1 : 0); if (ball > 0) PrinceLead.Ball(1, new Vector3(0, 0, .5f), ball);
                if (two) vp.AddChild(new MeshInstance3D { Position = new Vector3(0, 0, -.5f), Mesh = body.Mesh, MaterialOverride = MaterialBridge.Material(Make("CustomOuji", U.Color.black)), MaterialOverlay = body.MaterialOverlay });
            }
            if (between != null) vp.AddChild(new MeshInstance3D { Position = new Vector3(0, 0, .5f), Mesh = new QuadMesh { Size = new Vector2(2, 2) }, MaterialOverride = MaterialBridge.Material(between) });
            if (nearer != null) vp.AddChild(new MeshInstance3D { Position = new Vector3(0, 0, 1), Mesh = new QuadMesh { Size = new Vector2(2, 2) }, MaterialOverride = nearer.shader.name == "Smoke" ? new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, AlbedoColor = new Color(0, 0, 0, .5f) } : MaterialBridge.Material(nearer) });
            if (halved) vp.AddChild(new MeshInstance3D { Position = new Vector3(0, 0, 1), Mesh = new QuadMesh { Size = new Vector2(2, 2) }, MaterialOverride = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, BlendMode = BaseMaterial3D.BlendModeEnum.Mul, AlbedoColor = new Color(.5f, .5f, .5f).LinearToSrgb() } });
            AddChild(new TextureRect { Texture = vp.GetTexture(), Position = new Vector2((index % 8) * 96, (index / 8) * 96), Size = new Vector2(96, 96) });
            cases.Add((name, vp, accept));
        }
        Case("unlit ignores tint/alpha", Make("Unlit/Texture", new U.Color(0, 0, 0, 0), .1f), White);
        var ouji = Make("CustomOuji", new U.Color(1, 1, 1, .01f), .25f); ouji.EnableKeyword("_ALPHATEST_ON");
        Case("ouji raw alpha/no cutoff", ouji, c => c.R > .4f && c.R < .7f);
        var culled = Make("Unknown", U.Color.white); culled.SetFloat("_Cull", 1); Case("front culling", culled, Black);
        var twoSided = Make("Unknown", U.Color.white); twoSided.SetFloat("_Cull", 0); Case("two-sided", twoSided, White);
        var discard = Make("CustomStandardCutout", U.Color.white, .49f); discard.SetFloat("_Cutoff", .5f); Case("cutout below", discard, Black);
        var keep = Make("CustomStandardCutout", U.Color.white, .51f); keep.SetFloat("_Cutoff", .5f); Case("cutout above", keep, White);
        Case("particle ignores material tint", Make("CustomParticleAdd", new U.Color(0, 0, 0, 0)), White);
        var rawCut = Make("CustomStandardTransparent", new U.Color(1, 1, 1, .1f), .6f); rawCut.SetFloat("_Cutoff", .5f); rawCut.SetFloat("_AlphaRatio", .5f);
        Case("transparent raw cutoff before tint/ratio", rawCut, c => c.R > .1f && c.R < .3f);
        var rawDiscard = Make("CustomStandardTransparent", U.Color.white, .49f); rawDiscard.SetFloat("_Cutoff", .5f);
        Case("transparent unconditional cutoff", rawDiscard, Black);
        // A prop seen from afar: a cutoff saved in its material is not a property of these shaders.
        var far = Make("CustomStandardSimple", U.Color.white, .3f); far.SetFloat("_Cutoff", .5f);
        Case("distant prop blends its faint texels", far, c => c.R > .1f && c.R < .9f);
        var farEmpty = Make("CustomStandardSimple", U.Color.white, 0); farEmpty.SetFloat("_Cutoff", .5f);
        Case("distant prop without alpha draws nothing", farEmpty, Black);
        var farCut = Make("CustomStandardSimpleCutout", U.Color.white, .3f); farCut.SetFloat("_Cutoff", .5f);
        Case("distant cutout prop keeps its faint texels", farCut, c => !Black(c));
        // st1's window glass: One/OneMinusSrcAlpha from the material, and the program does not multiply by alpha.
        var glass = Make("CustomBackGround", U.Color.white, .25f); glass.SetFloat("_SrcBlend", 1); glass.SetFloat("_DstBlend", 10); glass.SetFloat("_ZWrite", 0);
        Case("window glass adds its full colour", glass, White);
        var faded = new U.Material(glass); faded.SetFloat("_SrcBlend", 5);
        Case("alpha blended background is weighted by alpha", faded, c => c.R > .52f && c.R < .56f);
        // The mark over a submerged katamari: ZTest Always, One/OneMinusSrcAlpha, u mirrored.
        U.Material Mark(float left, float right)
        {
            var tex = new U.Texture2D(2, 1) { filterMode = U.FilterMode.Point }; tex.SetPixel(0, 0, new U.Color(0, 0, 0, left)); tex.SetPixel(1, 0, new U.Color(0, 0, 0, right)); tex.Apply();
            var mark = new U.Material(U.Shader.Find("KatamariMark")) { mainTexture = tex, renderQueue = 3000 }; mark.SetFloat("_ZWrite", 1); return mark;
        }
        Case("katamari mark darkens what covers it", Mark(.25f, .25f), c => c.R > .86f && c.R < .90f, covered: true);
        Case("katamari mark is mirrored", Mark(0, 1), Black, x: .5f, covered: true); // the middle of the picture is u .25
        Case("katamari mark is empty at zero alpha", Mark(1, 0), White, x: .5f, covered: true);
        // The original stencil keeps the Prince in front of whatever is stuck to the ball, and of nothing else.
        Case("stuck prop does not cover the Prince", Make("CustomOuji", U.Color.white), c => c.R > .895f && c.R < .915f, nearer: Make("CustomStandardGet", U.Color.black));
        Case("the Prince's near side stays in front there", Make("CustomOuji", U.Color.white), c => c.R > .895f && c.R < .915f, nearer: Make("CustomStandardGet", U.Color.black), two: true);
        // Smoke and glows come after everything opaque, whatever their sorting order says.
        Case("smoke in front of the Prince is drawn over him", Make("CustomOuji", U.Color.white), c => c.R is > .6f and < .72f, nearer: Make("Smoke", U.Color.white));
        Case("stuck prop covers scenery", Make("CustomStandard", U.Color.white), Black, nearer: Make("CustomStandardGet", U.Color.black));
        Case("loose prop covers the Prince", Make("CustomOuji", U.Color.white), Black, nearer: Make("CustomStandard", U.Color.black));
        // Behind the ball he is not drawn, so what is stuck in front of it stays whole.
        foreach (var hides in new[] { "KatamariBall", "KatamariBallTransparent" })
            Case($"stuck prop is whole where {hides} hides the Prince", Make("CustomOuji", U.Color.white), Black, nearer: Make("CustomStandardGet", U.Color.black), between: Make(hides, U.Color.white), ball: .5f);
        // An unset shader global reads zero: before the first mission the Prince keeps the 0.8 of his formula.
        Case("ouji before any light is set", Make("CustomOuji", U.Color.white), c => c.R > .895f && c.R < .915f);
        U.Shader.SetGlobalVector("g_dirLightColor", new U.Vector4(1, 1, 1, 0));
        Case("ouji with a light colour but no position", Make("CustomOuji", U.Color.white), c => c.R > .895f && c.R < .915f);
        U.Shader.SetGlobalVector("g_uniLightPosition", new U.Vector4(0, 0, -1, 0));
        Case("ouji source object normal", Make("CustomOuji", new U.Color(.5f, .5f, .5f, 1)), c => c.R > .62f && c.R < .67f); // Color upload linearizes .5; .8*linear(.5)+.2 -> sRGB .643
        var tutorial=Make("CustomTutorial",new U.Color(0,0,0,1));tutorial.SetFloat("_Cutoff",1);tutorial.SetFloat("_AlphaRatio",0);
        Case("tutorial adds tint to sampled RGB and ignores cutoff/ratio",tutorial,White);
        Case("tutorial discards zero tinted alpha",Make("CustomTutorial",new U.Color(1,1,1,0)),Black);
        U.Shader.SetGlobalVector("_LightColor0",new U.Vector4(1,1,1,0));
        U.Shader.SetGlobalVector("_WorldSpaceLightPos0",new U.Vector4(0,0,-1,0));
        var standardAdd=Make("CustomStandardAdd",new U.Color(0,0,0,1));standardAdd.SetFloat("_Cutoff",.5f);
        Case("standard additive uses original built-in light registers",standardAdd,White);
        var standardAddFade=Make("CustomStandardAdd",new U.Color(0,0,0,1));standardAddFade.SetFloat("_Cutoff",.5f);standardAddFade.SetFloat("_AlphaRatio",0);
        Case("standard additive ratio controls output alpha",standardAddFade,Black);
        var drawLight=new U.GameObject("source directional light").AddComponent<U.Light>();drawLight.type=U.LightType.Directional;drawLight.color=new U.Color(1,0,0,1);drawLight.intensity=1;
        U.Shader.SetGlobalVector("_LightColor0",new U.Vector4(0,0,0,0));
        U.RenderSettings.ambientLight=new U.Color(.5f,.25f,.75f,1);
        // Standard conserves energy (0.96 x ambient); the untagged additive pass
        // returns the ambient color itself, so both sides of .5/.25/.75 occur.
        bool Flat(Color c)=>c.R>.47f && c.R<.51f && c.G>.23f && c.G<.26f && c.B>.71f && c.B<.76f;
        Case("untagged standard additive keeps ambient with a scene directional",Make("CustomStandardAdd",U.Color.white),Flat,drawLight);
        // LIGHTPROBE_SH's constant Flat term must illuminate a face even with
        // no direct light/reflection, and occlusion/metallic still apply to it.
        U.RenderSettings.ambientMode=3;
        U.RenderSettings.ambientIntensity=4.85f;
        U.RenderSettings.reflectionCube=null;
        Case("Standard Flat indirect diffuse ignores skybox intensity",Make("Standard",U.Color.white),Flat);
        var occluded=Make("Standard",U.Color.white);
        var ao=new U.Texture2D(1,1);ao.SetPixel(0,0,new U.Color(1,0,1,1));ao.Apply();
        occluded.SetTexture("_OcclusionMap",ao);
        Case("Standard occlusion applies without a reflection cube",occluded,Black);
        var unoccluded=new U.Material(occluded);unoccluded.SetFloat("_OcclusionStrength",0);
        Case("Standard zero occlusion strength retains diffuse",unoccluded,Flat);
        var metal=Make("Standard",U.Color.white);metal.SetFloat("_Metallic",1);
        Case("Standard metal has no indirect diffuse",metal,Black);
        U.RenderSettings.ambientMode=0;
        U.RenderSettings.skybox=new U.Material(U.Shader.Find("Standard"));
        Case("Standard unresolved sky probe does not use Flat color",Make("Standard",U.Color.white),Black);
        // The credits' small Home Planet and Space Mushroom each carry a point light: a vertex light in REROLL.
        // One unit in front of the middle: at every corner cos .577, distance squared 3, so 13.57*.577/(1+25*3/4)*.96 = .381.
        var lampGo=new U.GameObject("lamp");lampGo.transform.position=new U.Vector3(0,0,-1);
        var lamp=lampGo.AddComponent<U.Light>();lamp.intensity=13.57f;lamp.range=2;
        var lit=new U.GameObject("lit").AddComponent<U.MeshRenderer>();
        Case("Standard takes a point light at its vertices",Make("Standard",U.Color.white),c=>c.R>.64f && c.R<.665f,probe:StandardProbe.Secondary(lit,new[]{lamp},null));
        // The light reaches 2: a box that starts 1.9 away gets it, one that starts 2.1 away does not.
        U.MeshRenderer Boxed(float gap)
        {
            var go=new U.GameObject("boxed");go.transform.position=new U.Vector3(0,0,-1+gap+.5f);
            go.AddComponent<U.MeshFilter>().sharedMesh=new U.Mesh{bounds=new U.Bounds(U.Vector3.zero,U.Vector3.one)};
            return go.AddComponent<U.MeshRenderer>();
        }
        Case("point light reaches a box within its range",Make("Standard",U.Color.white),c=>c.R>.64f && c.R<.665f,probe:StandardProbe.Secondary(Boxed(1.9f),new[]{lamp},null));
        Case("point light stops at its range",Make("Standard",U.Color.white),Black,probe:StandardProbe.Secondary(Boxed(2.1f),new[]{lamp},null));
        U.RenderSettings.skybox=null;
        // REROLL's UI_Star: Skybox mode with no skybox lights with the sky color.
        Case("Standard Skybox mode without a skybox uses the sky color as Flat",Make("Standard",U.Color.white),Flat);
        U.RenderSettings.ambientLight=new U.Color(.5f,.5f,.5f,1);
        U.RenderSettings.ambientIntensity=1;
        // Ambient occlusion multiplies what the 8-bit target kept, so a surface lit above 1 still darkens.
        U.Shader.SetGlobalVector("g_dirLightColor", new U.Vector4(2, 2, 2, 0));
        U.Shader.SetGlobalVector("g_dirLightPosition", new U.Vector4(0, 0, -1, 0));
        Case("overlit prop is limited before occlusion", Make("KatamariBall", U.Color.white), c => c.R > .72f && c.R < .75f, halved: true);
        Case("overlit background is limited before occlusion", Make("CustomBackGround", U.Color.white), c => c.R > .72f && c.R < .75f, halved: true);
        U.Shader.SetGlobalVector("g_dirLightColor", new U.Vector4(1, 1, 1, 0));
        U.Shader.SetGlobalVector("g_dirLightPosition",new U.Vector4(0,0,1,0));
        var nice=Make("NiceCollectionMono",U.Color.white);nice.SetFloat("_AlphaRatio",0);
        Case("Nice normal uses custom lighting and ignores ratio",nice,c=>c.R>.48f && c.R<.52f);
        var niceCut=Make("NiceCollectionMono",new U.Color(1,1,1,.2f),.6f);niceCut.SetFloat("_Cutoff",.5f);
        Case("Nice normal cuts tinted alpha",niceCut,Black);
        var niceTransparent=Make("NiceCollectionMonoTransparent",new U.Color(1,1,1,.2f),.6f);niceTransparent.SetFloat("_Cutoff",.5f);niceTransparent.SetFloat("_AlphaRatio",0);
        Case("Nice transparent cuts raw alpha and ignores ratio",niceTransparent,c=>c.R>.16f && c.R<.20f);
        var niceOpaque=Make("NiceCollectionMono2",new U.Color(1,1,1,0),0);niceOpaque.SetFloat("_Cutoff",1);
        Case("Nice2 retains opaque RGB at zero alpha without cutoff",niceOpaque,c=>c.R>.48f && c.R<.52f);
        var niceAdd=Make("NiceCollectionMonoTransparentAdd",new U.Color(1,1,1,.5f));niceAdd.SetFloat("_Cutoff",1);niceAdd.SetFloat("_AlphaRatio",0);
        Case("Nice additive uses lit RGB and tinted alpha without cutoff",niceAdd,c=>c.R>.34f && c.R<.38f);
        // A scene with a skybox lights Standard from its probe alone.
        U.RenderSettings.skybox=new U.Material(U.Shader.Find("Standard"));
        // Original native kernel has peak1, side3/34 and back1/17. These
        // source normals are constant; curved-mesh interpolation stays a
        // separate real-scene check (L2 vertex, L0/L1 fragment).
        Case("Standard SH front normalization",Make("Standard",U.Color.white),c=>c.R>.97f && c.R<.99f,
            probe:StandardProbe.Directional(new U.Vector3(0,0,-1),Colors.White));
        Case("Standard SH side retains normalized L2 contribution",Make("Standard",U.Color.white),c=>c.R>.31f && c.R<.34f,
            probe:StandardProbe.Directional(new U.Vector3(0,1,0),Colors.White));
        Case("Standard SH back retains normalized L2 contribution",Make("Standard",U.Color.white),c=>c.R>.25f && c.R<.28f,
            probe:StandardProbe.Directional(new U.Vector3(0,0,1),Colors.White));
        U.RenderSettings.skybox=null;
        U.RenderSettings.ambientLight=U.Color.black;
        drawLight.color=U.Color.white;
        var shiny=Make("Standard (Specular setup)",U.Color.white);
        shiny.SetColor("_SpecColor",U.Color.white);
        Case("Standard specular highlights enabled control",shiny,White,drawLight);
        var matte=new U.Material(shiny);matte.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
        Case("Standard specular keyword suppresses direct LUT only",matte,Black,drawLight);
        var diffuseOnly=Make("Standard (Specular setup)",U.Color.white);
        diffuseOnly.SetColor("_SpecColor",new U.Color(.5f,.5f,.5f));
        diffuseOnly.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
        drawLight.intensity=.25f;
        Case("Standard disabled highlights retain conserved direct diffuse",diffuseOnly,c=>c.R>.478f && c.R<.484f,drawLight);
        // A uniform linear cube isolates indirect specular from the direct LUT.
        var faces=new Godot.Collections.Array<Image>();
        for(int i=0;i<6;i++){var face=Image.CreateEmpty(1,1,false,Image.Format.Rgbf);face.Fill(new Color(.25f,.25f,.25f));faces.Add(face);}
        var cube=new Godot.Cubemap();cube.CreateFromImages(faces);
        foreach(var face in faces)face.Dispose();
        U.RenderSettings.reflectionCube=new U.Cubemap{godotCubemap=cube};
        U.RenderSettings.reflectionIntensity=1;
        Case("Standard disabled highlights retain cube reflections",new U.Material(matte),c=>c.R>.533f && c.R<.540f);
        U.RenderSettings.reflectionCube=null;
        var emissive=Make("Standard",new U.Color(0,0,0,1));
        emissive.SetColor("_EmissionColor",new U.Color(.5f,.25f,.75f,0));
        emissive.SetTexture("_OcclusionMap",ao);
        Case("Standard emission requires keyword",emissive,Black);
        var emissionOn=new U.Material(emissive);emissionOn.EnableKeyword("_EMISSION");
        Case("Standard emission ignores albedo tint AO and emission alpha",emissionOn,
            c=>Math.Abs(c.R-.5f)<.01f && Math.Abs(c.G-.25f)<.01f && Math.Abs(c.B-.75f)<.01f);
        var mappedEmission=new U.Material(emissionOn);
        var emissionTexture=new U.Texture2D(1,1);emissionTexture.SetPixel(0,0,new U.Color(.5f,1,.25f,0));emissionTexture.Apply();
        mappedEmission.SetTexture("_EmissionMap",emissionTexture);
        mappedEmission.SetColor("_EmissionColor",new U.Color(1,.5f,1,0));
        Case("Standard emission multiplies map RGB without map alpha",mappedEmission,
            c=>Math.Abs(c.R-.5f)<.01f && Math.Abs(c.G-.5f)<.01f && Math.Abs(c.B-.25f)<.01f);
        var emissionUv=new U.Material(emissionOn);
        var emissionStrip=new U.Texture2D(2,1);emissionStrip.SetPixel(0,0,U.Color.red);emissionStrip.SetPixel(1,0,U.Color.green);emissionStrip.Apply();
        emissionUv.SetTexture("_EmissionMap",emissionStrip);emissionUv.SetColor("_EmissionColor",U.Color.white);
        emissionUv.mainTextureScale=U.Vector2.zero;emissionUv.mainTextureOffset=new U.Vector2(.75f,.5f);
        emissionUv.SetTextureScale("_EmissionMap",U.Vector2.zero);emissionUv.SetTextureOffset("_EmissionMap",new U.Vector2(.25f,.5f));
        Case("Standard emission shares MainTex UV rather than its own ST",emissionUv,c=>c.R<.01f && c.G>.99f && c.B<.01f);
        var specularEmission=new U.Material(emissionOn);specularEmission.shader=U.Shader.Find("Standard (Specular setup)");
        Case("Standard specular setup retains emission",specularEmission,
            c=>Math.Abs(c.R-.5f)<.01f && Math.Abs(c.G-.25f)<.01f && Math.Abs(c.B-.75f)<.01f);
        // CustomStandardEmission's base BRDF is still approximate. Isolate its
        // independently recovered post-BRDF emission with black albedo/tint.
        var angel=new U.Material(emissive);angel.shader=U.Shader.Find("CustomStandardEmission");
        Case("Custom emission requires keyword",angel,Black);
        angel=new U.Material(angel);angel.EnableKeyword("_EMISSION");
        Case("Custom emission white default ignores tint AO and emission alpha",angel,
            c=>Math.Abs(c.R-.5f)<.01f && Math.Abs(c.G-.25f)<.01f && Math.Abs(c.B-.75f)<.01f);
        var angelMapped=new U.Material(mappedEmission);angelMapped.shader=angel.shader;
        Case("Custom emission map RGB ignores map alpha",angelMapped,
            c=>Math.Abs(c.R-.5f)<.01f && Math.Abs(c.G-.5f)<.01f && Math.Abs(c.B-.25f)<.01f);
        var angelUv=new U.Material(emissionUv);angelUv.shader=angel.shader;
        Case("Custom emission shares MainTex UV",angelUv,c=>c.R<.01f && c.G>.99f && c.B<.01f);
        var angelAlpha=new U.Material(angel);angelAlpha.color=new U.Color(0,0,0,0);
        angelAlpha.SetFloat("_SrcBlend",5);angelAlpha.SetFloat("_DstBlend",10);
        angelAlpha.SetFloat("_Cutoff",1);angelAlpha.SetFloat("_AlphaRatio",0);
        Case("Custom emission retains source opaque alpha with bound blending",angelAlpha,
            c=>Math.Abs(c.R-.5f)<.01f && Math.Abs(c.G-.25f)<.01f && Math.Abs(c.B-.75f)<.01f);
    }
    public override void _Process(double delta)
    {
        if (done || directory == null || ++frames < 8) return;
        done = true;
        Capture();
    }
    void Capture()
    {
        GD.Print("MATERIAL_CONTRACT awaiting frame readback");
        RenderingServer.ForceDraw();
        var results = new List<object>(); bool passed = true;
        foreach (var item in cases)
        {
            var pixel = KatamariReroll.Host.Render.ViewportImage.Read(item.View).GetPixel(48, 48); bool ok = item.Accept(pixel); passed &= ok;
            results.Add(new { name = item.Name, passed = ok, rgba = new[] { pixel.R, pixel.G, pixel.B, pixel.A } });
        }
        Directory.CreateDirectory(directory);
        KatamariReroll.Host.Render.ViewportImage.Read(GetViewport()).SavePng(Path.Combine(directory, "title.png"));
        File.WriteAllText(Path.Combine(directory, "material-contract.json"), JsonSerializer.Serialize(new { scope = "synthetic native shader diagnostic, not original game reference", passed, cases = results }, new JsonSerializerOptions { WriteIndented = true }));
        GD.Print($"MATERIAL_CONTRACT {(passed ? "PASS" : "FAIL")} {cases.Count}"); GetTree().Quit(passed ? 0 : 1);
    }
}
