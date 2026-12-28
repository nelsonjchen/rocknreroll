#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Host.Render;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The film after the tutorial's last lesson starts out of the black, without a white frame, in a game that never
/// showed the Home Planet's menu (whose picture the film's place still holds). In a window: it reads what is drawn.
public partial class FilmStartContract : Node
{
    // Drawn by hand: the engine leaves out the frames of a covered window.
    async Task Drawn() { await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); RenderingServer.ForceDraw(); }

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            AudioServer.SetBusMute(0, true);
            KatamariReroll.Platform.WindowService.AllowFullscreen = false;
            var args = OS.GetCmdlineUserArgs();
            string output = args.SkipWhile(a => a != "--capture-title").Skip(1).FirstOrDefault();
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english"}""");
            U.Application.UserRoot = user;
            AddChild(new UnityHost());
            var clock = System.Diagnostics.Stopwatch.StartNew();
            void Late(string what) { if (clock.Elapsed.TotalSeconds > 60) throw new Exception("never: " + what); }
            while (SceneManager.GetActiveScene().name != "Title2") { await Drawn(); Late("Title2"); }
            // The opening film's picture is tinted black instead: it covers the planet behind it until the film starts.
            string report = "", wrong = "";
            foreach (var scene in new[] { "GoTutorialB", "Title3" })
            {
                clock.Restart();
                SceneManager.LoadScene(scene);
                U.UI.RawImage picture = null;
                while (SceneManager.GetActiveScene().name != scene || !(picture = U.Object.FindObjectsOfType<U.UI.RawImage>().FirstOrDefault(i => i.name == "RawImage_movie"))) { await Drawn(); Late(scene); }
                int waiting = 0, light = 0, film = 0;
                for (int frame = 0; film < 8; frame++, Late("the film of " + scene))
                {
                    await Drawn();
                    if (!picture) throw new Exception($"{scene}: the film's scene is gone");
                    bool shown = picture.texture?.name == "MovieFrame";
                    if (shown) film++; else if (picture.enabled) waiting++; else continue;
                    using var shot = ViewportImage.Read(GetViewport());
                    if (output != null) shot.SavePng(Path.Combine(output, $"{scene}-{frame:000}{(shown ? "" : "-waiting")}.png"));
                    if (shown) continue;
                    float most = 0;
                    for (int y = 1; y < 8; y++) for (int x = 1; x < 8; x++) most = Math.Max(most, shot.GetPixel(shot.GetWidth() * x / 8, shot.GetHeight() * y / 8).Luminance);
                    if (most > .1f) light++;
                }
                if (waiting == 0) wrong += $"{scene}: no frame waited for the film, nothing was tested; ";
                if (light > 0) wrong += $"{scene}: {light} of {waiting} frames before the film's first are not black; ";
                report += $"{scene} {waiting} black frames before the film; ";
            }
            if (wrong != "") throw new Exception(wrong);
            GD.Print("film-start-contract: PASS " + report);
        }
        catch (Exception e) { GD.PrintErr("film-start-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }
}
#else
namespace KatamariReroll.Tests;
public partial class FilmStartContract : Godot.Node { }
#endif
