using System;
using System.Text.RegularExpressions;

namespace KatamariReroll.Host;

/// The pad name on the Options screen's Gamepad row. REROLL shows one of two
/// texts there: "Xinput Gamepad" (UI_SYS_150) for any pad Rewired reads
/// through XInput, Windows' interface for Xbox-style pads, and "Sony
/// DualShock" (UI_SYS_175) for a DualShock 4. The port reports every pad as
/// one of those two (see Compat/Rewired). Pads it can identify show their own
/// name, and other pads show the name Godot reports for them (shortened to
/// fit the row, and drawn a little smaller when still too wide: FitRow). A DualShock 4 keeps REROLL's text. A pad with no name shows
/// REROLL's word "Gamepad": XInput exists only on Windows. Pad assignment
/// still uses REROLL's internal names.
public static class PadNames
{
    // About as many characters as fit between the row's arrows.
    const int MaxLength = 22;

    // In REROLL's six languages (JP, EN, FR, DE, IT, ES), with its own word for a pad (UI_SYS_129, UI_SYS_150):
    // its German and Italian say "Controller" too. The Japanese Switch name is REROLL's whole: with "Switch" it runs into the arrow.
    internal static readonly string[]
        Ps3 = { "PS3コントローラー", "PS3 Controller", "Manette PS3", "PS3 Controller", "PS3 Controller", "Mando de PS3" },
        SwitchPro = { "Proコントローラー", "Switch Pro Controller", "Manette Pro Switch", "Switch Pro Controller", "Switch Pro Controller", "Mando Pro de Switch" },
        Xbox = { "Xboxコントローラー", "Xbox Controller", "Manette Xbox", "Xbox Controller", "Xbox Controller", "Mando Xbox" };

    static string Words(string[] names) =>
        OptionsPage.Pick(names, SingletonMonoBehaviour<GlobalWork>.IsGenerated() ? (int)SingletonMonoBehaviour<GlobalWork>.Instance.language : 1);

    public static string SettingsName(int joystickId, string rerollText)
    {
        var joystick = Rewired.ReInput.controllers.GetJoystick(joystickId);
        if (joystick == null || joystick.IsTouch) return rerollText;
        string raw = joystick.rawName ?? "";
        if (raw.Trim() == PadPrompts.QuestTouchName) return VrControllers.DisplayName(VrControllers.Current());
        if (joystick.isDualSense) return "DualSense";
        // A Sixaxis and a DualShock 3 report the same ids, so the name covers both.
        if (joystick.isPs3) return Words(Ps3);
        if (joystick.isSwitchPro) return Words(SwitchPro);
        if (raw.Contains("Xbox", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("X-Box", StringComparison.OrdinalIgnoreCase)) return Words(Xbox);
        // Sony pads other than a DualSense or PS3 pad are reported as a DualShock 4.
        if (rerollText.Length == 0 || joystick.name.StartsWith("Sony DualShock", StringComparison.Ordinal)) return rerollText;
        raw = Regex.Replace(raw.Trim(), @"\s+", " ");
        if (raw.Length == 0) return GamepadWord(rerollText);
        return raw.Length <= MaxLength ? raw : raw[..(MaxLength - 3)].TrimEnd() + "...";
    }

    /// KatamariPauseController.MainGuiDraw, once the row has its text. REROLL's box cuts the last word off a
    /// name that is too wide, so such a name is drawn smaller, as large as fits. The others keep REROLL's size.
    internal static void FitRow(MyGame.UguiUtility panel)
    {
        if (panel?.UIObjectGet("TextItemExp3")?.GetComponent<UnityEngine.UI.Text>() is not { } name) return;
        name.resizeTextMaxSize = name.fontSize;
        name.resizeTextMinSize = name.fontSize / 2;
        name.resizeTextForBestFit = name.preferredWidth > name.rectTransform.rect.width;
    }

    // A pad with no name: REROLL's own word for the row ("Gamepad", UI_PRN_029),
    // not "Xinput Gamepad", which only Windows pads can be.
    static string GamepadWord(string rerollText)
    {
        var work = SingletonMonoBehaviour<GlobalWork>.Instance;
        string word = work?.localKingText?.GetLocaliseText("UI_PRN_029", (int)work.language);
        return string.IsNullOrEmpty(word) ? rerollText : word;
    }
}
