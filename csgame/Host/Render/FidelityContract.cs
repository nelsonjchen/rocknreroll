// SPDX-License-Identifier: MIT
using System;
using System.Linq;
using Godot;
using UI = UnityEngine.UI;
namespace KatamariReroll.Host.Render;

/// Opt-in, headless render geometry checks; never part of the release player loop.
public partial class FidelityContract : Node
{
    public override void _Ready()
    {
        try
        {
            int checks = 0;
            void Check(bool condition, string message) { checks++; if (!condition) throw new Exception(message); }
            foreach (var method in new[] { UI.Image.FillMethod.Radial90, UI.Image.FillMethod.Radial180, UI.Image.FillMethod.Radial360 })
            for (int origin = 0; origin < 4; origin++) foreach (bool clockwise in new[] { false, true })
            {
                float previous = 0;
                for (int step = 0; step <= 100; step++)
                {
                    float fill = step / 100f;
                    var triangles = ImageFill.Radial(method, fill, origin, clockwise);
                    float area = triangles.Sum(t => Math.Abs((t[1] - t[0]).Cross(t[2] - t[0])) / 2);
                    Check(area + 1e-5f >= previous && area <= 1.00001f, $"Non-monotonic area {method}/{origin}/{clockwise}/{fill}: {area}");
                    Check(triangles.SelectMany(t => t).All(p => p.X >= -1e-5 && p.X <= 1.00001 && p.Y >= -1e-5 && p.Y <= 1.00001), "Fill escaped sprite");
                    if (step == 0 || step == 50 || step == 100 || (method == UI.Image.FillMethod.Radial360 && step % 25 == 0))
                        Check(Math.Abs(area - fill) < 1e-5, $"Wrong anchor area {method}/{origin}/{clockwise}/{fill}: {area}");
                    previous = area;
                }
            }
            // Origin360 Right clockwise starts in the bottom-right quadrant.
            var quarter = ImageFill.Radial(UI.Image.FillMethod.Radial360, .25f, 1, true).SelectMany(t => t);
            Check(quarter.All(p => p.X >= .5f - 1e-5f && p.Y <= .5f + 1e-5f), "360 Right origin/direction");
            var root = new UnityEngine.GameObject("sorting-root").AddComponent<UnityEngine.Canvas>(); root.sortingOrder = 20;
            var nested = new UnityEngine.GameObject("nested-override").AddComponent<UnityEngine.Canvas>(); nested.transform.SetParent(root.transform, false); nested.overrideSorting = true; nested.sortingOrder = 5;
            var ordinary = new UnityEngine.GameObject("nested-inline").AddComponent<UnityEngine.Canvas>(); ordinary.transform.SetParent(root.transform, false); ordinary.sortingOrder = 100;
            var passes = NativeCanvas.SortPasses(new[] { root, ordinary, nested });
            Check(passes.Length == 2 && ReferenceEquals(passes[0], nested) && ReferenceEquals(passes[1], root), "Nested sorting overrides get independent ordered passes");
            nested.enabled = false; Check(NativeCanvas.SortPasses(new[] { root, nested }).Length == 1, "Disabled sorting override does not draw");
            var parentGroup = root.gameObject.AddComponent<UnityEngine.CanvasGroup>(); parentGroup.alpha = .5f;
            var childGroup = ordinary.gameObject.AddComponent<UnityEngine.CanvasGroup>(); childGroup.alpha = .4f;
            Check(Math.Abs(NativeCanvas.GroupAlpha(ordinary.transform) - .2f) < 1e-6, "Ancestor canvas group alpha multiplies");
            childGroup.ignoreParentGroups = true;
            Check(Math.Abs(NativeCanvas.GroupAlpha(ordinary.transform) - .4f) < 1e-6, "ignoreParentGroups resets inherited alpha");
            childGroup.enabled = false;
            Check(Math.Abs(NativeCanvas.GroupAlpha(ordinary.transform) - .5f) < 1e-6, "Disabled group does not reset inherited alpha");
            var renderer = new UnityEngine.GameObject("block-copy").AddComponent<UnityEngine.MeshRenderer>();
            var block = new UnityEngine.MaterialPropertyBlock(); block.SetFloat("_AlphaRatio", .25f); renderer.SetPropertyBlock(block); block.SetFloat("_AlphaRatio", 1);
            var readback = new UnityEngine.MaterialPropertyBlock(); renderer.GetPropertyBlock(readback);
            Check(Math.Abs(readback.GetFloat("_AlphaRatio") - .25f) < 1e-6, "SetPropertyBlock snapshots caller data");
            readback.SetFloat("_AlphaRatio", .5f); var other = new UnityEngine.MaterialPropertyBlock(); renderer.GetPropertyBlock(other);
            Check(Math.Abs(other.GetFloat("_AlphaRatio") - .25f) < 1e-6, "GetPropertyBlock copies without exposing renderer state");
            var material = new UnityEngine.Material(UnityEngine.Shader.Find("CustomStandardTransparent")); material.SetFloat("_AlphaRatio", 1);
            var instance = (ShaderMaterial)MaterialBridge.Material(material, other);
            Check(Math.Abs(instance.GetShaderParameter("alpha_ratio").AsSingle() - .25f) < 1e-6, "Property block reaches shader uniform");
            var shared = (ShaderMaterial)MaterialBridge.Material(material);
            Check(Math.Abs(shared.GetShaderParameter("alpha_ratio").AsSingle() - 1) < 1e-6 && !ReferenceEquals(shared, instance), "Property block does not mutate shared material resource");
            renderer.SetPropertyBlock(null); renderer.GetPropertyBlock(readback); Check(readback.isEmpty, "Null clears property block");
            other.SetVector("_MainTex_ST", new UnityEngine.Vector4(2,3,.2f,.4f));
            MaterialBridge.Material(material, other, instance);
            Check(instance.GetShaderParameter("uv_scale").AsVector2() == new Vector2(2,3) && instance.GetShaderParameter("uv_offset").AsVector2() == new Vector2(.2f,.4f), "Property-block texture scale/offset reaches shader");
            MaterialBridge.BeginFrame();material.SetFloat("_AlphaRatio",.3f);var frameMaterial=(ShaderMaterial)MaterialBridge.Material(material);
            Check(ReferenceEquals(frameMaterial,MaterialBridge.Material(material)),"Shared material instances reuse a flush publication");
            MaterialBridge.EndFrame();material.SetFloat("_AlphaRatio",.7f);MaterialBridge.BeginFrame();MaterialBridge.Material(material);MaterialBridge.EndFrame();
            Check(Math.Abs(frameMaterial.GetShaderParameter("alpha_ratio").AsSingle()-.7f)<1e-6,"Changed shared uniforms publish again on the next flush");
            var lightObject=new UnityEngine.GameObject("builtin directional contract");var builtinLight=lightObject.AddComponent<UnityEngine.Light>();builtinLight.type=UnityEngine.LightType.Directional;builtinLight.color=new UnityEngine.Color(1,.5f,.25f,1);builtinLight.intensity=2;
            Check(ReferenceEquals(RendererBridge.Directional(renderer,new[]{builtinLight}),builtinLight),"One eligible original directional light binds built-in draw registers");
            var secondLight=new UnityEngine.GameObject("second directional contract").AddComponent<UnityEngine.Light>();secondLight.type=UnityEngine.LightType.Directional;
            Check(RendererBridge.Directional(renderer,new[]{builtinLight,secondLight})==null,"Multiple directional lights do not guess forward-base selection");
            secondLight.cullingMask=0;Check(ReferenceEquals(RendererBridge.Directional(renderer,new[]{builtinLight,secondLight}),builtinLight),"Source light layer mask excludes ineligible draw lights");
            var builtinMaterial=new UnityEngine.Material(UnityEngine.Shader.Find("Standard"));
            var builtinInstance=(ShaderMaterial)MaterialBridge.Material(builtinMaterial,new UnityEngine.MaterialPropertyBlock(),null,builtinLight);
            // The project is in linear colour space: Unity uploads Light.color as
            // linear (sRGB 1/.5/.25 -> 1/.214041/.050876) times intensity 2.
            var publishedLight=builtinInstance.GetShaderParameter("source_light").AsVector3();
            var publishedDirection=builtinInstance.GetShaderParameter("source_direction").AsVector3();var lightBound=builtinInstance.GetShaderParameter("custom_light_bound").AsBool();
            Check((publishedLight-new Vector3(2,.428082f,.101752f)).Length()<1e-4f && publishedDirection==new Vector3(0,0,-1) && lightBound,$"Built-in light color/intensity and inverse forward publish in Unity coordinates (light {publishedLight}, direction {publishedDirection}, bound {lightBound})");
            builtinInstance.Dispose();
            instance.Dispose();
            var cameraParent = new UnityEngine.GameObject("camera-scale-parent");
            var cameraObject = new UnityEngine.GameObject("camera-scale-child");
            cameraObject.transform.SetParent(cameraParent.transform, false);
            cameraParent.transform.localScale = UnityEngine.Vector3.zero;
            cameraObject.transform.rotation = UnityEngine.Quaternion.Euler(13, 27, 9);
            var cameraPose = NativeRenderHost.CameraTransform(cameraObject.transform);
            Check(Math.Abs(cameraPose.Basis.Determinant() - 1) < 1e-5, "Camera ignores singular inherited scale");
            cameraParent.transform.localScale = new UnityEngine.Vector3(2, 3, 4);
            var scaledCameraPose = NativeRenderHost.CameraTransform(cameraObject.transform);
            Check(cameraPose.Basis.IsEqualApprox(scaledCameraPose.Basis), "Camera orientation is independent of inherited nonuniform scale");
            cameraObject.transform.localPosition=new UnityEngine.Vector3(25,35,0);
            var canvasPosition=NativeCanvas.RelativeMatrix(cameraObject.transform,cameraParent.transform).MultiplyPoint3x4(UnityEngine.Vector3.zero);
            cameraParent.transform.localScale=UnityEngine.Vector3.zero;
            var zeroRootPosition=NativeCanvas.RelativeMatrix(cameraObject.transform,cameraParent.transform).MultiplyPoint3x4(UnityEngine.Vector3.zero);
            Check(canvasPosition==zeroRootPosition && canvasPosition==new UnityEngine.Vector3(25,35,0),"Canvas-local geometry excludes serialized zero root scale");
            var originalCamera=cameraObject.AddComponent<UnityEngine.Camera>();
            originalCamera.fieldOfView=23;originalCamera.depth=7;originalCamera.cullingMask=1<<19;originalCamera.clearFlags=UnityEngine.CameraClearFlags.Depth;
            originalCamera.backgroundColor=new UnityEngine.Color(.1f,.2f,.3f,.4f);originalCamera.targetTexture=new UnityEngine.RenderTexture(32,64,24);
            var clonedCamera=UnityEngine.Object.Instantiate(cameraObject).GetComponent<UnityEngine.Camera>();
            Check(clonedCamera.fieldOfView==23 && clonedCamera.depth==7 && clonedCamera.cullingMask==(1<<19) && clonedCamera.clearFlags==UnityEngine.CameraClearFlags.Depth,"Cloned camera preserves optical settings and composition state");
            Check(ReferenceEquals(clonedCamera.targetTexture,originalCamera.targetTexture) && clonedCamera.backgroundColor.Equals(originalCamera.backgroundColor),"Cloned camera retains shared target and authored background");
            var originalCanvas=cameraObject.AddComponent<UnityEngine.Canvas>();originalCanvas.renderMode=UnityEngine.RenderMode.ScreenSpaceCamera;originalCanvas.worldCamera=originalCamera;originalCanvas.sortingOrder=21;originalCanvas.overrideSorting=true;
            var originalGroup=cameraObject.AddComponent<UnityEngine.CanvasGroup>();originalGroup.ignoreParentGroups=true;originalGroup.alpha=.4f;
            var originalLight=cameraObject.AddComponent<UnityEngine.Light>();originalLight.type=UnityEngine.LightType.Directional;originalLight.color=new UnityEngine.Color(.4f,.5f,.6f,1);originalLight.intensity=2;
            var particle=cameraObject.AddComponent<UnityEngine.ParticleSystem>();particle.source=System.Text.Json.JsonDocument.Parse("{\"module\":17}").RootElement.Clone();
            var particleRenderer=cameraObject.AddComponent<UnityEngine.ParticleSystemRenderer>();particleRenderer.source=particle.source;particleRenderer.maxParticleSize=.7f;
            var renderClone=UnityEngine.Object.Instantiate(cameraObject);
            var clonedCanvas=renderClone.GetComponent<UnityEngine.Canvas>();
            Check(clonedCanvas.renderMode==originalCanvas.renderMode && clonedCanvas.worldCamera==renderClone.GetComponent<UnityEngine.Camera>() && clonedCanvas.sortingOrder==21 && clonedCanvas.overrideSorting,"Canvas clone preserves presentation and remaps camera within hierarchy");
            Check(renderClone.GetComponent<UnityEngine.CanvasGroup>().ignoreParentGroups && renderClone.GetComponent<UnityEngine.CanvasGroup>().alpha==.4f,"CanvasGroup clone preserves inherited-alpha policy");
            Check(renderClone.GetComponent<UnityEngine.Light>().type==UnityEngine.LightType.Directional && renderClone.GetComponent<UnityEngine.Light>().color.Equals(originalLight.color) && renderClone.GetComponent<UnityEngine.Light>().intensity==2,"Light clone retains source globals inputs");
            Check(((System.Text.Json.JsonElement)renderClone.GetComponent<UnityEngine.ParticleSystem>().source).GetProperty("module").GetInt32()==17 && renderClone.GetComponent<UnityEngine.ParticleSystemRenderer>().maxParticleSize==.7f && ReferenceEquals(renderClone.GetComponent<UnityEngine.ParticleSystemRenderer>().source,particle.source),"Particle clones retain shared immutable source modules and renderer settings");
            GD.Print($"FIDELITY_CONTRACT_PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
