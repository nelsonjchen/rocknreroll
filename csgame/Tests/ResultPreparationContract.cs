using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Godot;
using KatamariReroll.Data;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// GameManager prepares Select and Result2 when a mission starts. Result2 has
/// no owner (Select replaces GameMain before asking for it), so it lives as
/// long as Select's preparation or scene. Headless, authored fixture scenes:
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/result_preparation_contract.tscn
/// - Quitting the mission to the planet retires both preparations: no staged
///   transition holds the low-latency GC mode and Result2 isn't kept resident.
/// - A cleared mission keeps Result2 through Select and uses it.
/// - During play neither preparation is a staged transition: Select belongs to
///   GameManager and Result2 waits for Select.
public partial class ResultPreparationContract : Node
{
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); GD.Print("  ok " + label); }

    const string GameMain = "level0", Select = "level1", Result2 = "level2";

    static string Scene(string name, string root) => """
{"name":"NAME","externals":[],"objects":[
 {"id":"1","c":1,"t":"GameObject","d":{"m_Name":"ROOT","m_Layer":0,"m_IsActive":true,"m_Component":[{"component":{"m_FileID":0,"m_PathID":2}}]}},
 {"id":"2","c":4,"t":"Transform","d":{"m_GameObject":{"m_FileID":0,"m_PathID":1},"m_Father":{"m_FileID":0,"m_PathID":0},"m_Children":[],"m_LocalPosition":{"x":0,"y":0,"z":0},"m_LocalRotation":{"x":0,"y":0,"z":0,"w":1},"m_LocalScale":{"x":1,"y":1,"z":1}}}
]}
""".Replace("NAME", name).Replace("ROOT", root);

    public override void _Ready()
    {
        var scratch = Path.Combine(Path.GetTempPath(), "rocknreroll-result-preparation-" + Guid.NewGuid().ToString("N"));
        try
        {
            var names = new[] { "GameMain", "Select", "Result2", "UI_MainMenu" };
            Directory.CreateDirectory(Path.Combine(scratch, "g"));
            File.WriteAllText(Path.Combine(scratch, "index.json"),
                "{\"sources\":{\"fixture\":{\"group\":\"g\",\"files\":[" + string.Join(",", names.Select((_, i) => $"\"level{i}\"")) + "]}}}");
            using (var compressor = new ZstdSharp.Compressor())
                for (int i = 0; i < names.Length; i++)
                    File.WriteAllBytes(Path.Combine(scratch, "g", $"level{i}.json.zst"),
                        compressor.Wrap(Encoding.UTF8.GetBytes(Scene("level" + i, names[i] + " root"))).ToArray());
            var store = new DumpStore(scratch);
            var source = new DumpSceneSource(store, new UnityLoader(store));
            SceneManager.source = source;
            SceneManager.SetBuildScenes(names.Select(n => $"Assets/{n}.unity").ToArray());

            // Pause → quit to the planet.
            StartMission(source);
            Load("UI_MainMenu");
            Pump(() => !source.IsPreparing(Result2));
            Check(!source.IsPreparing(Select) && !source.IsPreparing(Result2), "Quitting the mission retires Select's and Result2's preparations");
            Check(!source.HasStagedTransition(), "No staged transition is left to hold the scene-transition GC mode");
            Check(!store.IsLoadingOrLoaded(Result2), "Result2's parsed file isn't kept for the planet visit");

            // Clear → Select → Result2.
            StartMission(source);
            Check(source.HasStagedTransition(opening: Select), "Building Select counts Result2's preparation, so a clear starts the scene-transition GC mode");
            Load("Select");
            Check(!source.IsPreparing(Select) && SceneManager.GetSceneByName("Select").isLoaded, "Select uses its preparation");
            for (int frame = 0; frame < 20; frame++) { SceneManager.ProcessPending(); Thread.Sleep(2); }
            Check(source.IsPreparing(Result2) && source.HasStagedTransition(), "Result2 stays prepared while Select is open, after GameMain's owner is gone");
            Load("Result2");
            var result = SceneManager.GetSceneByName("Result2");
            Check(!source.IsPreparing(Result2) && result.isLoaded &&
                result.GetRootGameObjects().Select(r => r.name).SequenceEqual(new[] { "Result2 root" }), "Result2 loads from its preparation");
            Pump(() => !source.HasStagedTransition());
            Check(!source.HasStagedTransition(), "Nothing stays staged after the result");

            GD.Print($"ResultPreparationContract PASS {checks}");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
        finally { try { Directory.Delete(scratch, true); } catch { } }
    }

    void StartMission(DumpSceneSource source)
    {
        Load("GameMain");
        var gameMain = SceneManager.GetSceneByName("GameMain");
        Check(gameMain.isLoaded && SceneManager.GetActiveScene() == gameMain, "GameMain loads");
        // An inactive holder keeps GameManager's Awake/Start out of the fixture.
        var holder = new U.GameObject("GameManager holder");
        holder.SetActive(false);
        var owner = holder.AddComponent<GameManager>();
        Check(holder.scene == gameMain, "GameManager lives in GameMain");
        DumpSceneSource.PrepareResult(owner);
        Check(source.IsPreparing(Select) && source.IsPreparing(Result2), "Starting a mission prepares Select and Result2");
        // Result2 joins the handoff only once Select is open. Counted from the
        // start, it let a large release during play (or a mission started while
        // the last one's Select read still ran) hold the low-latency GC mode.
        Check(!source.HasStagedTransition(), "During play, Result2's preparation is not a staged transition");
        // Let both reads finish so retirement isn't waiting on a worker.
        for (int frame = 0; frame < 50; frame++) { SceneManager.ProcessPending(); Thread.Sleep(5); }
    }

    void Load(string name)
    {
        var op = SceneManager.LoadSceneAsync(name);
        Pump(() => op.isDone);
        Check(op.isDone && SceneManager.GetSceneByName(name).isLoaded, name + " finishes loading");
    }

    static void Pump(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!done() && DateTime.UtcNow < deadline)
        {
            SceneManager.ProcessPending();
            Thread.Sleep(2);
        }
    }
}
