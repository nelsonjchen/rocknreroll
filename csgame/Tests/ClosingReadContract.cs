using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Data;
using UnityEngine.SceneManagement;

namespace KatamariReroll.Tests;

/// The game closes while a scene is still read ahead, and that reader asks the engine for a picture's pixels. Only the
/// main thread hands those over, and it was waiting for the reader (DumpSceneSource.FinishReads): the game never ended.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/closing_read_contract.tscn
/// Without the repair it says so after 10 s and ends itself.
public partial class ClosingReadContract : Node
{
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); GD.Print("  ok " + label); }

    public override void _Ready()
    {
        var root = Directory.CreateTempSubdirectory("rocknreroll-closing-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "index.json"), """{"sources":{}}""");
            var store = new DumpStore(root);
            var source = new DumpSceneSource(store, new UnityLoader(store));
            SceneManager.source = source;
            var reads = (List<Task>)typeof(DumpSceneSource).GetField("reads", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(source);

            using var picture = Image.CreateEmpty(64, 32, false, Image.Format.Rgba8);
            using var texture = ImageTexture.CreateFromImage(picture);
            int widths = 0;
            // Twice: a reader that was answered may ask again.
            var reader = Task.Run(() => { for (int i = 0; i < 2; i++) { using var pixels = texture.GetImage(); widths += pixels.GetWidth(); } });
            reads.Add(reader);
            Thread.Sleep(500); // long enough for the reader to ask; this thread answers nothing meanwhile
            Check(!reader.IsCompleted && widths == 0, "A reader that asks for a picture's pixels waits for the main thread");

            // Only another thread can report a wait without end, and only the process's end gets out of it.
            using (new System.Threading.Timer(_ =>
            {
                Console.Error.WriteLine("ClosingReadContract FAIL the game never ends: the reader and the main thread wait for each other");
                System.Diagnostics.Process.GetCurrentProcess().Kill();
            }, null, 10_000, Timeout.Infinite))
                DumpSceneSource.FinishReads();
            Check(reader.IsCompletedSuccessfully && widths == 128, "Closing answers it, and goes on only when the reader has ended");
            Check(reads.Count == 0 && ScenePrefetch.Closing, "Nothing more is read");
            GD.Print($"ClosingReadContract PASS {checks} checks");
            GetTree().Quit(0);
        }
        catch (Exception error) { GD.PrintErr("ClosingReadContract FAIL " + error); GetTree().Quit(1); }
        finally { ScenePrefetch.Closing = false; SceneManager.source = null; Directory.Delete(root, true); }
    }
}
