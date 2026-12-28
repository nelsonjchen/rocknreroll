using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host;

namespace KatamariReroll.Tests;

/// After the game stood still during a film, the picture is where the sound is, which ran on. Godot gives a frame at
/// most about 0.3 s, however long it took. The stall comes before the film's own step of a frame, or after it.
/// Uses the player's own REROLL:
///   KATAMARI_DATA=<REROLL>/katamari_Data
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/film_stall_contract.tscn
public partial class FilmStallContract : Node
{
    int sleep;

    public override void _Process(double delta)
    {
        if (sleep == 0) return;
        Thread.Sleep(sleep);
        sleep = 0;
    }

    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }

    public override async void _Ready()
    {
        FilmPlayer film = null;
        try
        {
            AudioServer.SetBusMute(0, true);
            Engine.MaxFps = 60;
            var movies = Path.Combine(System.Environment.GetEnvironmentVariable("KATAMARI_DATA") ?? throw new Exception("set KATAMARI_DATA"), "StreamingAssets", "Movies");
            int failed = 0, checks = 0;
            foreach (bool before in new[] { true, false })
                foreach (int stall in new[] { 400, 1000, 2000 })
                {
                    film = FilmPlayer.Open(Path.Combine(movies, "event_op.usm"), false, 1f) ?? throw new Exception("event_op did not open");
                    AddChild(film);
                    ProcessPriority = before ? -1000 : 1000;
                    var sound = film.GetNode<AudioStreamPlayer>("FilmAudio");
                    film.Play();
                    // Twice in the same film: a lag would add up.
                    for (int time = 1; time <= 2; time++)
                    {
                        await Frames(60);
                        double was = film.Position - sound.GetPlaybackPosition(), at = film.Position;
                        sleep = stall;
                        await Frames(30);
                        double apart = film.Position - sound.GetPlaybackPosition();
                        bool ok = Math.Abs(apart) < .15 && film.Position > at + stall / 1000.0;
                        checks++;
                        if (!ok) failed++;
                        GD.Print($"  {(ok ? "ok" : "NOT")} {stall} ms {(before ? "before" : "after")} the film's step, time {time}: the picture is {apart * 1000:0} ms from the sound ({was * 1000:0} before)");
                    }
                    film.Close(); film.QueueFree(); film = null;
                }
            if (failed > 0) throw new Exception($"{failed} of {checks}: the picture stays behind its sound");
            GD.Print($"film-stall-contract: PASS {checks}");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PrintErr("film-stall-contract: FAIL " + e); film?.Close(); GetTree().Quit(1); }
    }
}
