#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using DefineEnum;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// What moves in and out of the 16:9 box, on screens taller than it, with the game itself. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/tall_play_contract.tscn -- --start-mission planet
/// - staff: the Memorial's staff credits come in from below the screen's lower edge.
/// - credits: the playable credits' lines come in above the screen's upper edge and all leave it below, and so does the logo.
/// - king: the picture that the King's talk is drawn into is as tall as the screen, so neither the Royal Rainbow nor
///   the flower behind him is cut; neither his sinking after the judgement nor his flight across it leaves anything of
///   him on the screen.
/// - dust: the same flight after a mission given up, and one lost, near its goal;
///   the last at 16:9, with the window made taller after it.
/// - sky: the Prince and the ground under the constellations are as far from the screen's lower edge as at 16:9, so he
///   sinks out of the picture at the same tilt of the sky.
/// - tutorial: the stick caps stay on the controller's picture when the window changes shape. Before that, the title's "Press Start" follows the
///   device in use (Chef's choice).
/// KATAMARI_PARTS picks some of them ("king,credits"). KATAMARI_DUST=1 makes stardust of the cleared mission instead of
/// replacing its star. With KATAMARI_WIDE_PREVIEW=0 (the tutorial only) the picture is 16:9 on every screen.
/// Shortcuts: the staff credits and the playable credits are started directly, the latter with their last lines only and
/// faster; the mission is won with GameDebug's growth. In a window, KATAMARI_SHOTS=folder also saves
/// pictures at 1728x1080 and 1440x1080.
/// KATAMARI_EXCLUSIVE=1920x1080 draws at that size, as exclusive full screen does on Windows.
public partial class TallPlayContract : Node
{
    static readonly Vector2I Wide = new(1920, 1080), Mac = new(1728, 1080), Old = new(1440, 1080), Ultra = new(2560, 1080);
    static readonly string Shots = System.Environment.GetEnvironmentVariable("KATAMARI_SHOTS");
    static readonly string[] Parts = (System.Environment.GetEnvironmentVariable("KATAMARI_PARTS") is { Length: > 0 } parts ? parts : "staff,credits,king,dust,sky,tutorial").Split(',');
    static readonly bool StarDust = System.Environment.GetEnvironmentVariable("KATAMARI_DUST") == "1";
    static bool Headless => DisplayServer.GetName() == "headless";
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;

    int checks, failures;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    readonly Rewired.TouchGamepad pad = new();

    public override void _Process(double delta)
    {
        // Nothing draws a headless game. Twice deferred: after the canvases, as Godot's own frame is. Drawn before them,
        // no canvas has shown the talk's texture yet, and TargetSkip leaves it undrawn.
        // macOS stops drawing a covered window, so in a window too.
        Callable.From(() => Callable.From(() => RenderingServer.ForceDraw()).CallDeferred()).CallDeferred();
    }

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english","sound":false}""");
            WindowService.AllowFullscreen = false;
            AutoloadTitle.Focused = () => true;
            AddChild(new UnityHost());
            if (System.Environment.GetEnvironmentVariable("KATAMARI_EXCLUSIVE") is { Length: > 0 } exclusive)
                WindowService.SetExclusiveResolution(new Vector2I(int.Parse(exclusive.Split('x')[0]), int.Parse(exclusive.Split('x')[1])));
            U.Time.captureFramerate = 60;
            Engine.MaxFps = 0;
            Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");

            await Until(() => SceneManager.GetSceneByName("UI_MainMenu").isLoaded && !Work.isInitGameState, "the planet");
            await Frames(60);
            RenderingServer.FramePreDraw += WatchTalk; // after the host's own
            foreach (var part in Parts)
            {
                (shown, stale, staleTall) = (0, 0, 0);
                try
                {
                    await (part switch { "staff" => Staff(), "credits" => Credits(), "king" => King(), "dust" => Dust(), "sky" => Sky(), "tutorial" => Tutorial(), _ => throw new Exception("no such part") });
                }
                catch (Exception e) { Check(false, $"{part}: {e.Message}\n{e.StackTrace}"); }
                U.Time.timeScale = 1;
                Check(stale == 0, $"{part}: the talk's texture is drawn anew whenever a canvas shows it (not in {stale} of {shown} frames, {staleTall} of them on a tall screen)");
            }
            if (failures == 0) GD.Print($"tall-play-contract: PASS {checks}");
            else { GD.PrintErr($"tall-play-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("tall-play-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    // ---- Driving the game

    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }

    /// `each`: the button pressed now and then. `watch`: run every frame.
    async Task Until(Func<bool> done, string what, Func<JoyButton?> press = null, Action watch = null, double seconds = 120)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        JoyButton? held = null;
        for (int i = 0; !done(); i++)
        {
            if (clock.Elapsed.TotalSeconds > seconds) throw new Exception($"never: {what} (scene {SceneManager.GetActiveScene().name}, {Work?.u8State})");
            pad.EndFrame();
            if (i % 30 == 0 && press?.Invoke() is { } button) pad.SetButton((held = button).Value, true);
            if (i % 30 == 4 && held is { } down) { pad.SetButton(down, false); held = null; }
            await Frames(1);
            watch?.Invoke();
        }
        pad.EndFrame();
        if (held is { } last) pad.SetButton(last, false);
        await Frames(1);
    }

    int shown, stale, staleTall;
    U.RenderTexture talkTexture;
    void WatchTalk()
    {
        talkTexture ??= U.Object.FindObjectsOfType<U.UI.RawImage>().Select(i => i.texture).OfType<U.RenderTexture>().FirstOrDefault(t => t.name == "RenderUI");
        if (talkTexture == null || talkTexture.hostCanvasFrame != Engine.GetProcessFrames()) return;
        shown++;
        if (talkTexture.viewport?.RenderTargetUpdateMode == SubViewport.UpdateMode.Once) return;
        if (stale++ == 0) GD.Print($"[talk] shown but not drawn: {SceneManager.GetActiveScene().name} {U.Screen.width}x{U.Screen.height} {Work.u8State}, texture {talkTexture.width}x{talkTexture.height}, viewport {talkTexture.viewport != null}");
        if (Tall) staleTall++;
    }

    static JoyButton? A() => JoyButton.A;

    /// The desktop may refuse a window the size: that is said, and the page is checked at the size it has.
    async Task Shape(Vector2I size)
    {
        if (Headless) GetTree().Root.Size = size; else DisplayServer.WindowSetSize(size);
        await Frames(12);
        if (!Headless) GD.Print($"[window] asked for {size}, has {DisplayServer.WindowGetSize()}");
        else if (AspectSettings.WidePreview && Math.Abs((float)U.Screen.width / U.Screen.height - (float)size.X / size.Y) > .003f)
            throw new Exception($"the screen is {U.Screen.width}x{U.Screen.height}, not {size}");
    }

    async Task Shot(string name)
    {
        if (Headless || string.IsNullOrEmpty(Shots)) return;
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var picture = GetViewport().GetTexture().GetImage();
        picture.SavePng(Path.Combine(Shots, $"{name}-{picture.GetWidth()}x{picture.GetHeight()}.png"));
    }

    static T Field<T>(object of, string name) => (T)of.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(of);

    /// Half the screen's height in the units of a canvas 1920 wide.
    static float Half => Math.Max(540, 960f * U.Screen.height / U.Screen.width);
    static bool Tall => U.Screen.width * 9 < U.Screen.height * 16;
    static string Name => $"{U.Screen.width}x{U.Screen.height}";

    /// A picture's edges, from the middle of its canvas.
    static (float Left, float Right, float Bottom, float Top) Span(U.RectTransform t)
    {
        var corners = new U.Vector3[4];
        t.GetWorldCorners(corners);
        U.Transform root = t;
        for (U.Transform at = t; at != null; at = at.parent) if (at.GetComponent<U.Canvas>() != null) root = at; // hidden pages too
        U.Vector3 middle = ((U.RectTransform)root).rect.center;
        for (int i = 0; i < 4; i++) corners[i] = root.InverseTransformPoint(corners[i]) - middle;
        return (corners.Min(c => c.x), corners.Max(c => c.x), corners.Min(c => c.y), corners.Max(c => c.y));
    }
    static (float Left, float Right, float Bottom, float Top) Span(U.Component c) => Span((U.RectTransform)c.transform);

    // ---- The Memorial's staff credits

    async Task Staff()
    {
        SceneManager.LoadScene("UI_Moon");
        await Until(() => U.Object.FindObjectOfType<MoonMovieSelector>() != null, "the Moon");
        await Frames(120);
        var menu = U.Object.FindObjectOfType<MoonMovieSelector>();
        foreach (var (field, language) in new[] { ("_obj_staffroll", LANGUAGE.JAPANESE), ("_obj_staffroll_en", LANGUAGE.ENGLISH) })
        {
            if (!Headless && language != LANGUAGE.ENGLISH) continue; // one is enough for the pictures
            await Shape(Wide);
            Work.language = language;
            var page = Field<U.GameObject>(menu, field);
            var roll = menu.StartCoroutine((IEnumerator)typeof(MoonMovieSelector).GetMethod("Staffroll", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(menu, null));
            await Until(() => page.activeInHierarchy, "the staff credits");
            await Frames(45);
            U.Time.timeScale = 0;
            var texts = new[] { "Text0", "Text1", "Text2" }.Select(n => page.transform.Find(n).GetComponent<U.UI.Text>()).ToArray();
            float rerolls = 0;
            foreach (var size in new[] { Wide, Ultra, Mac, Old, Wide })
            {
                await Shape(size);
                float top = Span(texts[0]).Top;
                if (size == Wide && rerolls == 0) rerolls = top;
                if (Tall) Check(top <= -Half, $"staff credits {language} {Name}, the logo: the first line waits at {top:0.#}, the screen ends at {-Half:0.#}");
                else Check(Math.Abs(top + 545) < .1f && top == rerolls, $"staff credits {language} {Name}, the logo: the first line waits where REROLL has it ({top:0.#})");
                if (Tall) await Shot($"staff-logo-{language}".ToLowerInvariant());
            }
            // On its way, still by the clip alone: the same distance at every frame.
            U.Time.timeScale = 1;
            await Until(() => Span(texts[0]).Top > -300, "the roll");
            float first = Span(texts[0]).Top;
            await Frames(60);
            float speed = (Span(texts[0]).Top - first) / 60;
            Check(speed > 3 && speed < 3.5f, $"staff credits {language}: they roll {speed:0.###} units a frame");
            await Shape(Old);
            await Shot($"staff-roll-{language}".ToLowerInvariant());
            // The end.
            page.GetComponent<U.Animator>().Play(page.GetComponent<U.Animator>().GetCurrentAnimatorStateInfo(0).shortNameHash, 0, .9995f);
            await Frames(2);
            float left = Span(texts[2]).Top - texts[2].preferredHeight;
            Check(left > Half, $"staff credits {language} {Name}, the end: the last line has left above ({left:0} of {Half:0.#})");
            if (page.activeSelf) page.SetActive(false);
            menu.StopAllCoroutines();
            await Shape(Wide);
        }
        Work.language = LANGUAGE.ENGLISH;
    }

    async Task Planet()
    {
        Work.u8Destination = GI_DEST.GI_DEST_OUJI;
        SceneManager.LoadScene("Select");
        await Until(() => SceneManager.GetSceneByName("UI_MainMenu").isLoaded, "the planet again");
        await Frames(60);
    }

    // ---- The constellations

    async Task Sky()
    {
        var before = Work.siMission.Select(m => (m.u16ClearCount, m.u8Rating)).ToArray();
        foreach (var mission in Work.siMission) (mission.u16ClearCount, mission.u8Rating) = (1, (int)GI_CLEVEL.GI_CLEVEL_E);
        Work.playMission = GAMEINFO_MIS.GAMEINFO_MIS_01;
        await Shape(Wide);
        SceneManager.LoadScene("UI_Star");
        await Until(() => U.Object.FindObjectOfType<StarSky>() != null, "the sky");
        await Frames(60);
        var sky = U.Object.FindObjectOfType<StarSky>();
        var ground = Field<U.UI.Image>(sky, "_image_ground");
        var prince = Field<U.UI.RawImage>(sky, "_rImage_ouji");
        var tilt = Field<U.Transform>(sky, "_tran_tate");
        U.Time.timeScale = 0; // the sky stays where it is put
        // As high as REROLL's sky looks: 0 is the horizon, 52 the zenith. The ground is put away past 23.
        foreach (float angle in new[] { 0f, 6f, 12f, 18f, 23f, 30f })
        {
            tilt.localRotation = U.Quaternion.Euler(0, 0, angle);
            float groundWide = 0, princeWide = 0;
            foreach (var size in new[] { Wide, Mac, Old, Ultra, Wide })
            {
                await Shape(size);
                if (angle > 23.3f) { Check(!ground.gameObject.activeInHierarchy, $"sky {angle} {Name}: no ground"); continue; }
                float g = Span(ground).Top + Half, p = Span(prince).Top + Half;
                if (groundWide == 0) (groundWide, princeWide) = (g, p);
                if (size == Wide && angle == 0) Check(Math.Abs(g - 100) < .1f && Math.Abs(p - 220) < .1f, $"sky {angle} {Name}: REROLL's places, the ground up to {g:0.#} above the lower edge and he to {p:0.#}");
                Check(Math.Abs(g - groundWide) < .1f && Math.Abs(p - princeWide) < .1f, $"sky {angle} {Name}: the ground ends {g:0.#} and he {p:0.#} above the screen's lower edge, as at 16:9 ({groundWide:0.#}, {princeWide:0.#})");
                await Shot($"sky-{angle:00}");
            }
        }
        U.Time.timeScale = 1;
        // Left and opened again, on a screen that is tall (or wide) from the start.
        foreach (var size in new[] { Old, Ultra })
        {
            await Planet();
            await Shape(size);
            SceneManager.LoadScene("UI_Star");
            await Until(() => U.Object.FindObjectOfType<StarSky>() != null, "the sky again");
            sky = U.Object.FindObjectOfType<StarSky>();
            tilt = Field<U.Transform>(sky, "_tran_tate");
            U.Time.timeScale = 0;
            tilt.localRotation = U.Quaternion.identity;
            await Frames(3);
            float g = Span(Field<U.UI.Image>(sky, "_image_ground")).Top + Half, p = Span(Field<U.UI.RawImage>(sky, "_rImage_ouji")).Top + Half;
            Check(Math.Abs(g - 100) < .1f && Math.Abs(p - 220) < .1f, $"sky, opened at {Name}: the ground ends {g:0.#} and he {p:0.#} above the screen's lower edge");
            await Shot("sky-opened");
            U.Time.timeScale = 1;
        }
        for (int i = 0; i < before.Length; i++) (Work.siMission[i].u16ClearCount, Work.siMission[i].u8Rating) = before[i];
        await Shape(Wide);
        await Planet();
    }

    // ---- The playable credits

    async Task Credits()
    {
        // The fourth changes shape while the lines roll, and while the list leaves.
        foreach (var (size, later, language) in new[] { (Wide, Wide, LANGUAGE.ENGLISH), (Mac, Mac, LANGUAGE.ENGLISH), (Old, Old, LANGUAGE.ENGLISH), (Wide, Old, LANGUAGE.ENGLISH), (Old, Old, LANGUAGE.JAPANESE) })
        {
            if (!Headless && (size == Wide || later != size || language != LANGUAGE.ENGLISH)) continue;
            Work.language = language;
            await Shape(size);
            SceneManager.LoadScene("UI_Ending");
            await Until(() => SceneManager.GetActiveScene().name == "UI_Ending", "the credits' scene");
            await Frames(5);
            foreach (var other in U.Object.FindObjectsOfType<EndingController>()) other.StopAllCoroutines();
            var roller = SceneManager.GetSceneByName("UI_Ending").GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<XScroller>(true)).First();
            Work.s32RemainTime = 30 * 60; // the song goes on
            roller.gameObject.SetActive(true);
            await Frames(1);
            // Its last lines only, after enough empty ones for the list's rows to have their height.
            var roll = Field<Entity_endRoll>(roller, "endRoll");
            var lines = language == LANGUAGE.JAPANESE ? roll.list_jpn : roll.list_eng;
            GD.Print($"[credits] {language}: {lines.Count} lines (English {roll.list_eng.Count}, Japanese {roll.list_jpn.Count}), {Field<float>(roller, "_scrollSpeed")} units a second, the last {string.Join(" | ", lines.TakeLast(6).Select(l => l.CONTENT))}");
            lines.RemoveRange(0, Math.Max(0, lines.Count - 90));
            var list = Field<U.RectTransform>(roller, "_rect_ContentParent");
            var logo = Field<U.UI.Image>(roller, "_image_namco");
            foreach (var cover in U.Object.FindObjectsOfType<Fade2D>()) cover.gameObject.SetActive(false);
            if (SingletonMonoBehaviour<GlobalManager>.Instance.objFade is { } fade) fade.SetActive(false);

            var seen = new HashSet<string>();
            float lowestStart = 9999, waits = Span(logo).Bottom;
            bool shown = false;
            U.Time.timeScale = 2;
            string opened = Name;
            bool tall = Tall;
            float edge = Half;
            float LastTop() => list.GetComponentsInChildren<U.UI.Text>().Where(t => t.text.Trim().Length > 0).Select(t => Span(t).Top).DefaultIfEmpty(-9999).Max();
            int rested = 0; float before = 0;
            void Watch()
            {
                foreach (var text in list.GetComponentsInChildren<U.UI.Text>())
                    if (text.text.Trim().Length > 0 && seen.Add(text.text)) lowestStart = Math.Min(lowestStart, Span(text).Bottom);
                float now = Span(logo).Bottom;
                rested = now == before && now < 400 ? rested + 1 : 0;
                before = now;
                if (now == waits) shown |= now < Half;
            }
            int most = lines.Select(l => l.CONTENT).Where(c => c.Trim().Length > 0).Distinct().Count();
            await Until(() => seen.Count >= Math.Min(30, most), "the lines", null, Watch);
            if (Tall) await Shot("credits-roll");
            if (later != size)
            {
                // The window's lower edge, dragged slowly down and up again.
                foreach (int height in new[] { 1100, 1440, 1100, 1080 })
                {
                    await Shape(new Vector2I(1920, height));
                    Check(Span(logo).Bottom >= Half, $"    in a window dragged to {Name} the logo still waits above the screen ({Span(logo).Bottom:0.#} of {Half:0.#})");
                }
                Check(Math.Abs(Span(logo).Bottom - waits) < .1f, $"    and at 16:9 again where it was ({Span(logo).Bottom:0.#})");
                await Until(() => Enumerable.Range(0, list.childCount).Any(i => list.GetChild(i).GetComponent<U.UI.Text>().text.Contains("Producers")), "the last line", null, Watch);
                await Shape(later);
            }
            await Until(() => rested > 20 && Span(logo).Bottom < 400, "the logo's way down", null, Watch, 200);
            U.Time.timeScale = 0;
            GD.Print($"credits {language} {opened}{(later == size ? "" : $", then {Name}")}: {seen.Count} lines came");
            if (later == size)
            {
                if (tall) Check(seen.Count > 20 && lowestStart >= edge - 10, $"    each came in above the screen's edge ({lowestStart:0.#} of {edge:0.#})");
                if (size != Mac) Check(!shown, $"    the logo waited above the screen ({waits:0.#} of {edge:0.#})");
            }
            Check(LastTop() < -Half, $"    all left below it (the highest is at {LastTop():0.#} of {-Half:0.#})");
            Check(Span(logo).Top < -Half, $"    and so did the logo ({Span(logo).Top:0.#})");
            if (later == Wide)
                Check(Math.Abs(lowestStart - 590) < 4 && Math.Abs(waits - 590) < 1 && Math.Abs(LastTop() + 575) < 5 && Math.Abs(Span(logo).Top + 629) < 1,
                    $"    REROLL's places at 16:9: {lowestStart:0.#}, {waits:0.#}, {LastTop():0.#}, {Span(logo).Top:0.#}");
            if (later == size && Tall) await Shot("credits-end");
            U.Time.timeScale = 1;
            roller.StopAllCoroutines();
        }
        Work.language = LANGUAGE.ENGLISH;
        await Shape(Wide);
        await Planet();
    }

    // ---- The King's talk, the Royal Rainbow and his flight across the result

    static U.UI.RawImage TalkPicture() => U.Object.FindObjectsOfType<U.UI.RawImage>().FirstOrDefault(i => i.isActiveAndEnabled && i.texture?.name == "RenderUI");
    static U.UI.Graphic InTalk(string name) => U.Object.FindObjectsOfType<U.UI.Graphic>().FirstOrDefault(g => g.name == name && g.canvas?.rootCanvas.worldCamera?.targetTexture?.name == "RenderUI");

    readonly Dictionary<string, U.Vector2> places = new();

    /// The King's picture at every shape, while nothing moves.
    async Task Talk(string name)
    {
        U.Time.timeScale = 0;
        places.Clear();
        foreach (var size in new[] { Wide, Ultra, Mac, Old, Wide, Ultra })
        {
            await Shape(size);
            var picture = TalkPicture();
            var texture = (U.RenderTexture)picture.texture;
            int draws = 0, missed = 0;
            void Drawn() { draws++; if (texture.viewport?.RenderTargetUpdateMode != SubViewport.UpdateMode.Once) missed++; }
            RenderingServer.FramePreDraw += Drawn; // after the host's own
            await Frames(10);
            RenderingServer.FramePreDraw -= Drawn;
            var (left, right, bottom, top) = Span(picture);
            string shape = $"{name} {Name}";
            Check(draws > 5 && missed == 0, $"{shape}: the talk's texture is drawn anew in every frame (not in {missed} of {draws})");
            int sideBars = Enumerable.Range(0, picture.transform.childCount).Select(i => (U.RectTransform)picture.transform.GetChild(i)).Count(t => t.name == "WideSideBar" && t.anchorMin.x != .5f);
            Check(sideBars == 2, $"{shape}: {sideBars} bars at the sides");
            if (Tall) Check(bottom <= -Half + .6f && top >= Half - .6f && texture.width == 1920 && Math.Abs(texture.height - Half * 2) <= 1, $"    the talk's picture is {texture.width}x{texture.height}, {bottom:0.#} to {top:0.#}, the screen {-Half:0.#} to {Half:0.#}");
            else Check(texture.width == 1920 && texture.height == 1080 && Math.Abs(top - 540) < .1f && Math.Abs(bottom + 540) < .1f && Math.Abs(right - 960) < .1f, $"    the talk's picture is REROLL's, {texture.width}x{texture.height}, {bottom:0.#} to {top:0.#}");
            foreach (var part in new[] { "king talk", "KingBG", "Rainbow" })
            {
                if (InTalk(part) is not { } graphic) continue;
                var span = Span(graphic);
                var middle = new U.Vector2((span.Left + span.Right) / 2, (span.Bottom + span.Top) / 2);
                if (!places.TryAdd(part, middle)) Check((places[part] - middle).magnitude < .6f, $"    {part} stays where it is at 16:9 ({middle})");
                if (part == "KingBG" && Tall)
                {
                    float radius = graphic.rectTransform.rect.width / 2 * Math.Abs(graphic.transform.lossyScale.x / graphic.canvas.rootCanvas.transform.lossyScale.x);
                    Check(middle.y + radius <= texture.height / 2f, $"    the flower turns inside it: up to {middle.y + radius:0.#} of {texture.height / 2f}");
                }
                if (part == "Rainbow") Check(span.Bottom <= -texture.height / 2f && -texture.height / 2f <= -Half + .6f, $"    the rainbow runs on to the screen's lower edge ({span.Bottom:0.#})");
            }
            foreach (var fade in new[] { "fade", "fadeTop" })
                if (InTalk(fade) is { } black && Tall) Check(Span(black).Bottom <= -texture.height / 2f && Span(black).Top >= texture.height / 2f, $"    its {fade} covers all of it");
            foreach (var g in U.Object.FindObjectsOfType<U.UI.Graphic>())
                if (Tall && g.isActiveAndEnabled && g.color.a > 0 && g.canvas?.rootCanvas.worldCamera?.targetTexture?.name == "RenderUI" && (Span(g).Top > 541 || Span(g).Bottom < -541))
                    GD.Print($"    [strip] {g.transform.parent?.name}/{g.name} {Span(g).Bottom:0}..{Span(g).Top:0} alpha {g.color.a:0.##}");
            if (Tall) await Shot(name);
        }
        await Shape(Mac);
        U.Time.timeScale = 1;
    }

    /// EarchRotator, once a mission is picked on the Earth.
    async Task Mission()
    {
        Work.siMission[1].u16ClearCount = 1; Work.siMission[1].u32CatchRanking[0] = 2; Work.siMission[1].u32ClearSize = 100;
        var load = SceneManager.LoadSceneAsync("Select", LoadSceneMode.Additive);
        await Until(() => load.isDone, "Select");
        Work.playMission = GAMEINFO_MIS.GAMEINFO_MIS_01;
        Work.LoadMissionData();
        U.GameObject.Find("Select").GetComponent<SelectManager>().gTj_InitLecture();
        SceneManager.SetActiveScene(SceneManager.GetSceneByName("Select"));
        SceneManager.UnloadSceneAsync("UI_MainMenu");
    }

    async Task Play()
    {
        await Until(() => Work.manGame != null && !Work.isInitGameState && Work.listProp != null && Work.u8State == GAMEINFO_STATE.GAMEINFO_STATE_PLAY, "play", A);
        await Frames(60);
    }

    async Task King()
    {
        await Shape(Mac);
        await Mission();
        await Until(() => Work.manGame != null && !Work.isInitGameState && Work.listProp != null && InTalk("KingBG") is { color.a: 1 } && Work.u8State != GAMEINFO_STATE.GAMEINFO_STATE_PLAY, "the King's talk over the level", A);
        await Frames(40);
        await Talk("talk");
        // His flower turns: a few of its positions, for the pictures.
        if (!Headless)
            for (int i = 0; i < 8 && InTalk("KingBG") is { isActiveAndEnabled: true }; i++)
            {
                await Shape(i < 4 ? Old : Mac);
                await Shot($"flower-{i}");
            }
        await Play();

        SimulationNativeMethods.AddKatamariRadius(0, 10);
        await Frames(30);
        Work.s32RemainTime = 60;
        float Beam() => InTalk("Rainbow") is { } beam && beam.isActiveAndEnabled ? beam.GetComponent<U.Animator>().GetCurrentAnimatorStateInfo(0).normalizedTime : -1;
        await Until(() => Beam() is >= .53f and < .7f, "the Royal Rainbow", A);
        GD.Print($"[rainbow] at {Beam():0.00} of its clip");
        await Talk("rainbow");

        await Until(() => SceneManager.GetSceneByName("Result2").isLoaded, "the judgement", A);
        await Until(() => U.Object.FindObjectOfType<ResultController>() != null, "its controller");
        var result = U.Object.FindObjectOfType<ResultController>();
        var question = Field<U.GameObject>(result, "_objDialogStar");
        int chosen = 0;
        // The first press picks "yes", the next "no".
        JoyButton? Answer()
        {
            if (!question.activeInHierarchy || chosen == (StarDust ? 2 : 1)) return JoyButton.A;
            chosen++;
            return JoyButton.DpadRight;
        }
        await Sinking(Field<U.Animator>(result, "_animator_kingRankingOuji"), Answer);
        await Flight(StarDust ? "judgement, stardust" : "judgement, a new star", StarDust ? "after-stardust" : "after-star", Field<U.Animator>(result, "_animator_kingCrash"), Answer);
    }

    /// The King, the Earth, the katamari and the judgement's figures sink out of the picture together.
    async Task Sinking(U.Animator page, Func<JoyButton?> press)
    {
        await Shape(Old);
        var parts = page.GetComponentsInChildren<U.UI.Graphic>(true);
        float At() => page.isActiveAndEnabled ? page.GetCurrentAnimatorStateInfo(0).normalizedTime : 0;
        // He floats up and down until he sinks. Here he is at his highest then, whenever he was asked.
        var floats = (U.RectTransform)page.GetComponentsInChildren<U.RectTransform>(true).Single(t => t.name == "King Transforms");
        await Until(() => At() >= 1, "the King's sinking", () => At() > 0 ? null : press(), () => { if (At() > 0) floats.anchoredPosition = new(floats.anchoredPosition.x, -97); });
        await Frames(2);
        U.Time.timeScale = 0;
        foreach (var size in new[] { Old, Mac, Wide, Ultra, Old })
        {
            await Shape(size);
            var left = parts.Where(g => g.isActiveAndEnabled && g.color.a > 0 && Span(g).Top > -Half + .5f).Select(g => $"{g.name} to {Span(g).Top:0}").ToArray();
            Check(left.Length == 0, $"the King sinks away, {Name}: the screen ends at {-Half:0.#}, {(left.Length == 0 ? $"he stops at {parts.Where(g => g.isActiveAndEnabled && g.color.a > 0).Max(g => Span(g).Top):0.#}" : "left: " + string.Join(", ", left))}");
            await Shot("king-sunk");
        }
        U.Time.timeScale = 1;
    }

    /// The King's flight across the page, then what is left of him, then the planet.
    async Task Flight(string name, string shot, U.Animator king, Func<JoyButton?> press, bool wide = false)
    {
        await Shape(wide ? Wide : Mac);
        var picture = king.GetComponent<U.UI.Image>();
        float At() => king.GetCurrentAnimatorStateInfo(0).normalizedTime;
        int seen = 0, flown = 0;
        await Until(() => king.gameObject.activeInHierarchy && At() >= 1, "the King's flight", () => king.gameObject.activeInHierarchy ? null : press(), () =>
        {
            if (!king.gameObject.activeInHierarchy || At() >= .97f) return;
            flown++;
            if (picture.isActiveAndEnabled) seen++;
        });
        Check(flown > 30 && seen == flown, $"{name}: the King flies across, seen in {seen} of {flown} frames");
        await Frames(8);
        U.Time.timeScale = 0;
        foreach (var size in wide ? new[] { Wide, Mac, Old, Wide } : new[] { Mac, Old })
        {
            await Shape(size);
            bool stands = picture.isActiveAndEnabled;
            // At 16:9 a corner of its rect is still inside, but nothing is drawn there.
            if (Tall) Check(!(stands && Span(picture).Top > -Half), $"    {Name}, after it: {(stands ? $"his picture stays at {Span(picture).Top:0.#}, the screen ends at {-Half:0.#}" : "his picture is gone")}");
            else Check(stands, $"    {Name}, after it: his picture stands where REROLL leaves it");
            if (Tall) await Shot(shot);
        }
        U.Time.timeScale = 1;
        await Until(() => SceneManager.GetSceneByName("UI_MainMenu").isLoaded, $"the planet after {name}", A);
        await Frames(60);
    }

    /// The other two places of his flight: a mission given up near its goal, and one lost near its goal.
    async Task Dust()
    {
        for (int lost = 0; lost < 2; lost++)
        {
            await Shape(Mac);
            await Mission();
            await Play();
            float start = Work.f32StartDiameter, goal = Work.f32ClearDiameter;
            SimulationNativeMethods.AddKatamariRadius(0, start + (goal - start) * .85f - Work.katamariDiameterInt[0] / 10f);
            await Frames(30);
            if (lost == 1)
            {
                Work.s32RemainTime = 60;
                await Until(() => SceneManager.GetSceneByName("GameOver").isLoaded, "Game Over", A);
            }
            else
            {
                GameBreak.isStarDust = true; // PauseMenu, with the katamari this large
                SceneManager.LoadScene("UI_GameBreak");
                await Until(() => SceneManager.GetSceneByName("UI_GameBreak").isLoaded, "the mission's end");
            }
            await Frames(2);
            var king = SceneManager.GetSceneByName(lost == 1 ? "GameOver" : "UI_GameBreak").GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<U.Animator>(true)).First(a => a.name == "King_crash");
            await Flight(lost == 1 ? "Game Over, stardust" : "given up, stardust", lost == 1 ? "after-lost" : "after-given-up", king, A, wide: lost == 1);
        }
    }

    // ---- The tutorial's controller

    /// The tutorial title's "Press Start" names the device in use, also when it changes. Original REROLL keeps the first.
    async Task PressStart()
    {
        await Until(() => Work.siTutorial.u8Step == -1, "the tutorial's title", null, null, 200);
        var line = U.Object.FindObjectsOfType<UITextLocalizerPlatform>().Single(t => t.isActiveAndEnabled && t.name == "Text (3)");
        string Line() => line.GetComponent<U.UI.Text>().text;
        string Named() => Work.localKingText.GetLocaliseText(SingletonMonoBehaviour<MyGame.InputController>.Instance.Pad().IconType switch { MyGame.InputStatus.IconType.Keybord => "UI_SYS_245", MyGame.InputStatus.IconType.PC => "UI_SYS_243", var other => throw new Exception($"{other}") }, (int)Work.language);
        string first = Line();
        Check(first == Named(), $"tutorial title: \"{first}\" with a pad");
        var joystick = Rewired.ReInput.controllers.Joysticks.Single();
        Rewired.ReInput.DisconnectTestJoystick(joystick);
        await Frames(5);
        if (Named() == first) throw new Exception("the pad is still named");
        Check(Line() == Named(), $"    \"{Line()}\" without it");
        Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
        await Frames(5);
        Check(Line() == first && Named() == first, $"    \"{Line()}\" when it is back");
        GameSettings.Set("preset", "original");
        Rewired.ReInput.DisconnectTestJoystick(Rewired.ReInput.controllers.Joysticks.Single());
        await Frames(5);
        Check(Line() == first, $"    Original REROLL keeps \"{Line()}\"");
        Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
        GameSettings.Set("preset", "chef");
        await Frames(5);
    }

    async Task Tutorial()
    {
        await Shape(Wide);
        var manager = SingletonMonoBehaviour<GlobalManager>.Instance;
        Work.playMission = GAMEINFO_MIS.GAMEINFO_MIS_TUTORIAL;
        Work.LoadMissionData();
        manager.gYm_Game2dInit();
        IEnumerator Load() { yield return manager.StartCoroutine(manager.LoadSinglePlayerGame(true)); yield return SceneManager.UnloadSceneAsync("UI_MainMenu"); }
        manager.StartCoroutine(Load());
        static TutorialJoypad Slot() => U.Object.FindObjectsOfType<TutorialJoypad>().FirstOrDefault(j => j.isActiveAndEnabled && j.status.Length > 0 && j.status[0].imgLStick != null);
        static float Page(U.Transform t) { float alpha = 1; for (; t != null; t = t.parent) if (t.GetComponent<U.CanvasGroup>() is { } group) alpha *= group.alpha; return alpha; }
        await PressStart();
        await Until(() => Slot() is { } j && Page(j.transform) >= 1, "the tutorial's controller page", A, null, 200);
        await Frames(30);
        U.Vector2 Place(U.UI.Image image) { var s = Span(image); return new U.Vector2((s.Left + s.Right) / 2, (s.Bottom + s.Top) / 2); }
        U.Vector2 left = default, right = default, body = default;
        foreach (var size in new[] { Wide, Mac, Old, Ultra, Wide })
        {
            await Shape(size);
            var status = Slot().status[0];
            U.Vector2 l = Place(status.imgLStick), r = Place(status.imgRStick), b = Place(status.imgController1);
            if (left == default) (left, right, body) = (l, r, b);
            Check((l - left).magnitude < .2f && (r - right).magnitude < .2f && (b - body).magnitude < .2f, $"tutorial {Slot().name} {Name}: the caps are at {l} and {r}, the controller at {b} (at first {left}, {right}, {body})");
            if (size == Mac || size == Old) await Shot("tutorial");
            // A push moves a cap as far as in REROLL: 0.2 of the world's units.
            var rest = status.imgLStick.transform.position;
            pad.SetAxis(JoyAxis.LeftX, 1);
            await Frames(4);
            float push = (status.imgLStick.transform.position - rest).x;
            pad.SetAxis(JoyAxis.LeftX, 0);
            await Frames(4);
            Check(Math.Abs(push - .2f) < .002f && (Place(status.imgLStick) - l).magnitude < .05f, $"    a push moves the left cap {push:0.###}, and it comes back");
        }
    }
}
#else
namespace KatamariReroll.Tests;
public partial class TallPlayContract : Godot.Node { }
#endif
