// SPDX-License-Identifier: MIT AND LicenseRef-ACES
// Parts follow Unity's Post Processing v1 (MIT) and the Academy's ACES (LicenseRef-ACES): THIRD-PARTY-NOTICES.md.
using System;
using Godot;
using U=UnityEngine;
using PP=UnityEngine.PostProcessing;
namespace KatamariReroll.Host.Render;

// Camera-local Post Processing Stack v1 classic vignette and color grading, in the uber
// shader's order (vignette, then post exposure and the graded LUT). The source profile and
// recovered game scripts retain authority over settings and enablement. Grading covers what
// REROLL's profiles use: post exposure, ACEScc contrast, saturation, no tonemapper, neutral
// wheels and identity curves (the Home Planet camera: exposure -0.2, contrast 1.1); profiles
// asking for more keep the ungraded image and say so once.
sealed class CameraEffects : IDisposable
{
    ShaderMaterial material;
    Shader materialShader;
    BackBufferCopy targetCopy;
    static readonly StringName settingsName=new("vignette_settings"),centerName=new("vignette_center"),colorName=new("vignette_color"),aspectName=new("view_aspect"),linearName=new("linear_canvas"),
        vignetteOnName=new("vignette_on"),gradingOnName=new("grading_on"),exposureName=new("grading_exposure"),contrastName=new("grading_contrast"),saturationName=new("grading_saturation");
    const string classicBody="""
uniform vec4 vignette_settings;
uniform vec2 vignette_center;
uniform vec3 vignette_color;
uniform float view_aspect=1.0;
uniform bool linear_canvas=false;
uniform bool vignette_on=true;
uniform bool grading_on=false;
uniform float grading_exposure=1.0;
uniform float grading_contrast=1.0;
uniform float grading_saturation=1.0;
#ifdef RETAIN_TARGET
uniform sampler2D prior_target : hint_screen_texture, repeat_disable, filter_nearest;
#endif
vec3 to_linear(vec3 c) {
    return mix(pow((c+vec3(0.055))/1.055,vec3(2.4)),c/12.92,step(c,vec3(0.04045)));
}
vec3 to_srgb(vec3 c) {
    return mix(1.055*pow(c,vec3(1.0/2.4))-vec3(0.055),c*12.92,step(c,vec3(0.0031308)));
}
// ACES helpers as Post Processing v1 (ColorGrading.cginc) uses them.
const mat3 SRGB_TO_AP0 = mat3(vec3(0.4397010, 0.0897923, 0.0175440), vec3(0.3829780, 0.8134230, 0.1115440), vec3(0.1773350, 0.0967616, 0.8707040));
const mat3 AP0_TO_AP1 = mat3(vec3(1.4514393161, -0.0765537734, 0.0083161484), vec3(-0.2365107469, 1.1762296998, -0.0060324498), vec3(-0.2149285693, -0.0996759264, 0.9977163014));
const float ACESCC_MIDGRAY = 0.4135884;
float aces_to_acescc(float x) {
    x = clamp(x, 0.0, 65504.0);
    if (x < 0.00003051757) return (log2(0.00001525878 + x * 0.5) + 9.72) / 17.52;
    return (log2(x) + 9.72) / 17.52;
}
float acescc_to_aces(float x) {
    if (x < -0.3013698630) return (exp2(x * 17.52 - 9.72) - 0.00001525878) * 2.0;
    if (x < (log2(65504.0) + 9.72) / 17.52) return exp2(x * 17.52 - 9.72);
    return 65504.0;
}
vec3 grade(vec3 linear_rgb) {
    vec3 aces = SRGB_TO_AP0 * (linear_rgb * grading_exposure);
    vec3 cc = vec3(aces_to_acescc(aces.r), aces_to_acescc(aces.g), aces_to_acescc(aces.b));
    cc = (cc - ACESCC_MIDGRAY) * grading_contrast + ACESCC_MIDGRAY;
    aces = vec3(acescc_to_aces(cc.r), acescc_to_aces(cc.g), acescc_to_aces(cc.b));
    vec3 cg = AP0_TO_AP1 * aces;
    float luma = dot(cg, vec3(0.2722287, 0.6740818, 0.0536895));
    cg = luma + grading_saturation * (cg - luma);
    return inverse(SRGB_TO_AP0) * (inverse(AP0_TO_AP1) * cg);
}
void fragment() {
    vec4 layer=texture(TEXTURE,UV);
#ifdef RETAIN_TARGET
    // A depth-only camera's source includes the colour already in its target.
    layer+=textureLod(prior_target,SCREEN_UV,0.0)*(1.0-layer.a);
#endif
    vec3 scene=layer.rgb;
#if LAYERED
    // A transparent 3D image is premultiplied. Grade straight colour, then
    // restore coverage so a later camera leaves the render target beneath it.
    if(layer.a>0.0) scene/=layer.a;
#endif
    if(!linear_canvas) scene=to_linear(scene);
    if(vignette_on) {
        vec2 p=abs(UV-vignette_center)*vignette_settings.x;
        p.x*=mix(1.0,view_aspect,vignette_settings.w);
        vec2 q=pow(p,vec2(vignette_settings.z));
        float v=pow(max(1.0-dot(q,q),0.0),vignette_settings.y);
        scene*=mix(vignette_color,vec3(1.0),v);
    }
    if(grading_on) scene=grade(scene);
    vec3 rgb=clamp(scene,vec3(0.0),vec3(1.0));
    if(!linear_canvas) rgb=to_srgb(rgb);
#if LAYERED
    // Keep the RGB of additive fragments even where they contribute no alpha.
    if(layer.a>0.0) COLOR=vec4(rgb*layer.a,layer.a);
    else COLOR=vec4(any(greaterThan(layer.rgb,vec3(0.0))) ? rgb : vec3(0.0),0.0);
#else
    COLOR=vec4(rgb,1.0);
#endif
}
""";
    static readonly Shader classic=new(){Code="shader_type canvas_item;\nrender_mode unshaded, blend_disabled;\n#define LAYERED 0\n"+classicBody};
    static readonly Shader classicLayer=new(){Code="shader_type canvas_item;\nrender_mode unshaded, blend_premul_alpha;\n#define LAYERED 1\n"+classicBody};
    static readonly Shader classicRetainedTarget=new(){Code="shader_type canvas_item;\nrender_mode unshaded, blend_disabled;\n#define LAYERED 1\n#define RETAIN_TARGET\n"+classicBody};

    readonly FeedbackPass feedback=new();

    /// The first camera that applies an image effect used to compile its shader
    /// variant and canvas pipeline, and JIT this code, inside its frame (the
    /// ending's GameMain mount: 8-16 ms of flush.cam.effects on Metal). Once, at
    /// startup, each effect shader draws into a tiny hidden SubViewport (LDR and
    /// HDR 2D, transparent, as the camera outputs and their targets are) and the
    /// effect code is compiled. Nothing on screen changes.
    internal static void Prewarm(Node parent)
    {
        if(System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeCompiled)
            // With the PostProcessing settings it reads and the node it may add.
            foreach(var type in new[]{typeof(CameraEffects),typeof(FeedbackPass),typeof(PP.PostProcessingBehaviour),typeof(PP.PostProcessingProfile),
                typeof(PP.PostProcessingModel),typeof(PP.VignetteModel),typeof(PP.ColorGradingModel),typeof(BackBufferCopy)})
                foreach(var method in type.GetMethods(System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.DeclaredOnly))
                    if(!method.IsAbstract && !method.ContainsGenericParameters)
                        System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(method.MethodHandle);
        foreach(var constructor in typeof(BackBufferCopy).GetConstructors())
            System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(constructor.MethodHandle);
        foreach(bool hdr in new[]{false,true})
        {
            // UpdateMode.Once draws a single frame and then stays idle.
            var viewport=new SubViewport{Name="CameraEffectsWarm",Size=new Vector2I(2,2),TransparentBg=true,Disable3D=true,UseHdr2D=hdr,RenderTargetUpdateMode=SubViewport.UpdateMode.Once};
            foreach(var shader in new[]{classic,classicLayer,classicRetainedTarget,FeedbackPass.EffectShader})
                viewport.AddChild(new ColorRect{Size=new Vector2(2,2),Material=new ShaderMaterial{Shader=shader},MouseFilter=Control.MouseFilterEnum.Ignore});
            // The retained-target path's node and setters (their static
            // constructors and binding calls JIT on first use, not on PrepareMethod).
            var last=viewport.GetChild<ColorRect>(viewport.GetChildCount()-1);
            last.AddChild(new BackBufferCopy{CopyMode=BackBufferCopy.CopyModeEnum.Viewport,ShowBehindParent=true});
            viewport.RenderTargetClearMode=SubViewport.ClearMode.Always;
            parent.AddChild(viewport);
        }
    }
    /// The image keeps history between frames (the size-up feedback trail).
    internal bool KeepsHistory=>feedback.Active;
    static readonly System.Collections.Generic.HashSet<PP.PostProcessingProfile> unsupportedGrading=new();

    static bool Rgb(U.Color c,float v)=>c.r==v && c.g==v && c.b==v;
    // The grading this shader reproduces; anything else in the profile is reported once.
    static bool Grading(PP.PostProcessingProfile profile,out PP.ColorGradingModel.Settings settings)
    {
        settings=default;
        var model=profile?.colorGrading;
        if(model==null || !model.enabled) return false;
        settings=model.settings;
        var s=settings;
        bool supported=s.tonemapping.tonemapper==PP.ColorGradingModel.Tonemapper.None && s.basic.temperature==0 && s.basic.tint==0 && s.basic.hueShift==0
            && s.channelMixer.red==new U.Vector3(1,0,0) && s.channelMixer.green==new U.Vector3(0,1,0) && s.channelMixer.blue==new U.Vector3(0,0,1)
            // Wheels are neutral at RGB 1 (log) or 0 (linear); their alpha is not a color component.
            && (s.colorWheels.mode==PP.ColorGradingModel.ColorWheelMode.Log ? Rgb(s.colorWheels.log.slope,1) && Rgb(s.colorWheels.log.power,1) && Rgb(s.colorWheels.log.offset,1)
                : Rgb(s.colorWheels.linear.lift,0) && Rgb(s.colorWheels.linear.gamma,0) && Rgb(s.colorWheels.linear.gain,0));
        if(!supported && unsupportedGrading.Add(profile)) GD.PushWarning($"Color grading on profile {profile.name} uses settings beyond exposure, contrast and saturation; drawn ungraded.");
        return supported;
    }

    /// Whether Update could set the output's material for this camera: it has an
    /// image effect component, or the feedback pass is still running.
    /// A camera seen without either component is not asked again until its
    /// object's component list changes (GameObject.componentsVersion).
    internal bool MayUse(U.Camera camera)
    {
        if(feedback.Active) return true;
        var go=camera.gameObject;
        if(ReferenceEquals(plainObject,go) && plainVersion==go.componentsVersion) return false;
        bool has=camera.GetComponent<FeedbackEffect>()!=null || camera.GetComponent<PP.PostProcessingBehaviour>()!=null;
        if(has) plainObject=null; else { plainObject=go; plainVersion=go.componentsVersion; }
        return has;
    }
    U.GameObject plainObject; int plainVersion;
    /// The camera's feedback effect runs this frame (it reads the on-screen cameras' images).
    internal static bool FeedbackOn(U.Camera camera)=>camera.GetComponent<FeedbackEffect>() is { } effect && effect.isActiveAndEnabled;
    /// Update would apply the vignette or grading shader to this camera's image
    /// (ViewMerge keeps such a camera's 3D pass).
    internal static bool Processes(U.Camera camera)
    {
        var component=camera.GetComponent<PP.PostProcessingBehaviour>();
        if(!camera.isActiveAndEnabled || component==null || !component.isActiveAndEnabled) return false;
        var vignette=component.profile?.vignette;
        if(vignette!=null && vignette.enabled && vignette.settings.mode==PP.VignetteModel.Mode.Classic) return true;
        var model=component.profile?.colorGrading;
        return model!=null && model.enabled;
    }
    internal void Update(U.Camera camera,TextureRect output,bool linearCanvas,System.Collections.Generic.IReadOnlyList<(Texture2D Image,Material Material)> underlays=null,bool layeredTarget=false,bool retainsTarget=false)
    {
        long mark=U.FrameProfile.Enabled?U.FrameProfile.Now:0;
        feedback.Update(camera.isActiveAndEnabled?camera.GetComponent<FeedbackEffect>():null,output,linearCanvas,underlays);
        if(mark!=0){U.FrameProfile.Section("effects.feedback",mark);mark=U.FrameProfile.Now;}
        if(feedback.Active) { HideTargetCopy(); return; }
        var component=camera.GetComponent<PP.PostProcessingBehaviour>();
        bool active=camera.isActiveAndEnabled && component!=null && component.isActiveAndEnabled;
        var vignette=active?component.profile?.vignette:null;
        bool vignetteOn=vignette!=null && vignette.enabled && vignette.settings.mode==PP.VignetteModel.Mode.Classic;
        PP.ColorGradingModel.Settings grading=default;
        bool gradingOn=active && Grading(component.profile,out grading);
        if(!vignetteOn && !gradingOn)
        {
            HideTargetCopy();
            if(ReferenceEquals(output.Material,material))output.Material=null;
            return;
        }
        if(retainsTarget)
        {
            if(targetCopy==null)
            {
                // Capture this camera's input immediately before its own draw.
                targetCopy=new BackBufferCopy { CopyMode=BackBufferCopy.CopyModeEnum.Viewport, ShowBehindParent=true };
                output.AddChild(targetCopy);
            }
            else if(!targetCopy.Visible) targetCopy.Show();
        }
        else HideTargetCopy();
        var shader=retainsTarget?classicRetainedTarget:layeredTarget?classicLayer:classic;
        if(mark!=0){U.FrameProfile.Section("effects.select",mark);mark=U.FrameProfile.Now;}
        if(material==null) material=new ShaderMaterial{Shader=shader};
        else if(materialShader!=shader) material.Shader=shader;
        materialShader=shader;
        output.Material=material;
        if(mark!=0){U.FrameProfile.Section("effects.material",mark);mark=U.FrameProfile.Now;}
        material.SetShaderParameter(vignetteOnName,vignetteOn);
        if(vignetteOn)
        {
            var settings=vignette.settings;
            // VignetteComponent.Prepare uploads (I*3,S*5,(1-R)*6+R,rounded).
            material.SetShaderParameter(settingsName,new Vector4(settings.intensity*3,settings.smoothness*5,(1-settings.roundness)*6+settings.roundness,settings.rounded?1:0));
            material.SetShaderParameter(centerName,new Vector2(settings.center.x,1-settings.center.y));
            material.SetShaderParameter(colorName,new Vector3(settings.color.r,settings.color.g,settings.color.b));
            material.SetShaderParameter(aspectName,camera.pixelWidth/(float)Math.Max(1,camera.pixelHeight));
        }
        material.SetShaderParameter(gradingOnName,gradingOn);
        if(gradingOn)
        {
            // ColorGradingComponent: exposure 2^postExposure in the uber shader; contrast and saturation in the LUT.
            material.SetShaderParameter(exposureName,MathF.Pow(2,grading.basic.postExposure));
            material.SetShaderParameter(contrastName,grading.basic.contrast);
            material.SetShaderParameter(saturationName,grading.basic.saturation);
        }
        material.SetShaderParameter(linearName,linearCanvas);
        if(mark!=0)U.FrameProfile.Section("effects.parameters",mark);
    }
    internal void HideTargetCopy()
    {
        if(targetCopy?.Visible==true) targetCopy.Hide();
    }
    public void Dispose(){material?.Dispose();feedback.Dispose();}
}
