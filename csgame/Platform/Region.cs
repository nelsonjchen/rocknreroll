using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace KatamariReroll.Platform;

/// The game under the computer's region. REROLL searches its texts and reads its numbers in the player's culture.
/// Our .NET goes by ICU for that (Unity's had tables of its own; how REROLL does was not measured). ICU skips punctuation in Thai (no mission started),
/// counts "cs" as one letter in Hungarian and "aa" in Danish, and puts a direction mark before an Arabic, Hebrew or
/// Persian minus sign, so REROLL's "-1" was no number. Searches and the minus sign are therefore the same in every
/// region. Dates, decimals and capital letters stay the player's.
/// Alphabetical order (the Collection's Names page) goes with the searches: Latin names are in the usual order also on
/// a Czech, Estonian or Lithuanian computer, whose own alphabets differ. Japanese, the computer's or the game's
/// (SortFor), keeps its comparison, which knows where a name with a long-vowel mark goes; searches work with it.
public static class Region
{
    // When Godot loads this assembly, before any script runs. The default is for threads the engine starts.
    [ModuleInitializer]
    internal static void AtStartup()
    {
        try { CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = ForGame(CultureInfo.CurrentCulture, MacDecimalMark()); }
        catch (Exception e) { Console.Error.WriteLine($"[region] {CultureInfo.CurrentCulture.Name} is used as it is: {e.Message}"); }
    }

    public static CultureInfo ForGame(CultureInfo player, string decimalMark = null) => new GameCulture(player, decimalMark);

    /// The Names page sorts the names of the game's language, which may be Japanese in any region.
    public static void SortFor(string language) => japaneseNames = language == "japanese";
    static bool japaneseNames;

    /// A Mac's number format can be chosen apart from its region (Language & Region). .NET knows only the region's;
    /// on Windows it reads the player's own.
    static string MacDecimalMark()
    {
        if (!OperatingSystem.IsMacOS()) return null;
        try
        {
            IntPtr key = Marshal.ReadIntPtr(NativeLibrary.GetExport(NativeLibrary.Load(CoreFoundation), "kCFLocaleDecimalSeparator")), locale = CFLocaleCopyCurrent();
            try
            {
                var text = new byte[16];
                return CFStringGetCString(CFLocaleGetValue(locale, key), text, text.Length, Utf8) != 0 ? Encoding.UTF8.GetString(text, 0, Array.IndexOf(text, (byte)0)) : null;
            }
            finally { CFRelease(locale); }
        }
        catch (Exception e) { Console.Error.WriteLine($"[region] the region's own decimal mark is used: {e.Message}"); return null; }
    }

    const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    const uint Utf8 = 0x08000100;
    [DllImport(CoreFoundation)] static extern IntPtr CFLocaleCopyCurrent();
    [DllImport(CoreFoundation)] static extern IntPtr CFLocaleGetValue(IntPtr locale, IntPtr key);
    [DllImport(CoreFoundation)] static extern byte CFStringGetCString(IntPtr text, byte[] buffer, nint size, uint encoding);
    [DllImport(CoreFoundation)] static extern void CFRelease(IntPtr value);

    sealed class GameCulture : CultureInfo
    {
        public GameCulture(CultureInfo player, string decimalMark) : base(player.Name)
        {
            // A Mac calls the app's culture en-JP on a Japanese computer: the app itself has no Japanese parts.
            japanesePlayer = player.TwoLetterISOLanguageName == "ja" || player.Name.EndsWith("-JP", StringComparison.Ordinal);
            var numbers = (NumberFormatInfo)player.NumberFormat.Clone();
            numbers.NegativeSign = "-";
            if (decimalMark is "." or ",")
            {
                numbers.NumberDecimalSeparator = decimalMark;
                if (numbers.NumberGroupSeparator == decimalMark) numbers.NumberGroupSeparator = decimalMark == "," ? "." : ",";
            }
            NumberFormat = numbers;
            DateTimeFormat = (DateTimeFormatInfo)player.DateTimeFormat.Clone();
        }

        readonly bool japanesePlayer;
        static readonly CompareInfo japanese = new CultureInfo("ja-JP").CompareInfo;
        public override CompareInfo CompareInfo => japanesePlayer || japaneseNames ? japanese : InvariantCulture.CompareInfo;
    }
}
