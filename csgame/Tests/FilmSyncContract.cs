using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host;

namespace KatamariReroll.Tests;

/// A film's picture starts with its sound, however long the film took to load. The
/// sound starts at Play and runs in real time, so the film clock is compared with the
/// time since then. That only judges the film when the Mac itself kept time: on a busy
/// one a frame comes later than the delta Godot gives it. A film out of step after such
/// a stall is played again.
/// Uses the player's own REROLL:
///   KATAMARI_DATA=<REROLL>/katamari_Data
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/film_sync_contract.tscn
public partial class FilmSyncContract : Node
{
    const int First = 12, Last = 30; // steps after Play the clock is read at
    const double Stall = 25; // ms the Mac may be late by; the film may be 40 out of step
    const int Tries = 40;
    Func<Func<double>> play; // plays a film and returns its clock in seconds
    Func<double> clock;
    ulong played, stepped;
    int steps;
    double early, ahead;
    double held; // ms the frames after the film's first steps took beyond their deltas
    double stall; // the longest the Mac was late, in ms
    bool onKey;
    TaskCompletionSource done;

    // Films load and play from a script's _Process, as UIMoviePlayer does, or from
    // a key press, which comes before the frame's own delta is taken. The clock is
    // read after the film's own step.
    public override void _Process(double delta)
    {
        if (play != null)
        {
            if (onKey) Input.ParseInputEvent(new InputEventKey { Keycode = Key.Enter, Pressed = true });
            else Begin();
            return;
        }
        if (clock == null) return;
        steps++;
        ulong now = Time.GetTicksUsec();
        double step = (now - stepped) / 1000.0;
        stepped = now;
        // Past MaxStep the film goes by its sound, which a busy Mac's audio driver plays late.
        if (step > FilmPlayer.MaxStep * 1000) stall = Math.Max(stall, step);
        // The first steps may each be a thirtieth of a second long whatever their delta (FilmPlayer.FirstStep).
        if (steps >= First) held += step - delta * 1000;
        stall = Math.Max(stall, Math.Max(step - Math.Max(delta * 1000, 1000.0 / 30), Math.Abs(held)));
        if (steps != First && steps != Last) return;
        early = ahead;
        ahead = clock() * 1000 - (Time.GetTicksUsec() - played) / 1000.0;
        if (steps < Last) return;
        clock = null;
        done.SetResult();
    }

    public override void _Input(InputEvent e)
    {
        if (onKey && play != null && e is InputEventKey) Begin();
    }

    void Begin()
    {
        clock = play();
        played = stepped = Time.GetTicksUsec();
        play = null;
        steps = 0;
        held = 0;
        stall = 0; // a Start that takes long is the film's own doing, not the Mac's
    }

    async Task<bool> InStep(string what, Func<Func<double>> start, Action stop, bool key = false)
    {
        for (int tries = 1; ; tries++)
        {
            for (int i = 0; i < 10; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            done = new();
            onKey = key;
            play = start;
            await done.Task;
            stop();
            if (InStep() || stall <= Stall) break;
            GD.Print($"  again {what}: the Mac was {stall:0} ms late, the picture {early:0} ms, then {ahead:0} ms");
            if (tries == Tries) throw new Exception($"{what}: out of step and stalled in all {Tries} tries");
        }
        bool ok = InStep();
        GD.Print($"  {(ok ? "ok" : "FAIL")} {what}: picture ahead of the sound {early:0} ms, then {ahead:0} ms");
        return ok;
        bool InStep() => Math.Abs(early) < 40 && Math.Abs(ahead) < 40;
    }

    static void Expect(double actual, double expected, string what)
    {
        if (Math.Abs(actual - expected) > 1e-9) throw new Exception($"{what}: {actual}, expected {expected}");
    }

    public override async void _Ready()
    {
        ProcessPriority = 1000;
        AudioServer.SetBusMute(0, true);
        var movies = Path.Combine(System.Environment.GetEnvironmentVariable("KATAMARI_DATA") ?? throw new Exception("set KATAMARI_DATA"), "StreamingAssets", "Movies");
        var backend = new NativeMovieBackend(this, Path.Combine(OS.GetCacheDir(), "none"), movies);
        CriMana.Player.backend = backend;
        try
        {
            Expect(FilmPlayer.FirstStep(0, .217, .02), .02, "a load is left out");
            Expect(FilmPlayer.FirstStep(0, .19, .02), .02, "also from a delta shorter than the load");
            Expect(FilmPlayer.FirstStep(0, .267, .02), .02, "also from a delta Godot capped");
            Expect(FilmPlayer.FirstStep(.02, .001, .037), .017, "a step Godot held time back from keeps up");
            Expect(FilmPlayer.FirstStep(.03, .2, .02), 0, "never back");

            int failed = 0;
            CriMana.Player player = null;
            // Loads the film, waits until the load has taken `load` ms in all, and plays it.
            Func<Func<double>> Film(string stem, int load) => () =>
            {
                ulong begin = Time.GetTicksUsec();
                player = new CriMana.Player();
                if (!player.SetFile(null, $"Movies/{stem}.usm")) throw new Exception($"{stem} did not load");
                int rest = load - (int)((Time.GetTicksUsec() - begin) / 1000);
                if (rest > 0) Thread.Sleep(rest);
                player.Start();
                return () => player.GetTime() / 1e6;
            };
            Engine.MaxFps = 60;
            foreach (var stem in new[] { "op_movie_katamari_en", "event_op", "03", "20" })
            {
                if (!await InStep(stem, Film(stem, 0), () => player.Stop())) failed++;
            }
            foreach (int fps in new[] { 30, 45, 60, 120 })
            {
                Engine.MaxFps = fps;
                foreach (int load in new[] { 50, 200, 240, 250, 260, 300, 400, 440, 800 })
                {
                    if (!await InStep($"{fps} fps, {load} ms load", Film("03", load), () => player.Stop())) failed++;
                }
            }
            // The film theater opens its films itself, on a key press.
            Engine.MaxFps = 60;
            FilmPlayer direct = null;
            if (!await InStep("event_op without the movie backend", () =>
            {
                direct = FilmPlayer.Open(Path.Combine(movies, "event_op.usm"), false, 1f) ?? throw new Exception("event_op did not open");
                AddChild(direct);
                direct.Play();
                return () => direct.Position;
            }, () => { direct.Close(); direct.QueueFree(); }, true)) failed++;
            if (failed > 0) throw new Exception($"{failed} films start out of step with their sound");
            GD.Print("film-sync-contract: PASS");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PrintErr(e); GetTree().Quit(1); }
        finally { CriMana.Player.backend = null; backend.Dispose(); }
    }
}
