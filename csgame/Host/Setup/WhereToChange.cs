using System;

namespace KatamariReroll.Setup;

/// Setup's "change it later" lines. Setup itself is English, so the lines
/// are English too; only the names of the in-game pages and rows the player
/// will look for are also given in the game's language (Language: the game
/// sets it to StandaloneSettings.GameLanguage, settings.json `language` else
/// the system's; the standalone setup app uses the system's), e.g. More
/// Settings ("Weitere Optionen"). Tables are JP, EN, FR, DE, IT, ES, as
/// REROLL's text table. The page and row names are the ones the REROLL-style
/// pages draw (OptionsPage uses these tables), so the two can't drift apart.
/// {key} parts are drawn as keycaps by SetupScreen.KeyText. Names no game
/// type: setup runs before the game code exists.
public static class WhereToChange
{
    public static readonly string[] MoreLabel = { "その他の設定", "More Settings", "Autres réglages", "Weitere Optionen", "Altre opzioni", "Más ajustes" };
    public static readonly string[] UsPageName = { "北米PS2版", "US PS2", "PS2 US", "US-PS2", "PS2 USA", "PS2 EE. UU." };
    public static readonly string[] PresentationPageName = { "演出", "Presentation", "Présentation", "Darstellung", "Presentazione", "Presentación" };

    /// The pause screen's prompt that opens the pages (PauseSettings).
    public static readonly string[] PauseLabel = { "設定", "Settings", "Paramètres", "Einstellungen", "Impostazioni", "Ajustes" };

    /// Steam-style language name ("english", "japanese", ...).
    public static Func<string> Language = () => Platform.SystemLanguages.Choose(Platform.SystemLanguages.All());

    /// Whether the player's sound is on, as it is from the first start. The game sets it, as Language.
    public static Func<bool> SoundOn = () => true;

    static int Index => Language() switch
    {
        "japanese" => 0,
        "french" => 2,
        "german" => 3,
        "italian" => 4,
        "spanish" => 5,
        _ => 1,
    };

    /// An in-game name: English, then the game's own wording when that differs.
    public static string Name(string[] table)
    {
        int index = Index;
        string english = table[1], local = table[index];
        if (index == 1 || local == english)
            return english;
        return index == 0 ? $"{english} (「{local}」)" : $"{english} (\"{local}\")";
    }

    static string Fill(string line, bool windows) => line
        .Replace("<key>", windows ? "{Ctrl}{,}" : "{⌘}{,}")
        .Replace("<more>", Name(MoreLabel))
        .Replace("<us>", Name(UsPageName))
        .Replace("<pause>", Name(PauseLabel));

    /// The sound first, when the player turned it off before: nothing else says so before Play.
    public static string PanelLine(bool windows) => Fill(SoundOn()
        ? "Change the preset, Smooth 60 fps motion and saving later in Settings (<key>), any time, or from <more> at the end of the Rock and Reroll pages in the game."
        : "Sound is off until you turn it on in Settings (<key>) → Play. Change the preset, Smooth 60 fps motion and saving in Settings too, any time, or from <more> at the end of the Rock and Reroll pages in the game.", windows);

    public static string PagesLine(bool windows) => Fill(
        "Pad sharing, Easy tutorial art, the first level's song and the US dub and voices change in the game: on the Prince's planet, the bird's options → Rock and Reroll, or <pause> on the pause screen.", windows);

    public static string DiscLine(bool windows) => Fill(
        "Add or remove a disc later in Settings (<key>) → US disc extras. Its dub and voices switch on and off in the game: the bird's options → Rock and Reroll → <us>.", windows);

    public static string RerunLine(bool windows) => Fill(
        "Settings → Advanced → Run setup again brings this setup back.", windows);
}
