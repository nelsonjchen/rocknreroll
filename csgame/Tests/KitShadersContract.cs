using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Host.Render;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The program and the published values behind each of Unity's shader names, against recorded results (Tests/Baseline.cs).
/// "program 7" is the seventh program made: names with the same number share one, so a change that makes more programs shows.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/kit_shaders_contract.tscn
/// REROLL's own shadow (-- --reroll-shadow) changes programs. It has its own scene and recorded results, one line for each name;
/// the reduced effects of a Quest gave the same ones.
public partial class KitShadersContract : Node
{
    static readonly string[] Names =
    {
        "Standard", "Standard (Specular setup)", "Standard-DoubleSided", "CustomParticleAdd", "CustomParticle", "CustomOuji", "CustomOujiGet", "CustomOujiTransparent",
        "CustomStandard", "CustomStandardGet", "CustomStandardGetTransparent", "CustomStandardTransparent", "CustomStandardAdd", "CustomStandardEmission", "CustomStandardSimple",
        "CustomStandardSimpleCutout", "CustomStandardSimpleWithTransparent", "CustomStandardNoShadow", "CustomStandardCutout", "CustomBackGround", "CustomBackGround2",
        "CustomBackGroundHole", "CustomBackGroundSimple", "CustomCloud", "CustomLight", "CustomTutorial", "CustomKatamariMono", "CustomUI", "KatamariBall", "KatamariBallTransparent",
        "KatamariShadow", "KatamariMark", "MonoHole", "NiceCollectionMono", "NiceCollectionMono2", "NiceCollectionMonoTransparent", "NiceCollectionMonoTransparentAdd", "JungleInside",
        "Stencil/WriteStencil", "Stencil/WriteStencilJungle", "Unlit/Texture", "Unlit/Color", "Unlit/Transparent", "Unlit/Transparent Cutout", "UI/Default", "UI/ParticlesAdditive", "Sprites/Default",
        "Particles/Additive", "Particles/Additive (Soft)", "Particles/Alpha Blended Premultiply", "Particles/Alpha Blended", "Mobile/Particles/Additive2", "Mobile/Particles/Additive",
        "Mobile/Diffuse", "Legacy Shaders/VertexLit", "Particles/Standard Surface", "Skybox/Procedural", "UI/Custom/Default", "UI/Unlit/Transparent", "Hidden/Internal-Colored", "Legacy Shaders/Diffuse", "Legacy Shaders/Transparent/Diffuse", "Standalone/Default-Line", "a name the port does not know",
    };

    static readonly string way = LaunchArgs.Get().Contains("--reroll-shadow") ? "_reroll_shadow" : "";
    readonly Baseline baseline = new("kit_shaders" + way);
    readonly Dictionary<string, List<string>> together = new();
    readonly Dictionary<Shader, int> programs = new();
    readonly Dictionary<Texture2D, string> pictures = new();
    U.Texture2D plain, second;

    public override void _Ready()
    {
        int code = 1;
        try
        {
            plain = Picture("plain"); second = Picture("second");
            pictures[U.Texture2D.whiteTexture.godotTexture] = "white";
            Lights(false);
            foreach (string name in Names) Meshes(name);
            Lights(true);
            foreach (string name in Names) Lit(name);
            Holes();
            foreach (string name in Names) Particles(name);
            Copies();
            WrittenPrograms();
            Row("programs made", programs.Count.ToString());
            foreach (var (name, rows) in together) baseline.Exact(name, $"{rows.Count} results {Baseline.Hash(string.Join('\n', rows))}");
            code = baseline.Finish();
        }
        catch (Exception e) { GD.PrintErr("kit_shaders: FAIL " + e); }
        GetTree().Quit(code);
    }

    void Row(string key, string value)
    {
        if (way == "") { baseline.Exact(key, value); return; }
        string name = key.Split(" | ")[0];
        if (!together.TryGetValue(name, out var rows)) together[name] = rows = new();
        rows.Add(key + ": " + value);
        baseline.Detail(rows[^1]);
    }

    U.Texture2D Picture(string name, U.FilterMode filter = U.FilterMode.Bilinear, U.TextureWrapMode wrap = U.TextureWrapMode.Repeat, float bias = 0)
    {
        var picture = new U.Texture2D(4, 4) { name = name, filterMode = filter, wrapMode = wrap, mipMapBias = bias };
        picture.Apply();
        if (picture.godotTexture != null) pictures[picture.godotTexture] = name;
        return picture;
    }

    static void Lights(bool lit)
    {
        U.RenderSettings.ambientLight = new U.Color(.3f, .4f, .5f, 1); U.RenderSettings.ambientIntensity = .8f;
        if (!lit) return;
        U.Shader.SetGlobalVector("g_dirLightColor", new U.Vector4(.9f, .8f, .7f, 1)); U.Shader.SetGlobalVector("g_dirLightPosition", new U.Vector4(.1f, .9f, .2f, 0));
        U.Shader.SetGlobalVector("g_uniLightPosition", new U.Vector4(.5f, .5f, .1f, 0)); U.Shader.SetGlobalVector("_LightColor0", new U.Vector4(.6f, .5f, .4f, 1));
        U.Shader.SetGlobalVector("_WorldSpaceLightPos0", new U.Vector4(.3f, .7f, .4f, 0));
    }

    U.Material Make(string name)
    {
        var material = new U.Material(U.Shader.Find(name)) { mainTexture = plain };
        material.SetColor("_Color", new U.Color(.8f, .6f, .4f, .5f));
        return material;
    }

    string Program(Shader shader)
    {
        if (shader == null) return "no program";
        if (!programs.TryGetValue(shader, out int number)) { programs[shader] = number = programs.Count + 1; baseline.Detail($"==== program {number} {Baseline.Hash(shader.Code)}\n{shader.Code}"); }
        return $"program {number} {Baseline.Hash(shader.Code)}";
    }

    string Value(Variant value)
    {
        if (value.VariantType != Variant.Type.Object) return value.VariantType == Variant.Type.Nil ? "unset" : GD.VarToStr(value);
        return value.AsGodotObject() is Texture2D picture ? pictures.TryGetValue(picture, out var known) ? known : $"picture {picture.GetWidth()}x{picture.GetHeight()}" : "object";
    }

    void Record(string key, Material made)
    {
        if (made is not ShaderMaterial material) { Row(key, made?.GetType().Name ?? "nothing"); return; }
        var values = Regex.Matches(material.Shader?.Code ?? "", @"^\s*uniform\s+(?:\w+\s+)?\w+\s+(\w+)\s*(?:\[\d+\])?\s*[:;=]", RegexOptions.Multiline).Select(m => m.Groups[1].Value).Distinct()
            .Select(uniform => $"{uniform}={Value(material.GetShaderParameter(uniform))}").ToArray();
        string state = string.Join("; ", values);
        baseline.Detail($"{key}: {state}");
        Row(key, $"{Program(material.Shader)}, order {material.RenderPriority}, blended {MaterialBridge.Blended(material)}, {values.Length} values {Baseline.Hash(state)}");
    }

    void Meshes(string name)
    {
        void Case(string what, Action<U.Material> set = null)
        {
            var source = Make(name);
            set?.Invoke(source);
            Record($"{name} | {what}", MaterialBridge.Material(source));
        }
        Case("as it is");
        foreach (string word in new[] { "_ALPHATEST_ON", "_ALPHABLEND_ON", "_ALPHAPREMULTIPLY_ON", "_EMISSION", "_SPECGLOSSMAP", "_METALLICGLOSSMAP", "_NORMALMAP", "_SPECULARHIGHLIGHTS_OFF", "_GLOSSYREFLECTIONS_OFF" })
            Case(word, m => m.EnableKeyword(word));
        Case("tested and blended", m => { m.EnableKeyword("_ALPHATEST_ON"); m.EnableKeyword("_ALPHABLEND_ON"); });
        foreach (var filter in Enum.GetValues<U.FilterMode>())
            foreach (var wrap in Enum.GetValues<U.TextureWrapMode>())
                Case($"{filter} {wrap}", m => m.mainTexture = Picture("sampled", filter, wrap));
        Case("sharper", m => m.mainTexture = Picture("sharper", bias: -1.5f));
        Case("no picture", m => m.mainTexture = null);
        Case("render texture", m => m.mainTexture = new U.RenderTexture(8, 8, 0));
        foreach (var (from, to) in new[] { (1f, 0f), (5f, 10f), (1f, 10f), (1f, 1f), (5f, 1f) }) Case($"blend {from} {to}", m => { m.SetFloat("_SrcBlend", from); m.SetFloat("_DstBlend", to); });
        foreach (float cull in new[] { 0f, 1, 2 }) Case($"cull {cull}", m => m.SetFloat("_Cull", cull));
        foreach (float depth in new[] { 0f, 1 }) Case($"depth write {depth}", m => m.SetFloat("_ZWrite", depth));
        foreach (int queue in new[] { 1000, 2000, 2100, 2450, 2999, 3000, 3001, 3100 }) Case($"queue {queue}", m => m.renderQueue = queue);
        Case("numbers", m =>
        {
            m.SetFloat("_Cutoff", .33f); m.SetFloat("_AlphaRatio", .25f); m.SetFloat("_Metallic", .7f); m.SetFloat("_Glossiness", .2f); m.SetFloat("_GlossMapScale", .6f); m.SetFloat("_BumpScale", .5f);
            m.SetColor("_SpecColor", new U.Color(.1f, .2f, .3f, 1)); m.SetColor("_EmissionColor", new U.Color(1, 2, 3, 1)); m.SetColor("_TintColor", new U.Color(.4f, .3f, .2f, .1f)); m.SetFloat("_InvFade", 2);
            m.mainTextureScale = new U.Vector2(2, 3); m.mainTextureOffset = new U.Vector2(.25f, .5f); m.EnableKeyword("_EMISSION");
        });
        Case("more pictures", m =>
        {
            m.EnableKeyword("_EMISSION"); m.EnableKeyword("_SPECGLOSSMAP"); m.EnableKeyword("_METALLICGLOSSMAP"); m.EnableKeyword("_NORMALMAP");
            foreach (string map in new[] { "_EmissionMap", "_SpecGlossMap", "_MetallicGlossMap", "_BumpMap", "_OcclusionMap" }) m.SetTexture(map, second);
            m.SetColor("_EmissionColor", U.Color.white);
        });
        Record($"{name} | on a particle sheet", MaterialBridge.Material(Make(name), new U.MaterialPropertyBlock(), particleSheet: true));
        Row($"{name} | prepared", Program(MaterialBridge.PipelineShader(Make(name), name, plain)));
        Row($"{name} | prepared for the hole", Program(MaterialBridge.PipelineShader(Make(name), name, plain, hole: true)));
        Row($"{name} | rejects the hole", string.Join(' ', new[] { -1f, 0, 1, 4, 5, 7 }.Select(mask => { var m = Make(name); if (mask >= 0) m.SetFloat("_StencilMask", mask); return PinHoleBridge.RejectsMask(m) ? 1 : 0; })));
    }

    void Lit(string name)
    {
        Record($"{name} | lit", MaterialBridge.Material(Make(name)));
        // The same material changed and drawn again, and one renderer's own values.
        var source = Make(name);
        var first = MaterialBridge.Material(source);
        source.SetColor("_Color", U.Color.red); source.mainTexture = second;
        var again = MaterialBridge.Material(source);
        baseline.Check(ReferenceEquals(first, again), $"{name}: a changed material keeps its native one");
        Record($"{name} | changed", again);
        var block = new U.MaterialPropertyBlock();
        block.SetColor("_Color", new U.Color(.1f, .2f, .3f, .4f)); block.SetTexture("_MainTex", second); block.SetVector("_MainTex_ST", new U.Vector4(2, 2, .5f, .1f));
        block.SetFloat("_Cutoff", .9f); block.SetFloat("_AlphaRatio", .6f); block.SetColor("_EmissionColor", U.Color.blue);
        var own = (ShaderMaterial)MaterialBridge.Material(source, block);
        Record($"{name} | own values", own);
        block.SetVector("_Color", new U.Vector4(.4f, .3f, .2f, .1f));
        baseline.Check(ReferenceEquals(own, MaterialBridge.Material(source, block, own)), $"{name}: a renderer keeps its native material");
        Record($"{name} | own values changed", own);
        var lamp = new U.GameObject("lamp").AddComponent<U.Light>();
        lamp.color = new U.Color(1, .9f, .5f, 1); lamp.intensity = 1.3f; lamp.transform.rotation = U.Quaternion.Euler(50, 30, 0);
        Record($"{name} | a light of the scene", MaterialBridge.Material(Make(name), new U.MaterialPropertyBlock(), null, lamp));
        Record($"{name} | a light and a probe", MaterialBridge.Material(Make(name), new U.MaterialPropertyBlock(), null, lamp, StandardProbe.Directional(new U.Vector3(.6f, .8f, 0), new Color(.5f, .4f, .3f))));
        U.Object.DestroyImmediate(lamp.gameObject);
        Record($"{name} | warm", MaterialBridge.CreateWarmMaterial(Make(name), name, second));
    }

    void Holes()
    {
        var open = typeof(PinHoleBridge).GetMethod("SetActive", BindingFlags.Static | BindingFlags.NonPublic) ?? throw new Exception("no PinHoleBridge.SetActive");
        foreach (string name in Names)
        {
            var source = Make(name);
            MaterialBridge.Material(source);
            open.Invoke(null, new object[] { true });
            Record($"{name} | while a hole is open", MaterialBridge.Material(source));
            open.Invoke(null, new object[] { false });
            Record($"{name} | after the hole", MaterialBridge.Material(source));
        }
    }

    void Particles(string name)
    {
        const BindingFlags hidden = BindingFlags.Static | BindingFlags.NonPublic;
        var particles = typeof(ParticleBridge).GetMethod("ShaderFor", hidden) ?? throw new Exception("no ParticleBridge.ShaderFor");
        var trails = typeof(ParticleTrails).GetMethod("ShaderFor", hidden) ?? throw new Exception("no ParticleTrails.ShaderFor");
        var ribbons = typeof(TrailBridge).GetMethod("ShaderFor", hidden) ?? throw new Exception("no TrailBridge.ShaderFor");
        var source = Make(name);
        foreach (var (what, picture) in new[] { ("bilinear repeat", plain), ("point clamp", Picture("a", U.FilterMode.Point, U.TextureWrapMode.Clamp)), ("trilinear mirror", Picture("b", U.FilterMode.Trilinear, U.TextureWrapMode.Mirror)), ("no picture", null) })
        {
            Row($"{name} | particles, {what}", Program((Shader)particles.Invoke(null, new object[] { source, picture, false })) + ", shown " + Program((Shader)particles.Invoke(null, new object[] { source, picture, true })));
            Row($"{name} | particle trails, {what}", Program((Shader)trails.Invoke(null, new object[] { source, picture })));
        }
        Row($"{name} | trail", Program((Shader)ribbons.Invoke(null, new object[] { source })));
    }

    /// new Material(material) takes the native material along.
    void Copies()
    {
        foreach (string name in Names)
        {
            var source = Make(name);
            var native = (ShaderMaterial)MaterialBridge.Material(source);
            native.SetMeta("kit", 1);
            var copy = new U.Material(source);
            Row($"{name} | copy", $"own {!ReferenceEquals(copy.godotMaterial, native)}, same program {(copy.godotMaterial as ShaderMaterial)?.Shader == native.Shader}, notes {copy.godotMaterial?.HasMeta("kit")}");
            Record($"{name} | copy, before it is drawn", copy.godotMaterial);
            Record($"{name} | copy, drawn", MaterialBridge.Material(copy));
        }
    }

    /// Every program that a class of the renderer keeps ready, whatever class that is.
    void WrittenPrograms()
    {
        var found = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var type in typeof(MaterialBridge).Assembly.GetTypes().Where(t => (t.Namespace ?? "") is var home && (home.StartsWith("KatamariReroll.Host", StringComparison.Ordinal) || home.StartsWith("Gangway", StringComparison.Ordinal)) && !t.ContainsGenericParameters && !t.Name.EndsWith("Contract", StringComparison.Ordinal)))
            foreach (var field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (field.FieldType != typeof(string) && field.FieldType != typeof(Shader) && field.FieldType != typeof(ShaderMaterial)) continue;
                string code = field.GetValue(null) switch { string text => text, Shader shader => shader.Code, ShaderMaterial material => material.Shader?.Code, _ => null };
                if (code == null || !code.Contains("shader_type") && !code.Contains("void fragment") && !code.Contains("void vertex")) continue;
                found[Baseline.Hash(code)] = $"{type.Name}.{field.Name}";
            }
        foreach (var (hash, where) in found) { Row("written program " + hash, "kept"); baseline.Detail($"written program {hash}: {where}"); }
    }
}
