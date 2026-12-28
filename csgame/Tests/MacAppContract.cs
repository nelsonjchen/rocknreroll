using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host;

namespace KatamariReroll.Tests;

/// The game as macOS sees it, asked of macOS itself. Needs a window.
/// - The display is kept on while the player is here, and may sleep while the game is stopped behind another app.
/// - Log Out, Restart and Shut Down: the quit event they send is not refused, and the game has had its close
///   request, where it saves, before it answers. Then it ends as from the menu, which the exit code shows.
/// The event comes from the game itself, and the player's going away is told, not done: nothing else is touched.
public partial class MacAppContract : Node
{
    int checks;
    bool closing;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); GD.Print("  ok " + label); }

    public override async void _Ready()
    {
        try
        {
            if (!OperatingSystem.IsMacOS() || DisplayServer.GetName() == "headless") { GD.Print("mac-app-contract: PASS 0, only a Mac's window has this"); GetTree().Quit(); return; }
            var failed = await Try(Display) + await Try(Quits);
            if (failed.Length > 0) throw new Exception(failed);
            // The event has asked the game to quit: it goes by itself.
            await ToSignal(GetTree().CreateTimer(5, processAlways: true), SceneTreeTimer.SignalName.Timeout);
            throw new Exception("the game is still here 5 s after the quit event");
        }
        catch (Exception e) { GD.PrintErr("mac-app-contract: FAIL " + e.Message); GetTree().Quit(1); }
    }

    static async Task<string> Try(Func<Task> part)
    {
        try { await part(); return ""; }
        catch (Exception e) { return e.Message + ". "; }
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest) closing = true;
    }

    /// What `pmset -g assertions` lists for this process.
    static bool KeptOn()
    {
        var start = new System.Diagnostics.ProcessStartInfo("/usr/bin/pmset", "-g assertions") { RedirectStandardOutput = true };
        using var pmset = System.Diagnostics.Process.Start(start);
        var lines = pmset.StandardOutput.ReadToEnd().Split('\n');
        pmset.WaitForExit();
        return lines.Any(line => line.Contains($"pid {System.Environment.ProcessId}(") && line.Contains("PreventUserIdleDisplaySleep"));
    }

    async Task Display()
    {
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        bool runs = UnityEngine.Application.runInBackground;
        UnityEngine.Application.runInBackground = false;
        try
        {
            Check(KeptOn(), "macOS keeps the display on for the game");
            BackgroundPause.Focus(GetTree(), front: false);
            Check(GetTree().Paused && !KeptOn(), "but not while it is stopped behind another app");
            BackgroundPause.Focus(GetTree(), front: true);
            Check(!GetTree().Paused && KeptOn(), "and again once the player is back");
        }
        finally { UnityEngine.Application.runInBackground = runs; BackgroundPause.Focus(GetTree(), front: true); }
    }

    async Task Quits()
    {
        MacMenu.Install(this);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        // All before the next frame, in which the game goes.
        var refused = "";
        foreach (var (why, name) in new[] { ("rrst", "Restart"), ("rsdn", "Shut Down"), ("rlgo", "Log Out"), (null, "the Dock's Quit") })
        {
            closing = false;
            var code = AskToQuit(why);
            GD.Print($"[quit] {name}: error {code}, close request {closing}");
            Check(closing, $"a quit event for {name} gives the game its close request, before it is answered");
            if (code != 0) refused += $" {name} {code}";
        }
        Check(refused == "", $"and none is refused (errors:{refused}; -128 is \"cancelled by the user\")");
        GD.Print($"mac-app-contract: PASS {checks}, if the exit code is 0");
    }

    /// Sends the game the quit event of loginwindow ("rrst" for Restart, "rsdn" for Shut Down, "rlgo" for Log Out)
    /// or, without a reason, the Dock's. The error it is answered with: 0 is yes.
    public static long AskToQuit(string why)
    {
        nint type = objc_getClass("NSAppleEventDescriptor");
        nint quit = Make(type, sel_registerName("appleEventWithEventClass:eventID:targetDescriptor:returnID:transactionID:"), Code("aevt"), Code("quit"),
            Send(type, sel_registerName("currentProcessDescriptor")), -1, 0);
        if (why != null) SetAttribute(quit, sel_registerName("setAttributeDescriptor:forKeyword:"), Enum(type, sel_registerName("descriptorWithEnumCode:"), Code(why)), Code("why?"));
        nint error = 0;
        const nuint waitForReplyNeverInteract = 0x13;
        nint reply = SendEvent(quit, sel_registerName("sendEventWithOptions:timeout:error:"), waitForReplyNeverInteract, 5, ref error);
        long answer = error != 0 ? Send(error, sel_registerName("code")) : 0;
        nint number = reply == 0 ? 0 : Enum(reply, sel_registerName("paramDescriptorForKeyword:"), Code("errn"));
        if (number != 0) answer = (int)Send(number, sel_registerName("int32Value"));
        return answer;
    }

    static uint Code(string four) => (uint)(four[0] << 24 | four[1] << 16 | four[2] << 8 | four[3]);
    const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC)] static extern nint objc_getClass(string name);
    [DllImport(ObjC)] static extern nint sel_registerName(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern nint Send(nint target, nint selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern nint Enum(nint target, nint selector, uint code);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern void SetAttribute(nint target, nint selector, nint value, uint keyword);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern nint Make(nint target, nint selector, uint eventClass, uint id, nint to, short returnId, int transaction);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern nint SendEvent(nint target, nint selector, nuint options, double timeout, ref nint error);
}
