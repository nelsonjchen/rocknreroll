// SPDX-License-Identifier: MIT
using System.Collections.Generic;
using System.Linq;
using U = UnityEngine;
using UI = UnityEngine.UI;

namespace KatamariReroll.Host.Render;

/// Render textures REROLL makes with `new` and never releases: the Space
/// Mushroom's cousin previews, the pause photo, the message portraits. Unity
/// frees them in Resources.UnloadUnusedAssets once their scene is gone. Here
/// the host's target table kept each one's viewport for the whole session.
public sealed partial class NativeRenderHost
{
    // Script-made targets whose camera was destroyed.
    readonly HashSet<U.RenderTexture> orphanedTargets = new();

    void NoteOrphanedTarget(U.Camera camera)
    {
        // Named textures are assets: the next scene's cameras use them again.
        if (camera.targetTexture is { } texture && texture.name.Length == 0 && targets.ContainsKey(texture)) orphanedTargets.Add(texture);
    }

    /// The textures a scene's script made for itself, when that script is destroyed. The sweep
    /// below can't find the ones no camera drew: it also runs during a mission, when only a
    /// script's private field may hold them.
    public static void ReleaseWithScene(params U.RenderTexture[] textures)
    {
        foreach (var texture in textures ?? System.Array.Empty<U.RenderTexture>()) texture?.Release();
    }

    /// Resources.UnloadUnusedAssets, under the loading fade.
    internal static void ReleaseUnusedTargets()
    {
        if (U.RenderHost.Current is NativeRenderHost renderer && renderer.orphanedTargets.Count > 0) renderer.ReleaseOrphanedTargets();
    }

    void ReleaseOrphanedTargets()
    {
        var used = views.Keys.Select(camera => camera.targetTexture).ToHashSet();
        foreach (var root in U.SceneManagement.SceneManager.AllRoots())
            foreach (var image in root.GetComponentsInChildren<UI.RawImage>(true))
                if (image.texture is U.RenderTexture shown) used.Add(shown);
        if (SingletonMonoBehaviour<GlobalWork>.Instance is { } work) { used.Add(work.texCapture); used.Add(work.texRender); }
        foreach (var texture in orphanedTargets.Where(texture => !used.Contains(texture)).ToArray())
        {
            orphanedTargets.Remove(texture);
            ReleaseRenderTexture(texture);
        }
    }
}
