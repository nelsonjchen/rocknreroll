using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace KatamariReroll.Data;

/// Background read-ahead for a scene that is about to be built, standing in
/// for Unity's asynchronous scene streaming. A worker parses the scene's
/// shared-assets file and the files its PreloadData names, then walks the
/// references reachable from the scene and reads their side files.
///
/// The main thread still builds the scene synchronously in the original
/// callback order; it only waits on (or skips) work a worker already did.
/// Detached font data can also prepare its atlas before the scene needs it.
public static class ScenePrefetch
{
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> running = new(StringComparer.OrdinalIgnoreCase);

    /// Starts read-ahead for `sceneFile` unless one is already running for it.
    public static void Start(DumpStore store, string sceneFile)
    {
        if (!store.Has(sceneFile) || !running.TryAdd(sceneFile, 0)) return;
        var companion = Companion(sceneFile);
        if (companion != null && !store.Has(companion)) companion = null;
        ThreadPool.UnsafeQueueUserWorkItem(state =>
        {
            try
            {
                // These long dialogue loops otherwise tier up on the game
                // thread during a message. Compile them once, before play.
                _ = messageScripts.Value;
                Run(store, sceneFile, companion);
            }
            catch { /* Read-ahead is advisory; the main thread reports real failures. */ }
            finally { running.TryRemove(sceneFile, out _); }
        }, null);
    }

    /// The game is closing (DumpSceneSource.FinishReads): stop reading ahead.
    internal static volatile bool Closing;

    internal static bool IsRunning(string sceneFile) => running.ContainsKey(sceneFile);
    internal static bool AnyRunning => !running.IsEmpty;

    /// Prepared scenes wait for this task by polling from the player loop.
    /// The bundle's other files will also be needed to register its scenes.
    internal static Task<(SerializedFileData File, DumpAssetSource.BundleInfo Bundle)> Prepare(
        DumpStore store, string sceneFile, string bundleGroup, Action prepareScripts, PreparedFonts fonts, bool readTextures = false)
    {
        var bundleFiles = bundleGroup == null ? Array.Empty<string>() : store.FilesOfGroup(bundleGroup);
        store.Prefetch(bundleFiles);
        return Task.Run(() =>
        {
            var companion = Companion(sceneFile);
            Run(store, sceneFile, companion != null && store.Has(companion) ? companion : null, readTextures, fonts, prepareAnimation: true);
            prepareScripts?.Invoke();
            var bundle = bundleGroup == null ? null : DumpAssetSource.ReadBundleInfo(store, bundleGroup, bundleFiles);
            return (store.Load(sceneFile), bundle);
        });
    }

    static readonly Lazy<bool> messageScripts = new(() =>
        PrepareMethods(typeof(MsgSys), nameof(MsgSys.sRequestInit), nameof(MsgSys.sCreateData),
            nameof(MsgSys.gYm_SeCommonReq_MsgPage), nameof(MsgSys.sEnd)));

    // Compile the one-off result handlers on the read-ahead worker. They
    // still run for the first time in Select's original Start/Update order.
    static readonly Lazy<bool> selectScripts = new(() =>
        PrepareMethods(typeof(SelectManager), "Start", "Update", "ResultTask", "gTj_ResultInit", "gTj_ResultWait",
            "gTj_ResultMain", "gTj_NormalMessageProc", "gTj_UpdateRatio") &&
        PrepareMethods(typeof(StringHelper), nameof(StringHelper.GetDiplayKatariSizeUnit),
            nameof(StringHelper.ConvertSizeToStringResult), nameof(StringHelper.ConvertSizeToStringNoSize)) &&
        PrepareMethods(typeof(GlobalManager), nameof(GlobalManager.GetDisplayTime), nameof(GlobalManager.GetRanking)) &&
        PrepareMethods(typeof(Host.ResultRanking), nameof(Host.ResultRanking.CollectedCategories), "SortByRetailOrder") &&
        PrepareMethods(typeof(King), nameof(King.sKingDisp_Big)) &&
        PrepareMethods(typeof(MsgSys), nameof(MsgSys.gYm_MessageRequest), "sCreateSize2", "sCreate_WndColor", "sCreateCtrl_Clear", "sCreateCtrl_NoBack",
            "sCreateCtrl_CrtSize", "sGetWindowInfo"));
    static readonly Lazy<bool> gameOverScripts = new(() => PrepareMethods(typeof(GameOverManager),
        "Start", "Update", "GameOverTask"));
    static readonly Lazy<bool> hubScripts = new(() =>
        PrepareMethods(typeof(StartsMover), "Start", "StartEarch", "StartKinoko", "StartOujiStar", "UpdateGameObjects") &&
        PrepareMethods(typeof(KinokoRotator), nameof(KinokoRotator.CloneItoko)) &&
        PrepareMethods(typeof(StartsMover).Assembly.GetType("KinokoMover"), "SetStartPos") &&
        PrepareMethods(typeof(EarchRotator), nameof(EarchRotator.Start)) &&
        PrepareMethods(typeof(Host.Render.LitSpriteBridge), "Flush", "Quad"));

    // Cold JIT work measured on the first two simulation frames. Compile the
    // bodies during the mission intro without invoking any game callbacks.
    static readonly Lazy<bool> playScripts = new(() =>
        PrepareMethods(typeof(GameManager), "gYm_GameStateInit") &&
        PrepareMethods(typeof(GlobalManager), nameof(GlobalManager.SetActiveStageObject), "SetCollectedPropParam") &&
        PrepareMethods(typeof(SimulationNativeMethods), nameof(SimulationNativeMethods.MonoInitUnityPlacements)) &&
        PrepareMethods(typeof(AttachableProp), nameof(AttachableProp.UpdateMono), "SetMeshMaterial", "SetShaderSimple") &&
        PrepareMethods(typeof(PS2KatamariSimulation), "UpdateMonoCore", "LateUpdate") &&
        PrepareMethods(typeof(GameManager).Assembly.GetType("HUDManager"), "ShowCollectedProp") &&
        PrepareMethods(typeof(GameManager).Assembly.GetType("Define"), "SetLayer") &&
        PrepareMethods(typeof(Host.Render.NativeRenderHost), nameof(Host.Render.NativeRenderHost.SetDescendantLayers)) &&
        PrepareMethods(typeof(Player), "UpdateEffect"));

    internal static void PrepareMissionScripts()
    {
        _ = playScripts.Value;
        _ = selectScripts.Value;
    }
    internal static void PrepareGameOverScripts() => _ = gameOverScripts.Value;
    internal static void PrepareHubScripts() => _ = hubScripts.Value;

    static bool PrepareMethods(Type type, params string[] methods)
    {
        if (!RuntimeFeature.IsDynamicCodeCompiled) return false;
        if (type == null) return true;
        foreach (var name in methods)
            if (type.GetMethod(name, BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly) is { } method)
                RuntimeHelpers.PrepareMethod(method.MethodHandle);
        return true;
    }

    /// Unity stores a build scene's assets in sharedassetsN beside levelN, and a
    /// bundle scene's in BuildPlayer-Name.sharedAssets.
    internal static string Companion(string sceneFile)
    {
        if (sceneFile.StartsWith("level", StringComparison.Ordinal) && int.TryParse(sceneFile.AsSpan(5), out var index))
            return $"sharedassets{index}.assets";
        if (sceneFile.StartsWith("BuildPlayer-", StringComparison.Ordinal) && !sceneFile.EndsWith(".sharedAssets", StringComparison.Ordinal))
            return sceneFile + ".sharedAssets";
        return null;
    }

    const int PreloadDataClass = 150;

    static void Run(DumpStore store, string sceneFile, string companion, bool readTextures = false,
        PreparedFonts fonts = null, bool prepareAnimation = false)
    {
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { sceneFile };
        if (companion != null)
        {
            allowed.Add(companion);
            var shared = store.Load(companion);
            var preload = new List<string>();
            foreach (var id in shared.Order)
            {
                if (shared.RuntimeObjects.ClassId(id) != PreloadDataClass) continue;
                var record = shared.RuntimeObjects[id];
                var data = SerializedFileData.Data(record);
                if (!data.TryGetProperty("m_Assets", out var assets)) continue;
                foreach (var asset in assets.EnumerateArray())
                {
                    var target = store.Target(shared, asset.GetProperty("m_FileID").GetInt32());
                    if (target != null && store.Has(target) && allowed.Add(target)) preload.Add(target);
                }
            }
            store.Prefetch(preload);
        }
        var scene = store.Load(sceneFile);
        if (scene != null) SideFiles.Prefetch(Walk(store, scene, allowed, fonts, prepareAnimation), readTextures);
    }

    /// Side files of every record reachable from the scene, breadth first.
    /// Walks only into files the scene declares or that are already loading,
    /// so read-ahead never parses a file the build would not.
    static IEnumerable<string> Walk(DumpStore store, SerializedFileData scene, HashSet<string> allowed, PreparedFonts fonts,
        bool prepareAnimation)
    {
        var visited = new HashSet<(SerializedFileData, long)>();
        var queue = new Queue<(SerializedFileData file, long id)>();
        var references = new List<(int fileId, long pathId)>();
        foreach (var id in scene.Order) if (visited.Add((scene, id))) queue.Enqueue((scene, id));
        while (queue.Count > 0 && !Closing)
        {
            var (file, id) = queue.Dequeue();
            if (!file.RuntimeObjects.TryGetValue(id, out var record)) continue;
            var classId = fonts != null || prepareAnimation ? SerializedFileData.ClassId(record) : 0;
            var data = SerializedFileData.Data(record);
            if (fonts != null && classId == 114)
            {
                try { fonts.Read(store, file, id, record); }
                catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or FormatException or System.IO.IOException or OverflowException)
                {
                    // Leave malformed or unavailable records to the ordinary loader.
                }
            }
            if (fonts != null && classId == 28)
            {
                try { fonts.ReadTexture(file, id, record); }
                catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or FormatException or System.IO.IOException or OverflowException)
                {
                    // The ordinary loader reads it on the main thread.
                }
            }
            if (prepareAnimation && classId is 74 or 91)
            {
                try { Host.Render.NativeAnimator.PrepareAsset(file, id, classId, data); }
                catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
                {
                    // An unsupported curve or controller still uses the regular loader.
                }
            }
            var path = SideFiles.PathOf(file, record);
            if (path != null && (fonts == null || !fonts.Atlases.ContainsKey(record) && !fonts.AlreadyLoaded.Contains((file.Name, id)))) yield return path;
            references.Clear();
            Scan(data, references);
            foreach (var (fileId, pathId) in references)
            {
                SerializedFileData target;
                if (fileId == 0) target = file;
                else
                {
                    var name = store.Target(file, fileId);
                    if (name == null || !allowed.Contains(name) && !store.IsLoadingOrLoaded(name)) continue;
                    target = store.Load(name);
                    if (target == null) continue;
                }
                if (visited.Add((target, pathId))) queue.Enqueue((target, pathId));
            }
        }
    }

    static void Scan(JsonElement e, List<(int, long)> references)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                if (e.TryGetProperty("m_PathID", out var path) && e.TryGetProperty("m_FileID", out var file) && path.ValueKind == JsonValueKind.Number)
                {
                    long pathId = path.GetInt64();
                    if (pathId != 0) references.Add((file.GetInt32(), pathId));
                    return;
                }
                foreach (var property in e.EnumerateObject())
                {
                    // Script identities and numeric payloads hold no asset references.
                    if (property.NameEquals("m_Script")) continue;
                    Scan(property.Value, references);
                }
                break;
            case JsonValueKind.Array:
                // Long scalar arrays are vertex/curve payloads; short ones can be
                // [name, value] pairs whose later items hold references.
                if (e.GetArrayLength() > 8 && e[0].ValueKind is JsonValueKind.Number or JsonValueKind.String or JsonValueKind.True or JsonValueKind.False) return;
                foreach (var item in e.EnumerateArray())
                    if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array) Scan(item, references);
                break;
        }
    }
}


// Populated by a single scene reader, handed to the main thread only after
// its task completes. References to unused preparations die with the scene.
internal sealed class PreparedFonts : IDisposable
{
    internal readonly HashSet<(string File, long Id)> AlreadyLoaded = new();
    internal readonly Dictionary<JsonElement, List<TMPro.TMP_FontAsset.GlyphInfo>> Glyphs = new();
    internal readonly Dictionary<JsonElement, Godot.Texture2D> Atlases = new();

    internal void Read(DumpStore store, SerializedFileData file, long pathId, JsonElement record)
    {
        var data = SerializedFileData.Data(record);
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("m_glyphInfoList", out var glyphs)
            || glyphs.ValueKind != JsonValueKind.Array || AlreadyLoaded.Contains((file.Name, pathId)) || !data.TryGetProperty("atlas", out var atlas)) return;
        var list = new List<TMPro.TMP_FontAsset.GlyphInfo>(glyphs.GetArrayLength());
        foreach (var glyph in glyphs.EnumerateArray())
            list.Add(new TMPro.TMP_FontAsset.GlyphInfo
            {
                id = glyph.TryGetProperty("id", out var id) ? id.GetInt32() : 0,
                x = FieldReader.F(glyph, "x"), y = FieldReader.F(glyph, "y"),
                width = FieldReader.F(glyph, "width"), height = FieldReader.F(glyph, "height"),
                xOffset = FieldReader.F(glyph, "xOffset"), yOffset = FieldReader.F(glyph, "yOffset"),
                xAdvance = FieldReader.F(glyph, "xAdvance"),
                scale = glyph.TryGetProperty("scale", out var scale) ? FieldReader.Float(scale) : 1,
            });
        Glyphs[data] = list;

        var target = store.Target(file, atlas.GetProperty("m_FileID").GetInt32());
        if (target == null || store.Load(target) is not { } source ||
            !source.RuntimeObjects.TryGetValue(atlas.GetProperty("m_PathID").GetInt64(), out var texture) ||
            Atlases.ContainsKey(texture)) return;
        if (TextureLoader.PrepareAlphaAtlas(source, texture) is { } prepared) Atlases.Add(texture, prepared);
    }
    // Large Texture2D records share the map: CreateAsset takes any prepared
    // texture for its record, font atlas or not.
    internal void ReadTexture(SerializedFileData file, long pathId, JsonElement record)
    {
        if (Atlases.ContainsKey(record) || AlreadyLoaded.Contains((file.Name, pathId))) return;
        if (TextureLoader.PrepareLarge(file, record) is { } prepared) { Atlases.Add(record, prepared); preparedTextures++; }
    }
    int preparedTextures;
    public void Dispose()
    {
        // Debug runs: a prepared texture nobody took is wasted work and a later free.
        long mark = UnityEngine.FrameProfile.Enabled && Godot.OS.GetThreadCallerId() == Godot.OS.GetMainThreadId() ? UnityEngine.FrameProfile.Now : 0;
        if (UnityEngine.FrameProfile.Enabled && preparedTextures > 0)
            Godot.GD.Print($"[prepare] large textures prepared {preparedTextures}, unused {Atlases.Count}");
        if (mark != 0) { UnityEngine.FrameProfile.Section("release.print", mark); mark = UnityEngine.FrameProfile.Now; }
        preparedTextures = 0;
        DisposeTextures();
        if (mark != 0) UnityEngine.FrameProfile.Section("release.textures", mark);
    }
    void DisposeTextures()
    {
        foreach (var texture in Atlases.Values) if (SharedTextures.Claim(texture)) texture.Dispose();
        Atlases.Clear();
        Glyphs.Clear();
        AlreadyLoaded.Clear();
    }

}
