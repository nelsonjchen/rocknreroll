#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading.Tasks;
using DefineEnum;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Host.Render;
using KatamariReroll.Platform;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The order of work inside one frame, against the recorded one (Tests/Baseline.cs). HOME must be a scratch folder.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/kit_frame_order_contract.tscn -- --start-mission 1 --start-mission-direct
/// Seen twice: the profile's sections and the scripts' callbacks in frames of the first mission, and the calls that
/// NativeRenderHost.Flush makes in the order they are written, through every method of its own classes and their overrides.
/// The second one cannot see calls made through a delegate or an interface; it names those it meets.
public partial class KitFrameOrderContract : Node
{
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    readonly Baseline baseline = new("kit_frame_order");

    public override async void _Ready()
    {
        int code = 1;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english"}""");
            Written();
            await Seen();
            code = baseline.Finish();
        }
        catch (Exception e) { GD.PrintErr("kit_frame_order: FAIL " + e); }
        GetTree().Quit(code);
    }

    async Task Seen()
    {
        WindowService.AllowFullscreen = false;
        AutoloadTitle.Focused = () => true;
        var pad = new Rewired.TouchGamepad();
        AddChild(new UnityHost());
        U.Time.captureFramerate = 60;
        Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; !(Work?.manGame != null && !Work.isInitGameState && Work.listProp != null && Work.u8State == GAMEINFO_STATE.GAMEINFO_STATE_PLAY); i++)
        {
            if (clock.Elapsed.TotalSeconds > 150) throw new Exception("the mission never began");
            pad.EndFrame(); pad.SetButton(JoyButton.A, i % 30 < 4);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        pad.EndFrame(); pad.SetButton(JoyButton.A, false);
        for (int i = 0; i < 240; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

        var sections = Kept("sections"); var scripts = Kept("scripts");
        var orders = new List<(string Sections, string Scripts)>();
        U.FrameProfile.Enabled = true;
        for (int i = 0; i < 61; i++)
        {
            U.FrameProfile.Report(1); // empties the lists, which then fill in the order of the work
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (i == 0) continue;
            // Timed waits end in some frames only; the callbacks of every frame are what is compared.
            orders.Add((string.Join(' ', sections.Keys.Cast<string>()), string.Join(' ', scripts.Keys.Cast<object>().Select(Script))));
        }
        U.FrameProfile.Enabled = false;
        string InAll(Func<(string Sections, string Scripts), string> part)
        {
            var frames = orders.Select(order => part(order).Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToArray();
            var steady = frames[0].Where(name => frames.All(frame => frame.Contains(name))).ToArray();
            baseline.Check(frames.All(frame => frame.Where(steady.Contains).SequenceEqual(steady)), "every frame does its work in the same order");
            baseline.Detail($"in some frames only: {string.Join(' ', frames.SelectMany(frame => frame).Distinct().Except(steady))}");
            return string.Join(' ', steady);
        }
        string work = InAll(order => order.Sections), callbacks = InAll(order => order.Scripts);
        baseline.Check(work.Contains("flush.transformSync") && work.Contains("flush.cameras"), "the frames were drawn");
        baseline.Exact("sections of a frame", work);
        // The game's own work comes 30 times a second.
        baseline.Exact("sections of a frame with a tick", orders.Select(order => order.Sections).FirstOrDefault(order => order.Contains("sim.Tick")) ?? "none");
        baseline.Exact("script callbacks of a frame", $"{callbacks.Split(' ').Length} {Baseline.Hash(callbacks)}");
        baseline.Detail("script callbacks: " + callbacks);
    }

    static System.Collections.IDictionary Kept(string name) =>
        (System.Collections.IDictionary)(typeof(U.FrameProfile).GetField(name, BindingFlags.Static | BindingFlags.NonPublic) ?? throw new Exception("no FrameProfile." + name)).GetValue(null);
    static string Script(object key) { var (type, message) = ((Type, string))key; return type.Name + "." + message; }

    // The written order.

    static readonly OpCode[] one = new OpCode[256], two = new OpCode[256];
    static KitFrameOrderContract()
    {
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            var code = (OpCode)field.GetValue(null);
            if (code.Size == 1) one[(byte)code.Value] = code; else two[(byte)code.Value] = code;
        }
    }

    static readonly Type renderer = typeof(NativeRenderHost);
    /// Names given later to a class, so that a new name is not a new order.
    static string Known(string type) => type == "MotionSmoothing" ? "RenderInterpolation" : type;

    void Written()
    {
        var steps = new List<string>();
        var blind = new SortedSet<string>(StringComparer.Ordinal);
        Walk(renderer.GetMethod("Flush", BindingFlags.Instance | BindingFlags.Public) ?? throw new Exception("no NativeRenderHost.Flush"), new HashSet<MethodBase>(), steps, blind);
        baseline.Check(steps.Count > 40, "the calls of a flush were read");
        foreach (string step in steps) baseline.Detail("written " + step);
        foreach (string name in blind) baseline.Detail("not seen through " + name);
        for (int i = 0; i < steps.Count; i++) baseline.Exact($"written {i + 1:000}", steps[i]);
    }

    static bool Own(Type type)
    {
        while (type?.DeclaringType != null && type.Name.Contains('<')) type = type.DeclaringType; // a lambda's or a local function's class
        return type != null && type != typeof(object) && !type.IsInterface && type.IsAssignableFrom(renderer);
    }

    static void Walk(MethodBase method, HashSet<MethodBase> above, List<string> steps, SortedSet<string> blind)
    {
        if (method.GetMethodBody()?.GetILAsByteArray() is not { } code || !above.Add(method)) return;
        var types = method.DeclaringType.IsGenericType ? method.DeclaringType.GetGenericArguments() : null;
        var arguments = method.IsGenericMethod ? method.GetGenericArguments() : null;
        for (int at = 0; at < code.Length;)
        {
            var op = code[at] == 0xFE ? two[code[++at]] : one[code[at]];
            at++;
            int size = op.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(code, at),
                _ => 4,
            };
            int token = size == 4 ? BitConverter.ToInt32(code, at) : 0;
            at += size;
            if (op == OpCodes.Ldstr)
            {
                string text = method.Module.ResolveString(token);
                if (text.StartsWith("flush.", StringComparison.Ordinal)) steps.Add("section " + text);
            }
            if (op.OperandType != OperandType.InlineMethod) continue;
            var called = method.Module.ResolveMethod(token, types, arguments);
            var owner = called.DeclaringType;
            if (Own(owner))
            {
                if (called is MethodInfo { IsVirtual: true } hook) called = Final(hook);
                Walk(called, above, steps, blind);
                continue;
            }
            string home = owner.Namespace ?? "";
            if (owner.Name != "TransformSync" && !home.StartsWith("KatamariReroll", StringComparison.Ordinal) && !home.StartsWith("Gangway", StringComparison.Ordinal)) { if (typeof(Delegate).IsAssignableFrom(owner) && called.Name == "Invoke") blind.Add(owner.Name + " in " + method.Name); continue; }
            // What is read or put away is not a step; what does work is.
            if (called.IsSpecialName || called.IsConstructor || owner.Name.Contains('<')) continue;
            steps.Add($"{Known(owner.Name)}.{called.Name}");
        }
        above.Remove(method);
    }

    static MethodInfo Final(MethodInfo hook)
    {
        for (var type = renderer; type != null; type = type.BaseType)
            foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (method.GetBaseDefinition() == hook.GetBaseDefinition()) return method;
        return hook;
    }
}
#endif
