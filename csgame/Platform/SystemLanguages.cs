using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace KatamariReroll.Platform;

/// The player's languages, the first choice first, and the one of REROLL's six that fits. A Mac has a list of them
/// (Language & Region), and an app that lacks the first takes the next one it has: Catalan then Spanish is Spanish here
/// too. Windows has one as well (Preferred languages), beside the language it shows itself in, which comes first here:
/// a player whose Windows is in one of the six gets that one. Godot tells only that. Setup and the game both ask here.
public static class SystemLanguages
{
    /// "ca-ES", "es-ES" or the like.
    public static string[] All()
    {
        if (OperatingSystem.IsMacOS())
            try { if (Mac() is { Length: > 0 } list) return list; }
            catch (Exception e) { Console.Error.WriteLine($"[language] only the Mac's first language is used: {e.Message}"); }
        return OperatingSystem.IsWindows() ? Windows(Godot.OS.GetLocale(), Preferred) : new[] { Godot.OS.GetLocale() };
    }

    /// What Windows shows itself in, then the player's list, when it can be read.
    internal static string[] Windows(string shown, Func<string[]> preferred)
    {
        try { return preferred() is { } list ? list.Prepend(shown).ToArray() : new[] { shown }; }
        catch (Exception e)
        {
            Console.Error.WriteLine($"[language] only Windows' own language is used: {e.Message}");
            return new[] { shown };
        }
    }

    /// Settings > Time & language > Preferred languages, in their order: "ca-ES", "es-ES". Null without one.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static string[] Preferred() => Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\International\User Profile", "Languages", null) as string[];

    public static string Code(string language) => language.Split('-', '_')[0].ToLowerInvariant();

    /// Steam-style, as REROLL names them. English when it has none of them.
    public static string Choose(IEnumerable<string> languages)
    {
        foreach (var language in languages)
            if (Code(language) switch { "en" => "english", "ja" => "japanese", "fr" => "french", "de" => "german", "it" => "italian", "es" => "spanish", _ => null } is { } name)
                return name;
        return "english";
    }

    static string[] Mac()
    {
        var list = CFLocaleCopyPreferredLanguages();
        if (list == IntPtr.Zero) return null;
        try
        {
            var found = new List<string>();
            var text = new byte[64];
            for (nint i = 0; i < CFArrayGetCount(list); i++)
                if (CFStringGetCString(CFArrayGetValueAtIndex(list, i), text, text.Length, Utf8) != 0) found.Add(Encoding.UTF8.GetString(text, 0, Array.IndexOf(text, (byte)0)));
            return found.ToArray();
        }
        finally { CFRelease(list); }
    }

    const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    const uint Utf8 = 0x08000100;
    [DllImport(CoreFoundation)] static extern IntPtr CFLocaleCopyPreferredLanguages();
    [DllImport(CoreFoundation)] static extern nint CFArrayGetCount(IntPtr array);
    [DllImport(CoreFoundation)] static extern IntPtr CFArrayGetValueAtIndex(IntPtr array, nint index);
    [DllImport(CoreFoundation)] static extern byte CFStringGetCString(IntPtr text, byte[] buffer, nint size, uint encoding);
    [DllImport(CoreFoundation)] static extern void CFRelease(IntPtr value);
}
