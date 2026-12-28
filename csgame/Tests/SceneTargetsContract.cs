using System;
using System.Collections;
using System.Reflection;
using Godot;
using KatamariReroll.Host.Render;
using MyGame;
using U = UnityEngine;
using UI = UnityEngine.UI;

namespace KatamariReroll.Tests;

/// Headless, no game data: REROLL's own scripts give back the render targets they made when their scene
/// closes. Each needs its OnDestroy in csgame/patches/recovered.patch; without it everything still builds.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/scene_targets_contract.tscn
/// - A collection page (MonoScene): its 21 item pictures and the TV's picture.
/// - The Prince's camera (OujiCameraController): the copy it reads a photo from.
public partial class SceneTargetsContract : Node
{
    const BindingFlags Inside = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    int checks;
    NativeRenderHost renderer;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); GD.Print("  ok " + label); }

    int Held() => ((IDictionary)typeof(NativeRenderHost).GetField("targets", Inside).GetValue(renderer)).Count;
    static U.GameObject Child(U.GameObject parent)
    {
        var child = new U.GameObject("part"); child.transform.SetParent(parent.transform);
        return child;
    }
    static void Set(object target, string field, object value) => target.GetType().GetField(field, Inside).SetValue(target, value);
    // By name: the public build's reference holds only the REROLL types the host itself uses.
    static U.Component Add(U.GameObject parent, string script) => parent.AddComponent(typeof(GlobalWork).Assembly.GetType(script, throwOnError: true));
    static void Singleton<T>() where T : U.MonoBehaviour =>
        typeof(SingletonMonoBehaviour<T>).GetField("instance", Inside).SetValue(null, Activator.CreateInstance(typeof(T), nonPublic: true));

    public override void _Ready()
    {
        try
        {
            var host = new RenderTextureContractHost(); AddChild(host);
            renderer = new NativeRenderHost(host); U.RenderHost.Current = renderer;
            Singleton<GlobalWork>(); Singleton<InputController>();
            int before = Held();
            for (int visit = 1; visit <= 2; visit++) CollectionPage(before, visit);
            Photo(before);
            GD.Print($"SCENE_TARGETS_CONTRACT_PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }

    void CollectionPage(int before, int visit)
    {
        var root = new U.GameObject("collection page"); root.SetActive(false);
        var page = Add(root, "MonoScene");
        var frame = Add(Child(root), "FrameMono"); Set(frame, "_rImage", Child(root).AddComponent<UI.RawImage>());
        var frames = Array.CreateInstance(frame.GetType(), 1); frames.SetValue(frame, 0);
        Set(page, "_image_selectCursor", Child(root).AddComponent<UI.Image>());
        Set(page, "_rImage_view", Child(root).AddComponent<UI.RawImage>());
        Set(page, "_frameMonoS", frames);
        root.SetActive(true); // MonoScene.Awake makes the pictures
        Check(Held() == before + 22, $"Visit {visit}: the page made its 22 pictures ({Held() - before})");
        U.Object.DestroyImmediate(root);
        Check(Held() == before, $"Visit {visit}: closing the page gives them all back ({Held() - before} kept)");
    }

    void Photo(int before)
    {
        var root = new U.GameObject("Prince's camera"); root.SetActive(false);
        var camera = Add(root, "OujiCameraController");
        Set(camera, "_go_parent", Child(root));
        root.SetActive(true);
        // As ToTexture2D does for a photo.
        var copy = new U.RenderTexture(1024, 576, 24);
        Set(camera, "rTexture", copy);
        U.Graphics.Blit(U.Texture2D.whiteTexture, copy);
        Check(Held() == before + 1, "A photo makes one copy");
        U.Object.DestroyImmediate(root);
        Check(Held() == before && !copy.IsCreated(), $"Closing the mission gives it back ({Held() - before} kept)");
        // A mission without a photo has none to give back.
        var plain = new U.GameObject("Prince's camera"); plain.SetActive(false);
        Set(Add(plain, "OujiCameraController"), "_go_parent", Child(plain));
        plain.SetActive(true); U.Object.DestroyImmediate(plain);
        Check(Held() == before, "A mission without a photo holds nothing");
    }

    public override void _ExitTree() { renderer?.Dispose(); U.RenderHost.Current = null; }
}
