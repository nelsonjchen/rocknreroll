using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using MyGame;
using MyGame.InputStatus;

namespace KatamariReroll.Host;

/// The King's opening talk in the first tutorial (@TUTO_A_1) follows the device in the player's hands. REROLL
/// always gives five pages to the controller's vibration, on a keyboard too; with a keyboard they are about the
/// keyboard instead (KingLinesText). A controller gets REROLL's own.
///
/// Settings, Presentation; on in Chef's choice, off in Original REROLL. US mode and PS2-faithful mode keep the
/// talk they have. A controller without motors gets REROLL's pages too: the one a player is likely to own, the
/// Sixaxis, reports the same ids as the DualShock 3, which has them.
///
/// REROLL lays out a whole talk when it starts, button names included. So as each of the five pages comes up the
/// talk is laid out again for the device in use then. Both versions have a page for a page, so the place in the
/// talk stays, whenever the player changes device.
public static class KingLines
{
    static readonly string[] Vibration = { "KG_O_TTR_007", "KG_O_TTR_008", "KG_O_TTR_009", "KG_O_TTR_010", "KG_O_TTR_011" };
    const string Ours = "PORT_KEYBOARD_";
    static readonly Regex Ids = new("@m([^@]+)@", RegexOptions.CultureInvariant);

    static bool Enabled => Platform.GameSettings.KingKeyboardLines
        && !Platform.StandaloneSettings.UsLocalization && !Platform.StandaloneSettings.FaithfulGameplay;

    /// Adds the keyboard pages to REROLL's text table (Entity_king_text.OnEnable).
    public static void AddTexts(List<Entity_king_text.Param> texts)
    {
        for (int page = 0; page < Vibration.Length; page++)
        {
            var original = texts.Find(text => text.TEXT_ID == Vibration[page]);
            if (original?.TEXT_DATA == null || texts.Exists(text => text.TEXT_ID == Ours + Vibration[page])) return;
            var lines = new List<string>(original.TEXT_DATA);
            for (int language = 0; language < lines.Count && language < KingLinesText.Keyboard.Length; language++)
            {
                string line = KingLinesText.Keyboard[language][page], bridge = original.TEXT_DATA[language] ?? "";
                int end = page == 0 ? bridge.IndexOf('\n') : -1;
                lines[language] = end < 0 ? line : bridge.Substring(0, end + 1) + line;
            }
            texts.Add(new() { TEXT_ID = Ours + Vibration[page], AUDIO_FILENAME = "", SPEAKER = original.SPEAKER, TEXT_DATA = lines });
        }
    }

    /// The talk for a keyboard or a controller; any other talk as it is.
    public static string Script(string script, bool keyboard)
    {
        foreach (var id in Vibration)
            script = keyboard ? script.Replace("@m" + id + "@", "@m" + Ours + id + "@") : script.Replace("@m" + Ours + id + "@", "@m" + id + "@");
        return script;
    }

    /// MsgSys.sTimer, once the player has turned a page: `at` is on the old page's end, `start` past it. The
    /// others are MsgSys's own: the talk, its units and lines laid out so far, and its last unit.
    public static void TurnPage(MsgSys talk, ref string script, ref int units, ref int lines, ref int at, ref int start, ref int last)
    {
        if (!script.Contains(Vibration[0], StringComparison.Ordinal)) return;
        int page = 0;
        for (int i = 0; i <= at; i++) if (talk.sMsgUnit[i].u16Code == "$w") page++;
        var ids = Ids.Matches(script);
        if (page >= ids.Count) return;
        string id = ids[page].Groups[1].Value;
        if (Array.IndexOf(Vibration, id.StartsWith(Ours, StringComparison.Ordinal) ? id.Substring(Ours.Length) : id) < 0) return;

        bool enabled = Enabled;
        string wanted = Script(script, enabled && SingletonMonoBehaviour<InputController>.Instance.Pad().IconType == IconType.Keybord);
        if (!enabled && wanted == script) return; // REROLL, untouched
        // The same talk again also names the buttons of the controller in use now.
        script = wanted;
        units = lines = 0;
        talk.sCreateData();
        last = units - 1;
        for (at = 0; ; at++)
            if (talk.sMsgUnit[at].u16Code == "$w" && --page == 0) break;
        start = at + 1;
    }
}
