using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Godot;

namespace KatamariReroll.Host;

/// What the player's key layout prints on each character key of a Mac's keyboard, for a picture of one.
public static class MacKeyLayout
{
    /// macOS's number for each of KeyLegends.Places.
    static readonly ushort[] Codes =
    {
        0x32, 0x12, 0x13, 0x14, 0x15, 0x17, 0x16, 0x1A, 0x1C, 0x19, 0x1D, 0x1B, 0x18,
        0x0C, 0x0D, 0x0E, 0x0F, 0x11, 0x10, 0x20, 0x22, 0x1F, 0x23, 0x21, 0x1E, 0x2A,
        0x00, 0x01, 0x02, 0x03, 0x05, 0x04, 0x26, 0x28, 0x25, 0x29, 0x27,
        0x06, 0x07, 0x08, 0x09, 0x0B, 0x2D, 0x2E, 0x2B, 0x2F, 0x2C, 0x0A, 0x5D, 0x5E,
    };

    /// The layout asked: null for the player's, or a contract's, by macOS's name ("com.apple.keylayout.French").
    internal static string Layout;
    /// The layout under a contract's input method.
    internal static string LayoutUnder = Plain;
    const string Plain = "com.apple.keylayout.ABC";

    /// The test harness: play as if this layout were the player's. Gives "fr" for AZERTY, "de" for QWERTZ, else "en".
    public static string Pretend(string layout)
    {
        Layout = layout;
        pretended = Own(MacKeyboard.Type() ?? "ANSI");
        return Platform.Win32Window.LayoutByKeys(Typed);
    }

    static Dictionary<char, KeyLegend> pretended;

    /// The label macOS would give a key at this place in the layout pretended, for the harness's key presses.
    public static Key Typed(Key place) => pretended != null && (long)place is > 32 and < 127 && pretended.TryGetValue((char)place, out var legend)
        && legend.Main.Length == 1 && char.ToUpperInvariant(legend.Main[0]) is var typed and < (char)127 ? (Key)typed : place;

    /// Every key's legend on a keyboard of this shape ("ANSI", "ISO ", "JIS "). Main thread only, as macOS asks.
    internal static Dictionary<char, KeyLegend> Read(string shape) =>
        (Own(shape) ?? Under(shape)) is { } typed ? KeyLegends.Latin(typed, KeyLegends.Us()) : KeyLegends.Us();

    /// What the layout itself types, also without Latin letters; null where macOS has no such table.
    internal static Dictionary<char, KeyLegend> Own(string shape) => Try(shape, false);

    /// Apple's Japanese and Chinese input methods have no table and use a plain layout's, whose signs a Japanese keyboard
    /// has in other places than a US one. Godot names the letters by their US places then, so one with others (AZERTY,
    /// kana) is not shown, and neither is Pinyin's, whose ， and 。 aren't on the keys: ABC's signs instead.
    static Dictionary<char, KeyLegend> Under(string shape)
    {
        if (Try(shape, true) is not { } typed) return null;
        foreach (var (place, legend) in typed)
            if (place is >= 'A' and <= 'Z' ? legend.Main != place.ToString() : legend.Main is [>= '\u3000', ..]) return Try(shape, true, Plain);
        return typed;
    }

    static Dictionary<char, KeyLegend> Try(string shape, bool under, string named = null)
    {
        if (!OperatingSystem.IsMacOS()) return null;
        try { return Ask(shape, under, named); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    /// Whether the player's layout types Latin letters, so that the pictures show its own keys and not a US keyboard's.
    internal static bool Latin => Own("ANSI") is not { } typed || KeyLegends.HasLatin(typed);

    const string Carbon = "/System/Library/Frameworks/Carbon.framework/Carbon", CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    [DllImport(Carbon)] static extern IntPtr TISCopyCurrentKeyboardInputSource();
    [DllImport(Carbon)] static extern IntPtr TISCopyCurrentKeyboardLayoutInputSource();
    [DllImport(Carbon)] static extern IntPtr TISCreateInputSourceList(IntPtr properties, byte includeAllInstalled);
    [DllImport(Carbon)] static extern IntPtr TISGetInputSourceProperty(IntPtr source, IntPtr key);
    [DllImport(Carbon, CharSet = CharSet.Unicode)] static extern int UCKeyTranslate(IntPtr layout, ushort code, ushort action, uint modifiers, uint keyboard, uint options, ref uint deadKeys, nuint room, out nuint length, [Out] char[] text);
    [DllImport(CoreFoundation)] static extern IntPtr CFDataGetBytePtr(IntPtr data);
    [DllImport(CoreFoundation)] static extern IntPtr CFStringCreateWithCharacters(IntPtr allocator, [MarshalAs(UnmanagedType.LPWStr)] string text, nint length);
    [DllImport(CoreFoundation)] static extern byte CFEqual(IntPtr one, IntPtr other);
    [DllImport(CoreFoundation)] static extern nint CFArrayGetCount(IntPtr array);
    [DllImport(CoreFoundation)] static extern IntPtr CFArrayGetValueAtIndex(IntPtr array, nint index);
    [DllImport(CoreFoundation)] static extern IntPtr CFRetain(IntPtr value);
    [DllImport(CoreFoundation)] static extern void CFRelease(IntPtr value);

    static IntPtr dataKey, nameKey;

    static Dictionary<char, KeyLegend> Ask(string shape, bool under, string named)
    {
        if (dataKey == 0)
        {
            var library = NativeLibrary.Load(Carbon);
            nameKey = Marshal.ReadIntPtr(NativeLibrary.GetExport(library, "kTISPropertyInputSourceID"));
            dataKey = Marshal.ReadIntPtr(NativeLibrary.GetExport(library, "kTISPropertyUnicodeKeyLayoutData"));
        }
        // The one Godot reads keys by. A Japanese or Chinese input method has no layout data: US letters, as in Godot.
        // `under`: the layout such a method uses.
        var source = named != null ? Named(named) : Layout == null ? under ? TISCopyCurrentKeyboardLayoutInputSource() : TISCopyCurrentKeyboardInputSource()
            : Named(under && Layout.StartsWith("com.apple.inputmethod.") ? LayoutUnder : Layout);
        if (source == 0) return null;
        try
        {
            var data = TISGetInputSourceProperty(source, dataKey);
            if (data == 0) return null;
            var layout = CFDataGetBytePtr(data);
            uint keyboard = shape switch { "ISO " => 41, "JIS " => 42, _ => 40 }; // Apple's first USB keyboard of each shape
            var legends = new Dictionary<char, KeyLegend>();
            var text = new char[8];
            string Typed(ushort code, uint modifiers)
            {
                uint dead = 0;
                const ushort display = 3; const uint noDeadKeys = 1;
                if (UCKeyTranslate(layout, code, display, modifiers, keyboard, noDeadKeys, ref dead, (nuint)text.Length, out nuint length, text) != 0) return "";
                string typed = new(text, 0, (int)length);
                return typed.Length == 0 || char.IsControl(typed[0]) || char.IsWhiteSpace(typed[0]) ? "" : typed;
            }
            const uint shift = 2;
            for (int i = 0; i < Codes.Length; i++) legends[KeyLegends.Places[i]] = KeyLegends.Of(Typed(Codes[i], 0), Typed(Codes[i], shift));
            return legends;
        }
        finally { CFRelease(source); }
    }

    static IntPtr Named(string id)
    {
        IntPtr all = TISCreateInputSourceList(0, 1), name = CFStringCreateWithCharacters(0, id, id.Length), found = 0;
        for (nint i = all == 0 ? 0 : CFArrayGetCount(all); --i >= 0 && found == 0;)
        {
            var source = CFArrayGetValueAtIndex(all, i);
            if (TISGetInputSourceProperty(source, nameKey) is var own && own != 0 && CFEqual(own, name) != 0) found = CFRetain(source);
        }
        CFRelease(name);
        if (all != 0) CFRelease(all);
        return found;
    }
}
