#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The Photo Album lays a full-screen render texture over the page (`Canvas/particleimage`, REROLL's WorkTexture) for
/// the sparks of a burning photo. Until one burns it is empty: not the graphics card's old memory, a faint coloured
/// noise over the page. Needs a window and a scratch HOME; REROLL's own screens run.
/// - As the page opens, and after each change of the window's shape (which makes the texture anew).
/// - When a frame is drawn as in play, and when a test draws one too early.
/// - A burning photo's sparks are still in it, at the photo on every shape of the window.
public partial class AlbumTargetContract : Node
{
    static readonly string Shots = System.Environment.GetEnvironmentVariable("KATAMARI_SHOTS");
    int checks, failures;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }
    readonly Rewired.TouchGamepad pad = new();

    /// When each frame is drawn. macOS stops drawing a covered window, so the contract draws.
    enum Order
    {
        /// After the game's flush and its canvases, as Godot does it: what a player sees.
        AsPlayed,
        /// After the flush, before the canvases.
        BeforeCanvases,
        /// The first thing in the next frame.
        BeforeFlush,
    }
    Order order = Order.AsPlayed;
    public override void _Process(double delta) // after the game's: it has the higher priority number
    {
        if (order == Order.BeforeCanvases) RenderingServer.ForceDraw();
        else if (order == Order.AsPlayed) Callable.From(() => RenderingServer.ForceDraw()).CallDeferred();
    }
    void DrawEarly() { if (order == Order.BeforeFlush) RenderingServer.ForceDraw(); }

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english"}""");
            WindowService.AllowFullscreen = false;
            AutoloadTitle.Focused = () => true;
            ProcessPriority = 1000;
            GetTree().ProcessFrame += DrawEarly;
            AddChild(new UnityHost());
            U.Time.captureFramerate = 60;
            Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
            for (int i = 0; !SceneManager.GetSceneByName("UI_MainMenu").isLoaded && i < 6000; i++) await Frames(1);
            await Frames(120);
            SceneManager.LoadScene("UI_Collection_Memory");
            for (int i = 0; SceneManager.GetActiveScene().name != "UI_Collection_Memory" && i < 3000; i++) await Frames(1);
            // The planet's talk was never held, so its empty box and dim are still up: not in the pictures.
            if (SingletonMonoBehaviour<GlobalWork>.Instance.objMessage is { } talk) talk.SetActive(false);
            await Frames(3);
            await Look("as it opens");
            await Frames(60);
            await Look("open for a second");
            foreach (var when in Enum.GetValues<Order>())
            {
                order = when;
                foreach (var size in new[] { new Vector2I(1440, 1080), new Vector2I(1728, 1080), new Vector2I(1920, 1080), new Vector2I(1620, 1080) })
                {
                    DisplayServer.WindowSetSize(size);
                    await Frames(20);
                    await Look($"{size.X}x{size.Y} {when}");
                }
            }
            order = Order.AsPlayed;
            U.Vector2 usual = default;
            foreach (var size in new[] { new Vector2I(1920, 1080), new Vector2I(1728, 1080), new Vector2I(1620, 1080), new Vector2I(1440, 1080), new Vector2I(1920, 800), new Vector2I(1920, 1080) })
            {
                DisplayServer.WindowSetSize(size);
                await Frames(20);
                var (at, most, photo) = await Sparks($"{size.X}x{size.Y}");
                if (usual == default) usual = at;
                Check(most > 1000 && (at - usual).magnitude < 35, $"{size.X}x{size.Y}: a burning photo's sparks ({most} pixels) are at {at.x:0}, {at.y:0}, the photo at {photo.x:0}, {photo.y:0}; 1920x1080 has them at {usual.x:0}, {usual.y:0}");
            }
            if (failures == 0) GD.Print($"album-target-contract: PASS {checks}");
            else { GD.PrintErr($"album-target-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("album-target-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    /// Where the page shows a burning photo's sparks, in its 1920 wide canvas, and the photo's own place.
    async Task<(U.Vector2 At, int Most, U.Vector2 Photo)> Sparks(string name)
    {
        var page = SceneManager.GetActiveScene().GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<MemoryScene>(true)).First();
        T Of<T>(string field) => (T)typeof(MemoryScene).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(page);
        var sparks = Of<U.GameObject>("objDeleteParticle");
        var photo = Of<U.UI.Image>("_image_photoDeleteTarget").rectTransform;
        var layer = SceneManager.GetActiveScene().GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<U.UI.RawImage>(true)).First(i => i.name == "particleimage");
        sparks.SetActive(false); sparks.SetActive(true);
        int most = 0; double x = 0, y = 0, all = 0;
        for (int i = 0; i < 40; i++)
        {
            await Frames(2);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var picture = ((U.RenderTexture)layer.texture).viewport.GetTexture().GetImage();
            picture.Convert(Image.Format.Rgba8);
            var data = picture.GetData(); int width = picture.GetWidth(), height = picture.GetHeight(), showing = 0;
            for (int p = 0; p < width * height; p++)
            {
                int alpha = data[p * 4 + 3]; if (alpha == 0) continue;
                showing++;
                x += alpha * ((p % width + .5) / width - .5) * layer.rectTransform.rect.width; y += alpha * (.5 - (p / width + .5) / height) * layer.rectTransform.rect.height; all += alpha;
            }
            most = Math.Max(most, showing);
            if (i == 6 && !string.IsNullOrEmpty(Shots)) { using var shot = GetViewport().GetTexture().GetImage(); shot.SavePng(Path.Combine(Shots, $"sparks-{name}.png")); }
        }
        sparks.SetActive(false);
        var place = layer.canvas.transform.InverseTransformPoint(photo.position);
        return (all == 0 ? new(0, 0) : new((float)(x / all), (float)(y / all)), most, new(place.x, place.y));
    }

    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }

    /// How many of the texture's pixels show: the camera clears it to a colour without alpha.
    async Task<int> Drawn()
    {
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        var image = SceneManager.GetActiveScene().GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<U.UI.RawImage>(true)).First(i => i.name == "particleimage");
        if (((U.RenderTexture)image.texture).viewport is not { } target) throw new Exception("the page has no picture for its sparks");
        using var picture = target.GetTexture().GetImage();
        picture.Convert(Image.Format.Rgba8);
        var data = picture.GetData();
        int showing = 0;
        for (int alpha = 3; alpha < data.Length; alpha += 4) if (data[alpha] != 0) showing++;
        return showing;
    }

    async Task Look(string when)
    {
        int full = await Drawn();
        Check(full == 0, $"{when}: the sparks' picture is empty ({full} pixels show)");
        if (string.IsNullOrEmpty(Shots)) return;
        using var shot = GetViewport().GetTexture().GetImage();
        shot.SavePng(Path.Combine(Shots, "album-" + when.Replace(' ', '-') + ".png"));
    }
}
#else
namespace KatamariReroll.Tests;
public partial class AlbumTargetContract : Godot.Node { }
#endif
