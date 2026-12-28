using System;
using System.Runtime.InteropServices;
using System.Text;
using Godot;

namespace KatamariReroll.Host;

/// What Apple prints on a keyboard's tab, shift, return and delete keys.
public enum MacLegends { Words, Symbols }

/// Which of the two the player's own keyboard has. Apple's store pictures (part numbers in brackets):
/// - US keyboards printed words (MK2A3, MXK73) until 2026.
/// - Every other one prints symbols and has for years: British, French, German, Spanish, Italian and
///   the other ISO keyboards (MXCL3B/F/D/Y/T), Japanese (MK2A3J), and Korean and Chinese ones, which
///   have the US shape (MK2A3KH/CH/TA).
/// - US keyboards print symbols too since the March 2026 MacBooks and the August 2026 Magic Keyboards
///   (MJLX4, MJM64). macOS reports those as the same US type, so only the MacBooks are told apart, by
///   their model. Another US keyboard on one of them counts as one with words: most are, and PC ones too.
/// Control and option say both on all of them. No Mac keyboard prints words in another language.
public static class MacKeyboard
{
    static MacLegends? current;

    /// The keyboard typed on last. macOS only.
    public static MacLegends Legends => current ??= Read() ?? Unknown(Layout());

    /// The keyboard's type as macOS names it ("ANSI", "ISO ", "JIS "), or null when it doesn't know.
    /// Contracts and the test harness set this.
    public static Func<string> Type { get; set; } = PhysicalType;

    static MacLegends? Read() => Choose(Type(), OS.GetModelName(), AsianMac(), OnAnother());

    /// `asian`: the Mac is set up for Korean, Chinese or Thai, whose keyboards have the US shape and symbols.
    /// `external`: the keyboard isn't the 2026 MacBook's own.
    internal static MacLegends? Choose(string type, string model, bool asian, bool external = false) => type switch
    {
        "ISO " or "JIS " => MacLegends.Symbols,
        "ANSI" => asian || SymbolMacBook(model) && !external ? MacLegends.Symbols : MacLegends.Words,
        _ => null,
    };

    /// Nothing known: words only for a US layout, since only US keyboards ever had them.
    internal static MacLegends Unknown(string layout) =>
        layout is "ABC" || layout.StartsWith("U.S.", StringComparison.Ordinal) || layout.StartsWith("US", StringComparison.Ordinal) ? MacLegends.Words : MacLegends.Symbols;

    /// The 2026 MacBooks: M5 Air (Mac17,3 and 4), Neo (Mac17,5) and the M5 Pro and Max and M6 Pros.
    /// The October 2025 M5 Pro (Mac17,2) still had words. No other Mac has a keyboard of its own.
    internal static bool SymbolMacBook(string model) =>
        model is "Mac17,3" or "Mac17,4" or "Mac17,5" or "Mac17,6" or "Mac17,7" or "Mac17,8" or "Mac17,9"
            or "Mac17,10" or "Mac17,11" or "Mac17,12" or "Mac17,13" or "Mac18,1";

    static string Layout() => DisplayServer.GetName() != "headless" && DisplayServer.KeyboardGetLayoutCount() > 0
        ? DisplayServer.KeyboardGetLayoutName(DisplayServer.KeyboardGetCurrentLayout()) ?? "" : "ABC";

    // The Mac's own language, and a keyboard of that language switched on: a US keyboard in the US with
    // a Chinese input method added keeps its words.
    static bool AsianMac()
    {
        string language = OS.GetLocaleLanguage();
        if (language is not ("ko" or "zh" or "th") || DisplayServer.GetName() == "headless") return false;
        for (int i = DisplayServer.KeyboardGetLayoutCount() - 1; i >= 0; i--)
            if (DisplayServer.KeyboardGetLayoutLanguage(i).StartsWith(language, StringComparison.Ordinal)) return true;
        return false;
    }

    /// Asks twice a second which keyboard was typed on last (macOS keeps one number for it): with
    /// several, or one swapped while playing, the pictures follow the one in use.
    public static void Install(Node host)
    {
        if (!OperatingSystem.IsMacOS()) return;
        var timer = new Timer { Name = "MacKeyboard", WaitTime = 0.5, Autostart = true, ProcessMode = Node.ProcessModeEnum.Always };
        var last = (Type(), OnAnother());
        timer.Timeout += () =>
        {
            var now = (Type(), OnAnother());
            if (now == last) return;
            last = now;
            Follow(host);
        };
        host.AddChild(timer);
    }

    /// Another keyboard. One macOS doesn't know changes nothing.
    internal static void Follow(Node host = null)
    {
        if (Read() is not { } legends || legends == Legends) return;
        current = legends;
        MacKeycaps.Refresh(host);
        MacKeyNames.Refresh();
    }

    /// Contracts: forget what was read.
    internal static void Reset() => current = null;

    const string Carbon = "/System/Library/Frameworks/Carbon.framework/Carbon";
    [DllImport(Carbon)] static extern byte LMGetKbdType();
    [DllImport(Carbon)] static extern uint KBGetLayoutType(short type);

    static bool missing;

    static string PhysicalType()
    {
        if (missing || !OperatingSystem.IsMacOS()) return null;
        try { return Name(KBGetLayoutType(LMGetKbdType())); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { missing = true; return null; }
    }

    /// The number of the keyboard typed on last, for contracts.
    internal static int Number() => LMGetKbdType();

    static int? own;

    // On a 2026 MacBook, whether the keyboard typed on last is another one. macOS numbers each kind of keyboard: 40 for a US one that isn't Apple's, 91 for a MacBook's own. An
    // Apple keyboard with the MacBook's own number can't be told from it, and counts as the MacBook's.
    static bool OnAnother()
    {
        if (missing || !OperatingSystem.IsMacOS() || !SymbolMacBook(OS.GetModelName())) return false;
        try { return (own ??= OwnNumber()) is > 0 and var number && LMGetKbdType() != number; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { own = 0; return false; }
    }

    /// The number of this Mac's built-in keyboard; 0 without one, or where macOS doesn't say. Read from the
    /// list of devices every app may see: no keyboard is opened, so macOS doesn't ask the player anything.
    internal static int OwnNumber()
    {
        IntPtr built = Text("Built-In"), usage = Text("PrimaryUsage"), settings = Text("HIDEventServiceProperties"), id = Text("HIDSubinterfaceID");
        int number = 0;
        if (IOServiceGetMatchingServices(0, IOServiceMatching("IOHIDEventService"), out uint services) == 0)
        {
            for (uint service; (service = IOIteratorNext(services)) != 0; IOObjectRelease(service))
            {
                IntPtr isBuilt = IORegistryEntryCreateCFProperty(service, built, 0, 0), kind = IORegistryEntryCreateCFProperty(service, usage, 0, 0),
                    values = IORegistryEntryCreateCFProperty(service, settings, 0, 0);
                const int keyboard = 6;
                if (number == 0 && isBuilt != 0 && CFGetTypeID(isBuilt) == CFBooleanGetTypeID() && CFBooleanGetValue(isBuilt) != 0 && Number(kind) == keyboard
                    && values != 0 && CFGetTypeID(values) == CFDictionaryGetTypeID()) number = Number(CFDictionaryGetValue(values, id));
                foreach (var value in new[] { isBuilt, kind, values }) if (value != 0) CFRelease(value);
            }
            IOObjectRelease(services);
        }
        foreach (var text in new[] { built, usage, settings, id }) CFRelease(text);
        return number;

        static IntPtr Text(string text) => CFStringCreateWithCString(0, text, 0x08000100); // UTF-8
        static int Number(IntPtr value) => value != 0 && CFGetTypeID(value) == CFNumberGetTypeID() && CFNumberGetValue(value, 3, out int number) != 0 ? number : 0; // 3: 32 bits
    }

    const string IOKit = "/System/Library/Frameworks/IOKit.framework/IOKit", CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    [DllImport(IOKit)] static extern IntPtr IOServiceMatching([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(IOKit)] static extern int IOServiceGetMatchingServices(uint port, IntPtr matching, out uint services); // takes `matching`
    [DllImport(IOKit)] static extern uint IOIteratorNext(uint iterator);
    [DllImport(IOKit)] static extern int IOObjectRelease(uint thing);
    [DllImport(IOKit)] static extern IntPtr IORegistryEntryCreateCFProperty(uint entry, IntPtr key, IntPtr allocator, uint options);
    [DllImport(CoreFoundation)] static extern IntPtr CFStringCreateWithCString(IntPtr allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string text, uint encoding);
    [DllImport(CoreFoundation)] static extern IntPtr CFDictionaryGetValue(IntPtr dictionary, IntPtr key);
    [DllImport(CoreFoundation)] static extern byte CFNumberGetValue(IntPtr number, nint type, out int value);
    [DllImport(CoreFoundation)] static extern byte CFBooleanGetValue(IntPtr value);
    [DllImport(CoreFoundation)] static extern nuint CFGetTypeID(IntPtr value);
    [DllImport(CoreFoundation)] static extern nuint CFNumberGetTypeID();
    [DllImport(CoreFoundation)] static extern nuint CFBooleanGetTypeID();
    [DllImport(CoreFoundation)] static extern nuint CFDictionaryGetTypeID();
    [DllImport(CoreFoundation)] static extern void CFRelease(IntPtr value);

    /// "ANSI" and the others are four letters in one number; "????" is a type macOS doesn't know.
    internal static string Name(uint type)
    {
        string name = Encoding.ASCII.GetString(new[] { (byte)(type >> 24), (byte)(type >> 16), (byte)(type >> 8), (byte)type });
        return name is "ANSI" or "ISO " or "JIS " ? name : null;
    }
}
