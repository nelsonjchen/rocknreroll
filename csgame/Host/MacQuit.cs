using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace KatamariReroll.Host;

/// Log Out, Restart, Shut Down and the Dock's Quit send every open app a quit event, and one app that refuses
/// stops the log out. Godot always refuses: AppKit asks it whether to end at once, and it says no and ends by
/// itself a moment later. So the event is answered here: Godot is asked as before, which gives the game its
/// close request (it saves in it, SaveFlow.Closing), the event is accepted, and the game ends the way it does
/// from its menu. Command-Q doesn't send the event.
/// Tested with the event alone, sent by the game to itself; a real log out, restart or shut down was not tried.
static class MacQuit
{
    static nint handler;

    /// Once, with the menu bar: AppKit has put its own handler in place by then.
    internal static unsafe void Install()
    {
        if (handler != 0) return;
        nint type = objc_allocateClassPair(objc_getClass("NSObject"), "RockAndRerollQuit", 0), quit = sel_registerName("quit:reply:");
        class_addMethod(type, quit, &Quit, "v@:@@");
        objc_registerClassPair(type);
        handler = class_createInstance(type, 0);
        nint events = Send(objc_getClass("NSAppleEventManager"), sel_registerName("sharedAppleEventManager"));
        const uint coreEvent = 0x61657674, quitApplication = 0x71756974; // 'aevt' 'quit'
        SetHandler(events, sel_registerName("setEventHandler:andSelector:forEventClass:andEventID:"), handler, quit, coreEvent, quitApplication);
    }

    /// Leaves the reply as it is, which is yes.
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void Quit(nint self, nint selector, nint quit, nint reply) =>
        Terminate(Send(objc_getClass("NSApplication"), sel_registerName("sharedApplication")), sel_registerName("terminate:"), 0);

    const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC)] static extern nint objc_getClass(string name);
    [DllImport(ObjC)] static extern nint sel_registerName(string name);
    [DllImport(ObjC)] static extern nint objc_allocateClassPair(nint parent, string name, nint extra);
    [DllImport(ObjC)] static extern void objc_registerClassPair(nint type);
    [DllImport(ObjC)] static extern unsafe byte class_addMethod(nint type, nint selector, delegate* unmanaged[Cdecl]<nint, nint, nint, nint, void> code, string encoding);
    [DllImport(ObjC)] static extern nint class_createInstance(nint type, nint extra);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern nint Send(nint target, nint selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern void Terminate(nint target, nint selector, nint sender);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern void SetHandler(nint target, nint selector, nint handler, nint method, uint eventClass, uint id);
}
