using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using UnityEngine;
using UnityEngine.Audio;
using Object = UnityEngine.Object;

namespace KatamariReroll.Data;

/// Imported mesh data: the side file plus its stream layout.
public sealed class MeshSource
{
    internal readonly record struct Stream(int Offset, int Count, int Width);
    public readonly string Path;
    internal readonly Stream? Position, Normal, UV, Color, Weights, Joints;
    internal readonly (int Offset, int Count)[] Submeshes;

    internal MeshSource(string path, JsonElement layout)
    {
        Path = path;
        var streams = layout.GetProperty("streams");
        Stream? Read(string name) => streams.TryGetProperty(name, out var s)
            ? new Stream(s.GetProperty("offset").GetInt32(), s.GetProperty("count").GetInt32(), s.GetProperty("width").GetInt32())
            : null;
        Position = Read("position");
        Normal = Read("normal");
        UV = Read("uv0");
        Color = Read("color");
        Weights = Read("weights");
        Joints = Read("joints");

        var subs = layout.GetProperty("submeshes");
        Submeshes = new (int, int)[subs.GetArrayLength()];
        var index = 0;
        foreach (var sub in subs.EnumerateArray())
            Submeshes[index++] = (sub.GetProperty("offset").GetInt32(), sub.GetProperty("count").GetInt32());
    }
}

public sealed partial class UnityLoader
{
    AudioClipLoader audioClips;
    Object CreateAsset(LoadContext context, long pathId, JsonElement record, string type, JsonElement d)
    {
        switch (type)
        {
            case "Texture2D":
                Godot.Texture2D atlas = null;
                preparingFonts?.Atlases.Remove(record, out atlas);
                return TextureLoader.Load(context.File, record, d, atlas);
            case "Cubemap":
                return TextureLoader.LoadCube(context.File,record,d);
            case "Sprite":
                return new Sprite();
            case "Material":
                return new Material(Shader.Find("Standard"));
            case "Shader":
                return Shader.Find(d.TryGetProperty("m_Name", out var shaderName) ? shaderName.GetString() : "");
            case "Mesh":
                return CreateMesh(context.File, record, d);
            case "Font":
                return new Font();
            case "AudioClip":
                return (audioClips ??= new AudioClipLoader(Store.Root)).Create(context.File, record, d);
            case "TextAsset":
            {
                var path = context.File.SidePath(record, out _);
                return new TextAsset(d.GetProperty("m_Name").GetString(), () => SideFiles.Read(path) ?? Array.Empty<byte>());
            }
            case "AnimationClip":
                return new AnimationClip
                {
                    source = Host.Render.NativeAnimator.ClipSource(context, pathId, d),
                    frameRate = FieldReader.F(d, "m_SampleRate"),
                    legacy = Flag(d, "m_Legacy"),
                    length = d.TryGetProperty("m_MuscleClip", out var muscle) ? FieldReader.F(muscle, "m_StopTime") - FieldReader.F(muscle, "m_StartTime") : 0f,
                    isLooping = d.TryGetProperty("m_MuscleClip", out var loopClip) && Flag(loopClip, "m_LoopTime"),
                };
            case "AnimatorController":
                return new RuntimeAnimatorController { source = d.Clone() };
            case "AnimatorOverrideController":
                return new AnimatorOverrideController { source = d.Clone() };
            case "Avatar":
                return new Avatar();
            case "AudioMixerController":
                return new AudioMixer();
            case "AudioMixerGroupController":
                return new AudioMixerGroup();
            case "AudioMixerSnapshotController":
                return new AudioMixerSnapshot();
            case "RenderTexture":
                return new RenderTexture(Int(d, "m_Width"), Int(d, "m_Height"), Int(d, "m_DepthFormat") > 0 ? 24 : 0)
                {
                    antiAliasing = Math.Max(1, Int(d, "m_AntiAliasing", 1)),
                    useMipMap = Flag(d, "m_MipMap"),
                    filterMode = d.TryGetProperty("m_TextureSettings", out var rtSettings) ? (FilterMode)Int(rtSettings, "m_FilterMode") : FilterMode.Bilinear,
                };
            case "PhysicMaterial":
                return new PhysicMaterial
                {
                    bounciness = FieldReader.F(d, "bounciness"),
                    dynamicFriction = FieldReader.F(d, "dynamicFriction"),
                    staticFriction = FieldReader.F(d, "staticFriction"),
                };
            case "AssetBundleManifest":
                return ManifestOf(d);
            case "MonoBehaviour":
            {
                var script = ScriptType(context, d.GetProperty("m_Script"));
                if (script == null || !typeof(ScriptableObject).IsAssignableFrom(script)) return null;
                return (Object)Activator.CreateInstance(script, true);
            }
            case "AssetBundle":
            case "MonoScript":
            case "PreloadData":
            case "LightProbes":
                return null;
        }
        if (reportedMissing.Add("asset:" + type)) Debug.LogWarning($"Unsupported asset type {type}; references resolve to null");
        return null;
    }

    void FinishAsset(LoadContext context, Object asset, JsonElement record, string type, JsonElement d)
    {
        switch (asset)
        {
            case AnimationClip clip:
                if(d.TryGetProperty("m_Events",out var eventArray))
                {
                    var events=new List<AnimationEvent>();
                    foreach(var evt in eventArray.EnumerateArray())
                        events.Add(new AnimationEvent {
                            time=FieldReader.F(evt,"time"),functionName=evt.GetProperty("functionName").GetString(),
                            stringParameter=evt.TryGetProperty("data",out var text)?text.GetString():"",
                            floatParameter=FieldReader.F(evt,"floatParameter"),intParameter=evt.TryGetProperty("intParameter",out var integer)?integer.GetInt32():0,
                            objectReferenceParameter=evt.TryGetProperty("objectReferenceParameter",out var reference)?Resolve(context,reference):null,
                            messageOptions=(SendMessageOptions)(evt.TryGetProperty("messageOptions",out var options)?options.GetInt32():0)
                        });
                    clip.events=events.ToArray();
                }
                if (d.TryGetProperty("m_ClipBindingConstant", out var binding) && binding.TryGetProperty("pptrCurveMapping", out var mapping))
                {
                    var refs = new List<Object>();
                    foreach (var reference in mapping.EnumerateArray()) refs.Add(Resolve(context, reference));
                    clip.objectReferences = refs.ToArray();
                }
                break;
            case RuntimeAnimatorController controller:
                if (d.TryGetProperty("m_AnimationClips", out var clips))
                {
                    var list = new List<AnimationClip>();
                    foreach (var clip in clips.EnumerateArray()) if (Resolve(context, clip) is AnimationClip animation) list.Add(animation);
                    controller.animationClips = list.ToArray();
                }
                break;
            case Sprite sprite:
                FillSprite(sprite, d, context);
                break;
            case Material material:
                FillMaterial(material, d, context);
                break;
            case Font font:
            {
                font.fontSize = (int)FieldReader.F(d, "m_FontSize");
                if (d.TryGetProperty("m_DefaultMaterial", out var fontMaterial)) font.material = Resolve(context, fontMaterial) as Material;
                var path = context.File.SidePath(record, out _);
                try { if (SideFiles.Read(path) is { } fontData) font.godotFont = Font.FontFile(fontData); }
                catch (Exception e) when (UnreadFiles.Unreadable(e))
                {
                    Debug.LogWarning($"Font {font.name} in {context.File.Name}: {e.Message}");
                    UnreadFiles.Add(font, path, unread => { if (SideFiles.Read(path) is { } late) ((Font)unread).FileCame(Font.FontFile(late)); });
                }
                if (d.TryGetProperty("m_FallbackFonts", out var fallbacks))
                {
                    var list = new List<Font>();
                    foreach (var reference in fallbacks.EnumerateArray()) if (Resolve(context, reference) is Font fallback) list.Add(fallback);
                    font.fallbackFonts = list.ToArray();
                }
                break;
            }
            case AudioMixer mixer:
                if (d.TryGetProperty("m_MasterGroup", out var master)) AddMixerGroups(mixer, Resolve(context, master) as AudioMixerGroup, "", context);
                break;
            case ScriptableObject scriptable:
                List<TMPro.TMP_FontAsset.GlyphInfo> glyphs = null;
                if (scriptable is TMPro.TMP_FontAsset) preparingFonts?.Glyphs.Remove(d, out glyphs);
                Fields.Fill(scriptable, d, context, glyphs);
                scriptable.InvokeAwake();
                break;
        }
    }

    void AddMixerGroups(AudioMixer mixer, AudioMixerGroup group, string parentPath, LoadContext context)
    {
        if (group == null) return;
        var path = parentPath.Length == 0 ? group.name : parentPath + "/" + group.name;
        mixer.AddGroup(path, group);
        var file = context.File;
        foreach (var pair in context.Objects)
        {
            if (!ReferenceEquals(pair.Value, group) || !file.Objects.TryGetValue(pair.Key, out var record)) continue;
            foreach (var child in SerializedFileData.Data(record).GetProperty("m_Children").EnumerateArray())
                AddMixerGroups(mixer, Resolve(context, child) as AudioMixerGroup, path, context);
            break;
        }
    }

    static AssetBundleManifest ManifestOf(JsonElement d)
    {
        var manifest = new AssetBundleManifest();
        var names = new Dictionary<int, string>();
        foreach (var pair in d.GetProperty("AssetBundleNames").EnumerateArray())
            names[pair[0].GetInt32()] = pair[1].GetString();
        var list = new List<string>();
        foreach (var pair in names) list.Add(pair.Value);
        manifest.bundles = list.ToArray();
        foreach (var info in d.GetProperty("AssetBundleInfos").EnumerateArray())
        {
            var deps = new List<string>();
            foreach (var dep in info[1].GetProperty("AssetBundleDependencies").EnumerateArray())
                if (names.TryGetValue(dep.GetInt32(), out var depName)) deps.Add(depName);
            if (names.TryGetValue(info[0].GetInt32(), out var name)) manifest.dependencies[name] = deps.ToArray();
        }
        return manifest;
    }

    Mesh CreateMesh(SerializedFileData file, JsonElement record, JsonElement d)
    {
        var mesh = new Mesh();
        if (d.TryGetProperty("m_LocalAABB", out var aabb))
            mesh.bounds = new Bounds(FieldReader.V3(aabb.GetProperty("m_Center")), FieldReader.V3(aabb.GetProperty("m_Extent")) * 2f);
        if (d.TryGetProperty("m_SubMeshes", out var submeshes)) mesh.subMeshCount = Math.Max(1, submeshes.GetArrayLength());
        var path = file.SidePath(record, out var side);
        if (path != null)
        {
            mesh.source = Host.UsMode.MeshOverrides.Replace(file, record, mesh, path, side) ?? new MeshSource(path, side);
            mesh.loadArrays = MeshArrays.Load;
            if (side.TryGetProperty("bindposes", out var poses) && poses.GetArrayLength() > 0)
            {
                var list = new Matrix4x4[poses.GetArrayLength()];
                var i = 0;
                foreach (var pose in poses.EnumerateArray())
                {
                    var m = new Matrix4x4();
                    var k = 0;
                    foreach (var v in pose.EnumerateArray()) m[k++] = v.GetSingle();
                    list[i++] = m;
                }
                mesh.bindposes = list;
            }
        }
        return mesh;
    }

    void FillSprite(Sprite sprite, JsonElement d, LoadContext context)
    {
        var rect = FieldReader.R(d.GetProperty("m_Rect"));
        var pivot = FieldReader.V2(d.GetProperty("m_Pivot"));
        Texture2D texture = null;
        var textureRect = rect;
        if (d.TryGetProperty("m_RD", out var rd))
        {
            texture = Resolve(context, rd.GetProperty("texture")) as Texture2D;
            if (rd.TryGetProperty("textureRect", out var tr)) textureRect = FieldReader.R(tr);
            if (rd.TryGetProperty("textureRectOffset", out var offset)) sprite.textureRectOffset = FieldReader.V2(offset);
        }
        sprite.texture = texture;
        sprite.rect = rect;
        sprite.textureRect = textureRect;
        sprite.pivot = new Vector2(pivot.x * rect.width, pivot.y * rect.height);
        sprite.pixelsPerUnit = FieldReader.F(d, "m_PixelsToUnits");
        sprite.border = FieldReader.V4(d.GetProperty("m_Border"));
    }

    void FillMaterial(Material material, JsonElement d, LoadContext context)
    {
        if (d.TryGetProperty("m_Shader", out var shaderRef) && Resolve(context, shaderRef) is Shader shader) material.shader = shader;
        material.renderQueue = Int(d, "m_CustomRenderQueue", -1);
        if (d.TryGetProperty("m_ShaderKeywords", out var keywords) && keywords.ValueKind == JsonValueKind.String)
            foreach (var k in keywords.GetString().Split(' ', StringSplitOptions.RemoveEmptyEntries)) material.EnableKeyword(k);
        if (d.TryGetProperty("stringTagMap", out var tagMap))
            foreach (var pair in tagMap.EnumerateArray()) material.SetOverrideTag(pair[0].GetString(), pair[1].GetString());
        if (!d.TryGetProperty("m_SavedProperties", out var saved)) return;
        foreach (var pair in saved.GetProperty("m_TexEnvs").EnumerateArray())
        {
            var name = pair[0].GetString();
            var env = pair[1];
            material.SetTexture(name, Resolve(context, env.GetProperty("m_Texture")) as Texture);
            material.SetTextureScale(name, FieldReader.V2(env.GetProperty("m_Scale")));
            material.SetTextureOffset(name, FieldReader.V2(env.GetProperty("m_Offset")));
        }
        foreach (var pair in saved.GetProperty("m_Floats").EnumerateArray()) material.SetFloat(pair[0].GetString(), FieldReader.Float(pair[1]));
        foreach (var pair in saved.GetProperty("m_Colors").EnumerateArray()) material.SetColor(pair[0].GetString(), FieldReader.C(pair[1]));
    }
}
