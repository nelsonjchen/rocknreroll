#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Yes/No questions with mouse and keyboard together (Host/QuestionKeys): Enter gives the lit answer, not the one
/// the mouse was last pressed on. Headless, with the game itself; HOME must be a scratch folder. REROLL's two
/// question scripts run on their own answers at the title, and so does the results' Create Star / Create Stardust.
public partial class QuestionKeysContract : Node
{
    const BindingFlags Inside = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    int checks;
    async Task Gives(string wanted, Type type, string actions, string label, bool enter = true)
    {
        var answer = await Ask(type, actions, enter);
        Check(answer == wanted, $"{type.Name}: {label} ({answer ?? "no answer"})");
    }
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); GD.Print("  ok " + label); }
    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english"}""");
            Engine.MaxFps = 60; // headless frames are too short for a press otherwise
            AddChild(new UnityHost());
            for (var clock = System.Diagnostics.Stopwatch.StartNew(); SceneManager.GetActiveScene().name != "Title2" || EventSystem.current == null; await Frames(1))
                if (clock.Elapsed.TotalSeconds > 60) throw new Exception("never reached the title");
            // The title itself would take the keys too, and go on to a new game.
            foreach (var root in SceneManager.GetActiveScene().GetRootGameObjects())
                if (root.GetComponentInChildren<EventSystem>(true) == null) root.SetActive(false);
                else foreach (var script in root.GetComponentsInChildren<U.MonoBehaviour>(true)) if (script is not (EventSystem or BaseInputModule)) { script.StopAllCoroutines(); script.enabled = false; }
            await Frames(30);
            foreach (var type in new[] { typeof(UIDialogYesNo), typeof(UIDialogYesNo2) })
            {
                GameSettings.Set("preset", "chef");
                await Gives("No", type, "", "Enter gives the lit No");
                await Gives("No", type, "press", "and after the mouse was pressed on Yes and let go elsewhere");
                await Gives("No", type, "click Left", "and after a click on Yes and Left");
                await Gives("Yes", type, "click", "a click on Yes lights it, and Enter gives it");
                await Gives("Yes", type, "click click", "two clicks give it too", enter: false);
                GameSettings.Set("preset", "original");
                await Gives("Yes", type, "press", "Original REROLL keeps REROLL's answer");
            }
            GameSettings.Set("preset", "chef");
            await Makes("Stardust", "Star Left", "a click on Star, Left and Enter");
            await Makes("Star", "Stardust Right", "a click on Stardust, Right and Enter");
            await Makes("Star", "Star", "a click on Star and Enter");
            await Makes("Stardust", "Stardust", "a click on Stardust and Enter");
            GameSettings.Set("preset", "original");
            await Makes("Star", "Star Left", "Original REROLL keeps REROLL's answer");
            GD.Print($"question-keys-contract: PASS {checks}");
        }
        catch (Exception e) { GD.PrintErr("question-keys-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    /// A question with No lit; what is done to it, then Enter; the answer it gave.
    async Task<string> Ask(Type type, string actions, bool enter = true)
    {
        var holder = new U.GameObject("Question"); holder.SetActive(false);
        U.UI.Text Word(string name)
        {
            var child = new U.GameObject(name); child.transform.SetParent(holder.transform);
            return child.AddComponent<U.UI.Text>();
        }
        U.UI.Text yes = Word("Yes"), no = Word("No");
        var question = (U.MonoBehaviour)holder.AddComponent(type);
        void Set(string field, object value) => type.GetField(field, Inside).SetValue(question, value);
        Set("_go_dialog", holder); Set("text_yes", yes); Set("text_no", no); Set("selectedYes", false);
        var click = type.GetMethod("OnClick");
        var button = yes.gameObject.AddComponent<U.UI.Button>();
        button.onClick.AddListener(() => click.Invoke(question, new object[] { 0 }));
        string answer = null;
        void Answer(string field, string name) => ((U.Events.UnityEvent)type.GetField(field, Inside).GetValue(question)).AddListener(() => answer ??= name);
        bool first = type == typeof(UIDialogYesNo);
        Answer(first ? "_eventYes" : "eventYes", "Yes"); Answer(first ? "_eventNo" : "eventNo", "No");
        holder.SetActive(true);
        await Frames(3);
        foreach (var action in actions.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (action == "Left") { await Key(Godot.Key.Left); continue; }
            var data = new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left };
            button.OnPointerDown(data); // selects it, as the mouse does
            await Frames(3);
            button.OnPointerUp(data);
            if (action == "click") button.OnPointerClick(data);
            await Frames(3);
        }
        if (enter) await Key(Godot.Key.Enter);
        EventSystem.current.SetSelectedGameObject(null);
        U.Object.DestroyImmediate(holder);
        await Frames(3);
        return answer;
    }

    /// The results' question after another clear: Star writes over the recorded star.
    async Task Makes(string wanted, string actions, string label)
    {
        var (lit, made) = await AskStar(actions);
        Check(made == wanted, $"Create Star / Create Stardust: {label} ({lit ?? "nothing"} lit, {made ?? "no answer"} made)");
    }

    class EachFrame : U.MonoBehaviour
    {
        public Action Run;
        void Update() => Run?.Invoke();
    }

    async Task<(string Lit, string Made)> AskStar(string actions)
    {
        // Its results screen never wakes: only the question runs, each frame, as SelectManager runs it.
        var holder = new U.GameObject("Results"); holder.SetActive(false);
        var results = holder.AddComponent<ResultController>();
        var clicks = holder.AddComponent<VSButtonClick>(); clicks.ClickIndex = -1;
        var stage = new U.GameObject("Question");
        U.UI.Text Word(string name)
        {
            var child = new U.GameObject(name); child.transform.SetParent(stage.transform);
            var text = child.AddComponent<U.UI.Text>(); text.color = U.Color.gray;
            return text;
        }
        U.UI.Text star = Word("Star"), dust = Word("Stardust");
        void Set(object owner, string field, object value) => owner.GetType().GetField(field, Inside).SetValue(owner, value);
        var input = SingletonMonoBehaviour<MyGame.InputController>.Instance;
        Set(results, "_text_dialogStarYes", star); Set(results, "_text_dialogStarNo", dust);
        Set(results, "_color_disable", U.Color.gray); Set(results, "btnClick", clicks); Set(results, "_input", input);
        Set(results, "_gWork", SingletonMonoBehaviour<GlobalWork>.Instance);
        Set(results, "_objDialogStar", Word("Dialog").gameObject); Set(results, "_go_guideDialog", Word("Guide").gameObject);
        var question = typeof(ResultController).GetField("_dialogStarUpdater", Inside).GetValue(results);
        Set(question, "result", results); Set(question, "_input", input); Set(question, "_canSetup", false);
        var update = question.GetType().GetMethod("UpdateInner"); var open = question.GetType().GetMethod("CanUpdating");
        ResultController.choseToCreateAStarDust = false;
        string lit = null, made = null;
        stage.AddComponent<EachFrame>().Run = () => { if ((bool)open.Invoke(question, null)) update.Invoke(question, null); };
        await Frames(3);
        foreach (var action in actions.Split(' '))
        {
            if (action is "Left" or "Right") { await Key(action == "Left" ? Godot.Key.Left : Godot.Key.Right); continue; }
            int answer = action == "Star" ? 0 : 1;
            var button = (answer == 0 ? star : dust).gameObject.AddComponent<U.UI.Button>();
            button.onClick.AddListener(() => clicks.Click(answer));
            var data = new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left };
            button.OnPointerDown(data);
            await Frames(3);
            button.OnPointerUp(data); button.OnPointerClick(data);
            await Frames(3);
        }
        if (star.color.Equals(U.Color.white) != dust.color.Equals(U.Color.white)) lit = star.color.Equals(U.Color.white) ? "Star" : "Stardust";
        await Key(Godot.Key.Enter);
        if (!(bool)open.Invoke(question, null)) made = ResultController.choseToCreateAStarDust ? "Stardust" : "Star";
        EventSystem.current.SetSelectedGameObject(null);
        ResultController.choseToCreateAStarDust = false;
        U.Object.DestroyImmediate(stage); U.Object.DestroyImmediate(holder);
        await Frames(3);
        return (lit, made);
    }

    async Task Key(Key key)
    {
        foreach (bool pressed in new[] { true, false })
        {
            using (var press = new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = pressed }) Input.ParseInputEvent(press);
            await Frames(5);
        }
    }
}
#else
namespace KatamariReroll.Tests;
public partial class QuestionKeysContract : Godot.Node { }
#endif
