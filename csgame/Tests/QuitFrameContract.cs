#if !RECOVERED_ALC // runs REROLL's own code, which the names-only stub leaves out
using System;
using System.IO;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The frame in which the game quits ends without an error, in both presets. REROLL's singletons are null from the
/// quit on, while IsGenerated() still says yes. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/quit_frame_contract.tscn
public partial class QuitFrameContract : Node
{
    sealed partial class Errors : Logger
    {
        public int Count;
        public override void _LogError(string function, string file, int line, string code, string rationale, bool editorNotify, int errorType, Godot.Collections.Array<ScriptBacktrace> backtraces)
        {
            if ((ErrorType)errorType != ErrorType.Warning) System.Threading.Interlocked.Increment(ref Count);
        }
        public override void _LogMessage(string message, bool error) { if (error) System.Threading.Interlocked.Increment(ref Count); }
    }

    sealed class Quits : U.MonoBehaviour
    {
        public bool Done;
        void Update() { if (!Done) { Done = true; U.Lifecycle.Quit(); } } // what Application.Quit does before it ends the program
    }

    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }

    public override async void _Ready()
    {
        int code = 1;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english","autosave":false,"autoload":false,"sound":false}""");
            WindowService.AllowFullscreen = false;
            AddChild(new UnityHost());
            for (var clock = System.Diagnostics.Stopwatch.StartNew(); SceneManager.GetActiveScene().name != "Title2" || EventSystem.current == null; await Frames(1))
                if (clock.Elapsed.TotalSeconds > 60) throw new Exception("never reached the title");
            await Frames(60);
            using var errors = new Errors();
            OS.AddLogger(errors);
            await Frames(30);
            int before = errors.Count;
            var quits = new U.GameObject("Quits").AddComponent<Quits>();
            while (!quits.Done) await Frames(1); // the signal comes before a frame's work: this ends with the quit's frame whole
            OS.RemoveLogger(errors);
            bool gone = SingletonMonoBehaviour<GlobalWork>.IsGenerated() && SingletonMonoBehaviour<GlobalWork>.Instance is null;
            int logged = errors.Count - before;
            code = gone && before == 0 && logged == 0 ? 0 : 1;
            GD.Print($"quit-frame-contract: {(code == 0 ? "PASS" : "FAIL")} the singletons {(gone ? "are" : "are NOT")} gone, {before} errors before the quit, {logged} in its frame");
        }
        catch (Exception e) { GD.PrintErr("quit-frame-contract: FAIL " + e); }
        GetTree().Quit(code);
    }
}
#else
namespace KatamariReroll.Tests;
public partial class QuitFrameContract : Godot.Node { }
#endif
