// SPDX-License-Identifier: MIT
using System;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

/// Opt-in checks for color/vector uniforms, UV aliases and warm publication allocations.
public partial class MaterialPublicationContract : Node
{
    public override void _Ready()
    {
        try
        {
            int checks = 0;
            void Check(bool yes, string message) { checks++; if (!yes) throw new Exception(message); }
            var source = new U.Material(U.Shader.Find("Unlit/Texture"));
            source.mainTextureScale = new U.Vector2(2, 3);
            source.SetTextureOffset("_MainTex", new U.Vector2(.2f, .4f));
            Check(source.GetTextureScale("_MainTex") == source.mainTextureScale, "Scale property aliases string API");
            Check(source.mainTextureOffset == new U.Vector2(.2f, .4f), "Offset property aliases string API");
            source.SetTextureScale(U.Shader.PropertyToID("_MainTex"), new U.Vector2(4, 5));
            source.mainTextureOffset = new U.Vector2(.6f, .8f);
            Check(source.mainTextureScale == new U.Vector2(4, 5), "Scale property aliases ID API");
            Check(source.GetTextureOffset("_MainTex") == source.mainTextureOffset, "Offset writes retain generic visibility");
            source.color = new U.Color(.1f, .2f, .3f, .4f);
            var shared = (ShaderMaterial)MaterialBridge.Material(source);
            using (var tint = shared.GetShaderParameter(ShaderUniforms.Tint))
                Check(tint.VariantType == Variant.Type.Color && tint.AsColor() == new Color(.1f, .2f, .3f, .4f), "Color tint retains variant type and components");
            var block = new U.MaterialPropertyBlock();
            block.SetVector("_Color", new U.Vector4(.4f, .3f, .2f, .1f));
            var instance = (ShaderMaterial)MaterialBridge.Material(source, block);
            using (var tint = instance.GetShaderParameter(ShaderUniforms.Tint))
                Check(tint.VariantType == Variant.Type.Vector4 && tint.AsVector4() == new Vector4(.4f, .3f, .2f, .1f), "Vector tint retains variant type and components");
            source.color = U.Color.red;
            MaterialBridge.Material(source, block, instance);
            using (var tint = instance.GetShaderParameter(ShaderUniforms.Tint))
                Check(tint.AsVector4() == new Vector4(.4f, .3f, .2f, .1f), "Vector override survives source color changes");
            block.SetColor("_Color", U.Color.green);
            MaterialBridge.Material(source, block, instance);
            using (var tint = instance.GetShaderParameter(ShaderUniforms.Tint))
                Check(tint.VariantType == Variant.Type.Color && tint.AsColor() == Colors.Green, "Vector-to-color override transition");
            MaterialBridge.Material(source);
            using (var tint = shared.GetShaderParameter(ShaderUniforms.Tint))
                Check(tint.AsColor() == Colors.Red, "Source color mutation still publishes");

            void NoAlloc(Func<Godot.Material> publish, string name)
            {
                for (int i = 0; i < 200; i++) { MaterialBridge.BeginFrame(); publish(); MaterialBridge.EndFrame(); }
                long bytes = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; i++) { MaterialBridge.BeginFrame(); publish(); MaterialBridge.EndFrame(); }
                long allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
                Check(allocated == 0, name + " warm publications allocated " + allocated + " bytes");
            }
            NoAlloc(() => MaterialBridge.Material(source), "Shared color");
            block.SetVector("_Color", new U.Vector4(.4f, .3f, .2f, .1f));
            NoAlloc(() => MaterialBridge.Material(source, block, instance), "Instance vector");
            var renderer=new U.GameObject("Standard publication renderer").AddComponent<U.MeshRenderer>();renderer.gameObject.layer=3;
            var main=new U.GameObject("Bright Auto directional").AddComponent<U.Light>();main.type=U.LightType.Directional;main.intensity=1.2f;
            var fill=new U.GameObject("Secondary Auto directional").AddComponent<U.Light>();fill.type=U.LightType.Directional;fill.intensity=.5f;
            var lights=new[]{fill,main};
            Check(RendererBridge.Directional(renderer,lights,true)==main,"Brightest Auto light is forward base");
            var probe=StandardProbe.Secondary(renderer,lights,main);
            Check(Math.Abs(probe.Ar.Z+4f/17)<1e-6f && Math.Abs(probe.Br.Z-15f/68)<1e-6f,"Secondary light retains native normalized L1/L2 with intensity");
            fill.enabled=false;
            Check(StandardProbe.Secondary(renderer,lights,main)==default,"Disabled secondary excluded");fill.enabled=true;
            fill.cullingMask=1<<4;
            Check(StandardProbe.Secondary(renderer,lights,main)==default,"Secondary layer mask respected");fill.cullingMask=-1;
            fill.renderMode=U.LightRenderMode.ForcePixel;
            Check(StandardProbe.Secondary(renderer,lights,main)==default,"Additional pixel lights do not become SH");fill.renderMode=U.LightRenderMode.Auto;
            main.renderMode=U.LightRenderMode.ForceVertex;
            Check(RendererBridge.Directional(renderer,lights,true)==fill,"NotImportant light is excluded from forward base");main.renderMode=U.LightRenderMode.Auto;
            var standard=new U.Material(U.Shader.Find("Standard"));var standardBlock=new U.MaterialPropertyBlock();
            var standardInstance=(ShaderMaterial)MaterialBridge.Material(standard,standardBlock,null,main,probe);
            NoAlloc(()=>MaterialBridge.Material(standard,standardBlock,standardInstance,main,StandardProbe.Secondary(renderer,lights,main)),"Standard SH publication");
            Check(standardInstance.GetShaderParameter("source_specular_highlights").AsBool(),"Standard highlights default on");
            standard.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
            MaterialBridge.Material(standard,standardBlock,standardInstance,main,probe);
            Check(!standardInstance.GetShaderParameter("source_specular_highlights").AsBool(),"Highlight keyword change reaches existing draw instance");
            NoAlloc(()=>MaterialBridge.Material(standard,standardBlock,standardInstance,main,probe),"Standard disabled highlight publication");
            standard.DisableKeyword("_SPECULARHIGHLIGHTS_OFF");
            MaterialBridge.Material(standard,standardBlock,standardInstance,main,probe);
            Check(standardInstance.GetShaderParameter("source_specular_highlights").AsBool(),"Disabling keyword restores direct highlights");
            Check(!standardInstance.GetShaderParameter("source_emission_enabled").AsBool() && standardInstance.GetShaderParameter("source_emission_color").AsVector3()==Vector3.Zero,"Standard emission defaults off with black color");
            standard.EnableKeyword("_EMISSION");standard.SetColor("_EmissionColor",new U.Color(.5f,.25f,.75f,0));
            MaterialBridge.Material(standard,standardBlock,standardInstance,main,probe);
            var emissionLinear=new Color(.5f,.25f,.75f).SrgbToLinear();
            Check(standardInstance.GetShaderParameter("source_emission_enabled").AsBool() && standardInstance.GetShaderParameter("source_emission_color").AsVector3()==new Vector3(emissionLinear.R,emissionLinear.G,emissionLinear.B),"Live emission keyword and linear Color reach existing instance");
            var emissionTexture=new U.Texture2D(1,1);emissionTexture.SetPixel(0,0,U.Color.red);emissionTexture.Apply();
            standardBlock.SetTexture("_EmissionMap",emissionTexture);standardBlock.SetVector("_EmissionColor",new U.Vector4(.4f,.3f,.2f,0));
            MaterialBridge.Material(standard,standardBlock,standardInstance,main,probe);
            Check(standardInstance.GetShaderParameter("source_emission_map").AsGodotObject()==emissionTexture.godotTexture && standardInstance.GetShaderParameter("source_emission_color").AsVector3()==new Vector3(.4f,.3f,.2f),"Emission block texture and raw vector override source");
            standardBlock.SetColor("_EmissionColor",new U.Color(.5f,.25f,.75f,0));
            MaterialBridge.Material(standard,standardBlock,standardInstance,main,probe);
            Check(standardInstance.GetShaderParameter("source_emission_color").AsVector3()==new Vector3(emissionLinear.R,emissionLinear.G,emissionLinear.B),"Emission block Color upload linearizes RGB");
            NoAlloc(()=>MaterialBridge.Material(standard,standardBlock,standardInstance,main,probe),"Standard emission publication");
            standard.DisableKeyword("_EMISSION");standardBlock.Clear();
            MaterialBridge.Material(standard,standardBlock,standardInstance,main,probe);
            Check(!standardInstance.GetShaderParameter("source_emission_enabled").AsBool() && standardInstance.GetShaderParameter("source_emission_map").AsGodotObject()!=emissionTexture.godotTexture,"Disabling emission and removing block restore source bindings");
            var angel=new U.Material(U.Shader.Find("CustomStandardEmission"));angel.EnableKeyword("_EMISSION");
            angel.SetColor("_EmissionColor",new U.Color(.5f,.25f,.75f,0));
            var angelInstance=(ShaderMaterial)MaterialBridge.Material(angel,standardBlock);
            Check(angelInstance.GetShaderParameter("source_emission_enabled").AsBool() && angelInstance.GetShaderParameter("source_emission_color").AsVector3()==new Vector3(emissionLinear.R,emissionLinear.G,emissionLinear.B),"Custom emission uses the same recovered linear color publication");
            standardBlock.SetTexture("_EmissionMap",emissionTexture);standardBlock.SetVector("_EmissionColor",new U.Vector4(.4f,.3f,.2f,0));
            MaterialBridge.Material(angel,standardBlock,angelInstance);
            Check(angelInstance.GetShaderParameter("source_emission_map").AsGodotObject()==emissionTexture.godotTexture && angelInstance.GetShaderParameter("source_emission_color").AsVector3()==new Vector3(.4f,.3f,.2f),"Custom emission retains instance texture and vector overrides");
            NoAlloc(()=>MaterialBridge.Material(angel,standardBlock,angelInstance),"Custom emission publication");
            angel.DisableKeyword("_EMISSION");standardBlock.Clear();MaterialBridge.Material(angel,standardBlock,angelInstance);
            Check(!angelInstance.GetShaderParameter("source_emission_enabled").AsBool() && angelInstance.GetShaderParameter("source_emission_map").AsGodotObject()!=emissionTexture.godotTexture,"Custom emission live keyword removal restores source bindings");
            angelInstance.Dispose();
            standardInstance.Dispose();U.Object.DestroyImmediate(renderer.gameObject);U.Object.DestroyImmediate(main.gameObject);U.Object.DestroyImmediate(fill.gameObject);
            // A see-through thing of the Collection has a second pass on the item page only, also where nothing else of it changes.
            var glass=new U.Material(U.Shader.Find("NiceCollectionMonoTransparent")); var glassBlock=new U.MaterialPropertyBlock(); ShaderMaterial glassInstance=null;
            bool Second(bool own)
            {
                MaterialBridge.BeginFrame();
                var drawn=(ShaderMaterial)(own?glassInstance=(ShaderMaterial)MaterialBridge.Material(glass,glassBlock,glassInstance):MaterialBridge.Material(glass));
                MaterialBridge.EndFrame(); return drawn.NextPass!=null;
            }
            Check(!Second(false) && !Second(true),"No second pass before the item page");
            int epoch=MaterialBridge.Epoch;
            var page=U.SceneManagement.SceneManager.CreateScene("UI_Collection_Mono");
            Check(Second(false) && Second(true),"The item page draws see-through things with a second pass");
            Check(MaterialBridge.Epoch!=epoch,"Things drawn already are looked at again as the item page opens"); epoch=MaterialBridge.Epoch;
            NoAlloc(()=>MaterialBridge.Material(glass),"See-through thing on the item page");
#pragma warning disable CS0612 // at once
            U.SceneManagement.SceneManager.UnloadScene(page);
#pragma warning restore CS0612
            Check(!page.isLoaded,"The item page is left");
            Check(!Second(false) && !Second(true),"No second pass after the item page");
            Check(MaterialBridge.Epoch!=epoch,"Things drawn already are looked at again as the item page closes");
            glassInstance.Dispose();
            instance.Dispose(); shared.Dispose();
            GD.Print($"MaterialPublicationContract PASS {checks}"); GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
