using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Import;

namespace KatamariReroll.Tests;

/// The US dub's retimed films (headless): FilmPlayer with a frame order shows,
/// at every presentation frame, exactly the REROLL source frame the order
/// names, and ends after the last one. Also the film failure paths spec/films.qnt
/// checks: the clock after a suspend waits for audio that stopped with the app,
/// an audio track that throws while decoding plays the film silent instead of
/// failing the load, and a US dub whose track can't be read after its check
/// plays REROLL's own track with REROLL's timing. Uses the player's own REROLL
/// and a US films import:
///   KATAMARI_US_FILMS=<game-data>/us/films KATAMARI_DATA=<REROLL>/katamari_Data
///   Godot --headless --path csgame res://Tests/film_retime_contract.tscn
public partial class FilmRetimeContract : Node
{
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); }
    // The failure paths report every check before failing.
    readonly List<string> failed = new();
    void Expect(bool condition, string label) { checks++; if (!condition) { failed.Add(label); GD.PrintErr($"  FAIL {label}"); } }

    static string Hash(byte[] pixels) => Convert.ToHexString(SHA256.HashData(pixels));

    public override async void _Ready()
    {
        try
        {
            var films = System.Environment.GetEnvironmentVariable("KATAMARI_US_FILMS") ?? throw new Exception("set KATAMARI_US_FILMS");
            var movies = Path.Combine(System.Environment.GetEnvironmentVariable("KATAMARI_DATA") ?? throw new Exception("set KATAMARI_DATA"), "StreamingAssets", "Movies");
            var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(films, UsFilms.ManifestName)))["films"].AsObject();
            int retimed = 0;
            foreach (var (stem, node) in manifest)
            {
                var film = UsFilms.Parse(stem, node.AsObject());
                if (film.Frames == null) continue;
                retimed++;
                var usm = Path.Combine(movies, stem + ".usm");
                // Every source frame, decoded straight through.
                var source = new List<string>();
                using (var decoder = FilmDecoder.Open(usm))
                {
                    var pixels = new byte[decoder.Width * decoder.Height * 4];
                    pixels.AsSpan().Fill(0xFF);
                    while (decoder.Decode(pixels, out _) == 1) source.Add(Hash(pixels));
                }
                var player = FilmPlayer.Open(usm, false, 0f, Task.FromResult<AudioStreamWav>(null), film.Frames);
                AddChild(player);
                player.Play();
                // The steps below are made by hand, past the ones that follow real time.
                player.SetProcess(false);
                for (ulong played = Engine.GetProcessFrames(); Engine.GetProcessFrames() <= played + 10;) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                const double step = 1.0 / 30;
                for (int i = 0; i < film.Frames.Length; i++)
                {
                    Step(player, i == 0 ? step / 2 : step);
                    player.UploadPending();
                    Check(player.Frame != null && Hash(player.Frame.GetData()) == source[film.Frames[i]],
                          $"{stem}: presentation frame {i} shows source frame {film.Frames[i]}");
                }
                Check(!player.Ended, $"{stem}: still playing on its last frame");
                Step(player, step);
                Check(player.Ended && !player.Damaged, $"{stem}: ends after {film.Frames.Length} frames");
                GD.Print($"  ok {stem}: {film.Frames.Length} frames from {source.Count} source frames");
                player.QueueFree();
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            Check(retimed > 0, "the import has retimed films");
            FilmClock();
            await FailurePaths(films, movies, manifest);
            if (failed.Count > 0) throw new Exception($"{failed.Count} failure-path checks failed");
            GD.Print($"film-retime-contract: PASS {checks}");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PrintErr(e); GetTree().Quit(1); }
    }

    // One step of the film, once the decode worker has the frames for it: the picture
    // must be right then, however slow the Mac is.
    static void Step(FilmPlayer player, double step)
    {
        double to = player.Position + step;
        if (!SpinWait.SpinUntil(() => player.Decoded(to), 30_000)) throw new Exception($"the film's worker never reached {to:0.000} s");
        player._Process(step);
    }

    void FilmClock()
    {
        Expect(FilmPlayer.Advance(1, 1.0 / 60, null) == 1 + 1.0 / 60, "ordinary frames advance by delta");
        Expect(FilmPlayer.Advance(1, .2, 9) == 1.2, "hitches under MaxStep are untouched");
        Expect(FilmPlayer.Advance(1, 30, null) == 1 + FilmPlayer.MaxStep, "a suspension without audio steps MaxStep");
        Expect(Math.Abs(FilmPlayer.Advance(1, 30, 1.02) - 1.02) < 1.0 / 30,
              "after a suspension the picture stays within a frame of audio that stopped with the app");
        Expect(FilmPlayer.Advance(2, 30, 1.5) == 2, "the picture never steps back to audio behind it");
        Expect(FilmPlayer.Advance(1, 1, 1.9) == 1.9, "a stall while audio played: the picture catches up");
        Expect(FilmPlayer.Advance(1, 1, 5) == 2, "never past the delta");
    }

    async System.Threading.Tasks.Task FailurePaths(string films, string movies, JsonObject manifest)
    {
        var usm = Path.Combine(movies, "23.usm");
        // REROLL's own track throwing something other than an I/O error (a damaged ADX
        // header: a negative sample count is an OverflowException) plays the film silent.
        FilmPlayer silent = null;
        try
        {
            silent = FilmPlayer.Open(FilmDecoder.Open(usm), usm, false, 0f,
                Task.FromException<AudioStreamWav>(new OverflowException("damaged ADX header")), null);
        }
        catch (OverflowException) { }
        Expect(silent != null && silent.GetNodeOrNull("FilmAudio") == null, "a film whose track throws opens without sound");
        silent?.Close();
        silent?.Free();

        // A US dub that passes its check but can't be decoded (a damaged manifest's
        // sample count) plays REROLL's own track and timing, not a silent retimed film.
        var root = Path.Combine(OS.GetCacheDir(), $"film-contract-{System.Environment.ProcessId}");
        var movieRoot = Path.Combine(root, "game", "reroll", "movies");
        var usFilms = Path.Combine(root, "game", "us", "films");
        Directory.CreateDirectory(movieRoot);
        Directory.CreateDirectory(usFilms);
        var entry = manifest["23"].DeepClone().AsObject();
        Expect(entry["frames"] is JsonArray, "film 23 is retimed in the import");
        entry["output_samples"] = -1;
        File.Copy(Path.Combine(films, "23.sshd"), Path.Combine(usFilms, "23.sshd"), true);
        File.WriteAllText(Path.Combine(usFilms, UsFilms.ManifestName),
            new JsonObject { ["format_version"] = UsFilms.FormatVersion, ["films"] = new JsonObject { ["23"] = entry } }.ToJsonString());
        Expect(KatamariReroll.Host.UsMode.MovieSelection.SelectFilm(movieRoot, usm, "23", true, out _) != null, "the damaged dub passes its check");
        var oldUser = UnityEngine.Application.UserRoot;
        UnityEngine.Application.UserRoot = Path.Combine(root, "user");
        var backend = new NativeMovieBackend(this, movieRoot, movies);
        try
        {
            KatamariReroll.Platform.GameSettings.Set("usDub", true);
            var player = new CriMana.Player();
            CriMana.Player.backend = backend;
            bool loaded = false;
            try { loaded = player.SetFile(null, "Movies/23.usm"); }
            catch (OverflowException e) { GD.Print($"  load threw: {e.Message}"); }
            Expect(loaded, "a dub that can't be decoded still loads the film");
            FilmPlayer film = null;
            foreach (var child in GetChildren()) if (child is FilmPlayer f) film = f;
            var own = FilmPlayer.ReadAudio(usm);
            Expect(film != null && !film.Retimed, "the film keeps REROLL's timing");
            Expect(film != null && film.GetNodeOrNull<AudioStreamPlayer>("FilmAudio")?.Stream is AudioStreamWav wav && wav.Data.Length == own.Data.Length,
                  "and plays REROLL's own track");
            player.Stop();
        }
        finally
        {
            CriMana.Player.backend = null;
            backend.Dispose();
            UnityEngine.Application.UserRoot = oldUser;
            Directory.Delete(root, true);
        }
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        GD.Print("  ok failure paths");
    }
}
