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

/// The Photo Album: with a new photo in hand, the first photo of the album that the cursor comes to sounds, as later
/// ones do. The new photo's place is switched off under the cursor, which has to leave it.
/// With all 12 places of the album taken, Cancel puts a new photo that was grabbed back into its place, also after an
/// exchange and back; nothing is lost and the page can be left. In Original REROLL Cancel does nothing then.
/// HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/photo_hover_contract.tscn -- --start-mission planet
public partial class PhotoHoverContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static T Field<T>(object of, string name) => (T)of.GetType().GetField(name, Any).GetValue(of);
    int checks, failures;

    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }

    static byte[] Picture(Color colour)
    {
        using var picture = Image.CreateEmpty(64, 36, false, Image.Format.Rgb8);
        picture.Fill(colour);
        return picture.SaveJpgToBuffer();
    }

    static void Photo(byte[][] photos, int[] sizes, char[][] dates, int at, Color colour)
    {
        var bytes = Picture(colour);
        Array.Copy(bytes, photos[at], bytes.Length);
        sizes[at] = bytes.Length;
        "261227".CopyTo(0, dates[at], 0, 6);
    }

    readonly Rewired.TouchGamepad pad = new();
    static bool Same(byte[] kept, byte[] picture) => kept.AsSpan(0, picture.Length).SequenceEqual(picture);

    async Task FullAlbum(string preset)
    {
        GameSettings.TrySet("preset", preset);
        var game = SingletonMonoBehaviour<GlobalWork>.Instance.siGame;
        for (int at = 0; at < 3; at++) game.newPhotoSize[at] = 0;
        Photo(game.newPhoto, game.newPhotoSize, game.newPhotoDate, 1, Colors.Red);
        for (int at = 0; at < 12; at++) Photo(game.memoryPhoto, game.memoryPhotoSize, game.memoryPhotoDate, at, Colors.Blue);
        await Open("UI_Collection_Memory");
        var page = SceneManager.GetActiveScene().GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<MemoryScene>(true)).First();
        var cursor = Field<U.RectTransform>(page, "_rectCursor");
        var held = Field<U.UI.Image>(page, "_image_attachPhoto");
        var back = Field<U.UI.Text>(page, "_text_guideBack");
        var fresh = Field<MemoryPoint[]>(page, "_memoryPointNews")[1];
        var album = Field<MemoryPoint[]>(page, "_memoryPoints");
        var word = Field<U.UI.Text>(page, "_text_guideSelect");
        string grab = word.text;
        async Task Select(MemoryPoint point)
        {
            cursor.position = point.transform.position;
            await Frames(10);
            if (page._memoryPointSelect != point) throw new Exception($"the cursor is not on {point.name}");
            typeof(MemoryScene).GetMethod("EditImage", Any).Invoke(page, null);
            await Frames(4);
        }
        async Task Cancel()
        {
            pad.SetButton(JoyButton.B, true); await Frames(3);
            pad.SetButton(JoyButton.B, false); pad.EndFrame(); await Frames(30);
        }
        bool chef = preset == "chef";
        Check(back.color == U.Color.white, $"{preset}, all 12 places taken: \"Back\" is lit");
        await Select(fresh);
        if (!held.enabled || fresh.gameObject.activeSelf) throw new Exception("the new photo is not in hand");
        Check(back.color == U.Color.white == chef, $"    the new photo in hand: \"Back\" is {(chef ? "still lit" : "grey")}");
        // What the closing window's save would keep of it all (PhotoAlbum.Kept).
        bool Saved(int at = -1)
        {
            var kept = PhotoAlbum.Kept(page);
            int[] there = Enumerable.Range(0, 3).Where(i => kept?.newPhotoSize[i] > 0).ToArray();
            return there.Length == 1 && (at < 0 || there[0] == at) && Same(kept.newPhoto[there[0]], Picture(Colors.Red))
                && Enumerable.Range(0, 12).All(i => Same(kept.memoryPhoto[i], Picture(Colors.Blue)) && kept.memoryPhotoSize[i] == Picture(Colors.Blue).Length);
        }
        Check(Saved(), "    the window closed now: the save has it once, and the album's 12");
        // The fire's question takes the page's controls away, and Cancel is its answer first.
        int errors = 0;
        void Count(string message, string trace, U.LogType type) { if (type is U.LogType.Error or U.LogType.Exception) errors++; }
        U.Application.logMessageReceived += Count;
        var fire = SceneManager.GetActiveScene().GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<MemoryPoint>(true)).First(p => p.IsDeleter());
        var question = Field<UIDialogYesNo2>(page, "_uiDialogYesNo_delete").gameObject;
        cursor.position = fire.transform.position;
        await Frames(10);
        pad.SetButton(JoyButton.A, true); await Frames(3);
        pad.SetButton(JoyButton.A, false); pad.EndFrame(); await Frames(30);
        if (!question.activeInHierarchy) throw new Exception("the fire asks nothing");
        await Cancel();
        U.Application.logMessageReceived -= Count;
        Check(!question.activeInHierarchy && held.enabled && !fresh.gameObject.activeSelf, "    Cancel at the fire's question: the photo is still in hand");
        Check(errors == 0, $"    {errors} errors");
        cursor.position = new U.Vector3(0, 10000, 0); await Frames(10);
        await Cancel();
        Check(SceneManager.GetActiveScene().name == "UI_Collection_Memory", "    Cancel stays on the page");
        Check(held.enabled != chef && fresh.gameObject.activeSelf == chef && fresh.IsEmpty() != chef, chef ? "    and puts it back" : "    and does nothing");
        if (chef)
        {
            Check(word.text == grab && back.color == U.Color.white, $"    the page says \"{word.text}\" again");
            Check(Saved(1), "    the window closed now: the save has it in its place");
            await Select(fresh);
            Check(held.enabled, "    it can be grabbed again");
        }
        await Select(album[4]);
        Check(held.enabled && back.color != U.Color.white, "    exchanged for one of the album: \"Back\" is grey");
        await Cancel();
        Check(held.enabled && !fresh.gameObject.activeSelf, "    and Cancel does nothing");
        await Select(album[4]);
        await Cancel();
        Check(held.enabled != chef, $"    exchanged back, Cancel {(chef ? "puts the new one back" : "does nothing")}");
        Check(Saved(chef ? 1 : -1), "    the window closed now: the save has all 13");
        if (!chef) { await Open("UI_Collection_Top"); return; }
        // Once it hangs in the album it is a photo of the album.
        album[7].SetPhotoImage(null, string.Empty);
        await Select(fresh);
        await Select(album[7]);
        if (held.enabled) throw new Exception("the new photo is not in the empty place");
        cursor.position = new U.Vector3(0, 10000, 0); await Frames(10);
        await Select(album[7]);
        Check(held.enabled && back.color != U.Color.white, "    put in the album and grabbed there: \"Back\" is grey");
        await Cancel();
        Check(held.enabled && !fresh.gameObject.activeSelf, "    and Cancel does nothing");
        // Back to where the check began.
        await Open("UI_Collection_Top");
        await Open("UI_Collection_Memory");
        page = SceneManager.GetActiveScene().GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<MemoryScene>(true)).First();
        cursor = Field<U.RectTransform>(page, "_rectCursor");
        await Select(Field<MemoryPoint[]>(page, "_memoryPointNews")[1]);
        await Cancel();
        await Cancel();
        for (int i = 0; SceneManager.GetActiveScene().name != "UI_Collection_Top" && i < 3000; i++) await Frames(1);
        Check(SceneManager.GetActiveScene().name == "UI_Collection_Top", "    then Cancel leaves the page");
        Check(Same(game.newPhoto[1], Picture(Colors.Red)) && game.newPhotoSize[1] == Picture(Colors.Red).Length && new string(game.newPhotoDate[1]) == "261227", "    the new photo is kept");
        Check(Enumerable.Range(0, 12).All(at => Same(game.memoryPhoto[at], Picture(Colors.Blue)) && game.memoryPhotoSize[at] == Picture(Colors.Blue).Length), "    and the album's 12");
        await Frames(30);
    }

    async Task Open(string scene)
    {
        SceneManager.LoadScene(scene);
        await Frames(5);
        for (int i = 0; SceneManager.GetActiveScene().name != scene && i < 3000; i++) await Frames(1);
        await Frames(30);
    }

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english","autosave":false,"autoload":false}""");
            WindowService.AllowFullscreen = false;
            AutoloadTitle.Focused = () => true;
            AddChild(new UnityHost());
            U.Time.captureFramerate = 60;
            Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
            for (int i = 0; !SceneManager.GetSceneByName("UI_MainMenu").isLoaded && i < 6000; i++) await Frames(1);
            await Frames(60);
            var sound = SingletonMonoBehaviour<SoundController>.Instance;
            var sources = Field<System.Collections.Generic.List<System.Collections.Generic.List<U.AudioSource>>>(sound, "audioSource")[(int)SoundController.eChannel.SE];
            var hover = Field<SoundData>(sound, "soundData").GetClip(SoundData.eClipGroup.SELECT, 11);
            if (hover == null) throw new Exception("no hover sound");

            foreach (var preset in new[] { "chef", "original" })
            {
                GameSettings.TrySet("preset", preset);
                var game = SingletonMonoBehaviour<GlobalWork>.Instance.siGame;
                Photo(game.newPhoto, game.newPhotoSize, game.newPhotoDate, 0, Colors.Red);
                foreach (int at in new[] { 0, 1 }) Photo(game.memoryPhoto, game.memoryPhotoSize, game.memoryPhotoDate, at, Colors.Blue);
                SceneManager.LoadScene("UI_Collection_Memory");
                await Frames(5);
                for (int i = 0; SceneManager.GetActiveScene().name != "UI_Collection_Memory" && i < 3000; i++) await Frames(1);
                await Frames(30);
                var page = SceneManager.GetActiveScene().GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<MemoryScene>(true)).First();
                var cursor = Field<U.RectTransform>(page, "_rectCursor");
                var fresh = Field<MemoryPoint[]>(page, "_memoryPointNews")[0];
                var album = Field<MemoryPoint[]>(page, "_memoryPoints");

                // Sounds of this step only.
                async Task<bool> Hover(MemoryPoint point)
                {
                    foreach (var source in sources) source.clip = null;
                    cursor.position = point.transform.position;
                    await Frames(10);
                    if (page._memoryPointSelect != point) throw new Exception($"the cursor is not on {point.name}");
                    return sources.Any(s => s.clip == hover);
                }
                void Press() => typeof(MemoryScene).GetMethod("EditImage", Any).Invoke(page, null);

                Check(await Hover(fresh), $"{preset}: the new photo sounds");
                Press();
                Check(!fresh.gameObject.activeSelf, "    in hand, its place is gone");
                await Frames(4);
                Check(page._memoryPointSelect == null, "    and nothing is under the cursor");
                Press();
                Check(Field<U.UI.Image>(page, "_image_attachPhoto").enabled, "    a second press there changes nothing");
                Check(await Hover(album[0]), "    the first album photo it comes to sounds");
                foreach (var source in sources) source.clip = null;
                await Frames(10);
                Check(!sources.Any(s => s.clip == hover), "    once");
                cursor.position = new U.Vector3(0, 10000, 0); await Frames(10);
                Check(await Hover(album[1]), "    and the next one");
                Press();
                await Frames(4);
                Check(!album[1].IsEmpty() && Field<U.UI.Image>(page, "_image_attachPhoto").enabled, "    the two photos change places");
                SceneManager.LoadScene("UI_Collection_Top");
                await Frames(5);
                for (int i = 0; SceneManager.GetActiveScene().name != "UI_Collection_Top" && i < 3000; i++) await Frames(1);
                await Frames(30);
            }
            await FullAlbum("chef");
            await FullAlbum("original");
            if (failures == 0) GD.Print($"photo-hover-contract: PASS {checks}");
            else { GD.PrintErr($"photo-hover-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("photo-hover-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }
}
#else
namespace KatamariReroll.Tests;
public partial class PhotoHoverContract : Godot.Node { }
#endif
