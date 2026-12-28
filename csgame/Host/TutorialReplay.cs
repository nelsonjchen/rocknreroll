using System.Collections.Generic;
using System.Reflection;
using MyGame;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Hub entry that replays the first tutorial: Chef's choice (Settings → Play;
/// off in Original REROLL), or forced on with --tutorial-replay.
/// The Home Planet options screen (the bird) gains a "Tutorial" row below
/// Keyboard, cloned from the Key Assignment row. Choosing it loads the
/// original TutorialOpening scene, exactly as a new game does; when the last
/// lesson ends, the game's own Prince's-planet destination returns to the hub
/// instead of continuing into the Make a Star 1 lecture. Saves are not written
/// by the tutorial itself; collected tutorial objects reach the save only if
/// the player saves afterwards, as on a new game.
public static class TutorialReplay
{
    public const int Row = 5;
    static bool forced;
    /// The row shows: forced by --tutorial-replay (or a test), else the Settings switch.
    public static bool Enabled { get => forced || Platform.GameSettings.TutorialReplay; set => forced = value; }
    public static bool Active { get; private set; }
    static DefineEnum.GAMEINFO_MIS returnMission;
    static DefineEnum.GI_GMODE returnMode;
    static bool[] returnVibration;

    internal static readonly string[] Label = { "チュートリアル", "Tutorial", "Didacticiel", "Tutorial", "Tutorial", "Tutorial" };
    internal static readonly string[] Action = { "もう一度あそぶ", "Replay", "Rejouer", "Wiederholen", "Rigioca", "Repetir" };
    const float RowSpacing = 85f;

    /// An extra row on the options screen, below Keyboard: the opt-in
    /// Tutorial row, then the "Rock and Reroll" row (always shown; it opens
    /// the port's options pages on the Play page, drawn as REROLL pages: OptionsPage). Rows are
    /// numbered from Row.
    sealed record OptionRow(string[] Label, string[] Value, System.Action Select);

    internal static readonly string[] SettingsLabel = { "Rock and Reroll", "Rock and Reroll", "Rock and Reroll", "Rock and Reroll", "Rock and Reroll", "Rock and Reroll" };
    internal static readonly string[] SettingsValue = { "設定", "Settings", "Paramètres", "Einstellungen", "Impostazioni", "Ajustes" };
    static readonly List<OptionRow> rows = new();
    static bool builtWithTutorial;

    static void BuildRows()
    {
        rows.Clear();
        builtWithTutorial = Enabled;
        if (builtWithTutorial) rows.Add(new OptionRow(Label, Action, Begin));
        rows.Add(new OptionRow(SettingsLabel, SettingsValue, OpenOptions));
    }

    /// The "Rock and Reroll" row: the Play page over the options screen. On
    /// return the Tutorial row follows its switch at once.
    static void OpenOptions()
    {
        var bird = U.Object.FindObjectOfType<KatamariPauseController>();
        OptionsPage.OpenFromBird(bird, OptionsPage.Play, () => Refresh(bird));
    }

    /// The Settings panel closed: an options screen or page under it draws again, as Control Type, Vibration and
    /// the Tutorial switch may have changed in it.
    internal static void PanelClosed()
    {
        U.Object.FindObjectOfType<OptionsPageView>()?.PanelClosed();
        var bird = U.Object.FindObjectOfType<KatamariPauseController>();
        if (bird == null) return;
        Refresh(bird);
        OptionsPage.SetField(bird, "redraw", true);
        ShowControlType(bird);
    }

    /// The controls picture over the options screen (KatamariPauseController.DescriptionState), which REROLL
    /// chooses when it opens: Control Type can't change under it there.
    static void ShowControlType(KatamariPauseController bird)
    {
        if (!(bool)Value("isDescription") || Value("panelDescriptionPC") is not U.GameObject shown || shown == null) return;
        int player = (int)Value("playerIndex");
        var picture = ((U.GameObject[])Value(player == 0 ? "panelDescription" : "panelDescription2P"))[SingletonMonoBehaviour<GlobalWork>.Instance.moveType[player]];
        if (picture == shown) return;
        shown.SetActive(false);
        picture.SetActive(true);
        OptionsPage.SetField(bird, "panelDescriptionPC", picture);

        object Value(string field) => typeof(KatamariPauseController).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(bird);
    }

    /// Rebuilds the extra rows when the Tutorial switch changed. A cursor on one
    /// of them goes to the "Rock and Reroll" row.
    static void Refresh(KatamariPauseController bird)
    {
        if (bird == null || Enabled == builtWithTutorial) return;
        var panel = OptionsPage.Field<UguiUtility>(bird, "mainUguiUtility");
        if (panel == null) return;
        for (int i = 0; i < rows.Count; i++)
            foreach (var name in new[] { Name("TextItem", i), Name("Button", i, "L"), Name("TextItemExp", i) })
                if (panel.UIObjectGet(name) is { } row) { Unregister(panel, row); U.Object.DestroyImmediate(row); }
        AddOptionRow(panel);
        var playerIndex = (int)typeof(KatamariPauseController).GetField("playerIndex", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(bird);
        LinkFocus(panel, playerIndex);
        MatchRowColor(panel);
        if ((int)typeof(KatamariPauseController).GetField("cursorLine", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(bird) < Row) return;
        int line = Row + rows.Count - 1;
        OptionsPage.SetField(bird, "cursorLine", line);
        OptionsPage.SetField(bird, "cursorLinePrev", line);
        panel.SetFocus(line);
    }

    static string Name(string prefix, int index, string suffix = "") => prefix + (Row + index) + suffix;

    /// KatamariPauseController.Start: clone the Keyboard row once per extra
    /// row and register each with the panel's focus and button tables.
    public static void AddOptionRow(UguiUtility panel)
    {
        if (panel == null || panel.transform.Find(Name("TextItem", 0)) != null) return;
        var label = panel.UIObjectGet("TextItem4");
        var button = panel.UIObjectGet("Button4L");
        var text = panel.UIObjectGet("TextItemExp4");
        if (label == null || button == null || text == null) return;
        BuildRows();
        var language = (int)SingletonMonoBehaviour<GlobalWork>.Instance.language;
        for (int i = 0; i < rows.Count; i++)
        {
            var newLabel = Clone(label, Name("TextItem", i), Pick(rows[i].Label, language));
            var newButton = Clone(button, Name("Button", i, "L"), null);
            var newText = Clone(text, Name("TextItemExp", i), Pick(rows[i].Value, language));
            typeof(UguiFocus).GetField("focusID", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(newLabel.GetComponent<UguiFocus>(), Row + i);
            Register(panel, newLabel, newButton, newText);
        }
        LinkFocus(panel, 0);
    }

    /// Keeps the extra rows in the vertical wrap: Keyboard -> rows -> Player.
    /// In 2P settings the original skips Keyboard; the rows move up into its place.
    public static void LinkFocus(UguiUtility panel, int playerIndex)
    {
        if (panel?.transform.Find(Name("TextItem", 0)) == null) return;
        var player = panel.UIObjectGet("TextItem0").GetComponent<UguiFocus>();
        var above = panel.UIObjectGet(playerIndex == 0 ? "TextItem4" : "TextItem3").GetComponent<UguiFocus>();
        for (int i = 0; i < rows.Count; i++)
        {
            var focus = panel.UIObjectGet(Name("TextItem", i)).GetComponent<UguiFocus>();
            above.DownKeyMove = focus;
            focus.UpKeyMove = above;
            above = focus;
            float drop = RowSpacing * (playerIndex == 0 ? i + 1 : i);
            foreach (var (row, source) in new[] { (Name("TextItem", i), "TextItem4"), (Name("Button", i, "L"), "Button4L"), (Name("TextItemExp", i), "TextItemExp4") })
                if (panel.UIObjectGet(row)?.transform is U.RectTransform rect && panel.UIObjectGet(source)?.transform is U.RectTransform reference)
                    rect.anchoredPosition = new U.Vector2(reference.anchoredPosition.x, reference.anchoredPosition.y - drop);
        }
        above.DownKeyMove = player;
        player.UpKeyMove = above;
    }

    /// KatamariPauseController.MainGuiDraw: the rows' values take the
    /// player's value colour (blue for 1P, pink for 2P) like the Keyboard row.
    public static void MatchRowColor(UguiUtility panel)
    {
        PadNames.FitRow(panel);
        if (panel?.UIObjectGet("TextItemExp4") is not { } keyboard) return;
        for (int i = 0; i < rows.Count; i++)
            if (panel.transform.Find(Name("TextItemExp", i)) is { } row)
                row.GetComponent<U.UI.Text>().color = keyboard.GetComponent<U.UI.Text>().color;
    }

    /// Option row selected: start the original tutorial scene.
    public static void Begin()
    {
        if (!Enabled || Active) return;
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        // The options changed on this screen: nothing is saved during the tutorial, and the player may quit in it.
        SaveFlow.Leaving(global);
        SaveFlow.KeepKeys();
        Active = true;
        returnMission = global.playMission;
        returnMode = global.u8GameMode;
        returnVibration = (bool[])global.isVibration.Clone();
        SettingsControls.ForgetForTutorial(); // that is it
        Open("TutorialOpening");
    }
    /// A contract stands in for it.
    internal static System.Action<string> Open = scene => U.SceneManagement.SceneManager.LoadScene(scene);

    /// TutorialOpening.Start: true for a replay (and its title idle loop),
    /// which skips the intro movie. The scene has just turned Vibration on,
    /// as for a new game; a replay keeps the player's setting, and a new game
    /// gets what the player chose for it at the title.
    public static bool SkipIntro(GlobalWork global)
    {
        if (!Active)
        {
            SettingsControls.ApplyForNewGame();
            SettingsControls.ForgetForNewGame();
            SettingsControls.ApplyForTutorial(global);
            return false;
        }
        returnVibration.CopyTo(global.isVibration, 0);
        SettingsControls.ApplyForTutorial(global);
        return true;
    }

    /// KatamariPauseController.ButtonClick: a click on an extra row focuses
    /// it, plays the menu confirm sound and runs it.
    public static bool Click(U.GameObject button, UguiUtility panel, ref int cursorLine)
    {
        for (int i = 0; i < rows.Count; i++)
        {
            if (button.name != Name("Button", i, "L")) continue;
            cursorLine = Row + i;
            panel.SetFocus(cursorLine);
            // As REROLL does for its Key Assignment row: else the cursor's sound came when the page over this screen closed.
            if (U.Object.FindObjectOfType<KatamariPauseController>() is { } bird) OptionsPage.SetField(bird, "cursorLinePrev", cursorLine);
            PlayConfirm();
            rows[i].Select();
            return true;
        }
        return false;
    }

    /// KatamariPauseController.Update, cursor on an extra row: confirm runs
    /// it, like the original rows' confirm.
    public static void UpdateRow(int cursorLine)
    {
        int i = cursorLine - Row;
        if (i < 0 || i >= rows.Count) return;
        if (!SingletonMonoBehaviour<InputController>.Instance.IsSelectDown(0, isMouse: false)) return;
        PlayConfirm();
        rows[i].Select();
    }

    static void PlayConfirm() => SingletonMonoBehaviour<SoundController>.Instance.Play(
        SoundController.eChannel.SE, SoundData.eClipGroup.CommonBank, 1, loop: false, 1f, 0f, 1f, 0uL);

    /// GameManager.gYm_GameEpilog, tutorial branch: end the replay and leave
    /// through the original Select request (see Finish).
    public static bool FinishToHub(GlobalWork global, GameManager game)
    {
        if (!Finish(global)) { timeUp = true; return false; }
        game.sMsgSys.gYm_MessageForceEnd();
        game.gNp_DllRequest(DefineEnum.IDX_DLL.IDX_DLL_SELECT);
        return true;
    }

    static bool timeUp;

    /// SelectManager.gYm_SelectProlog, title destination. The first tutorial
    /// only leaves through gYm_GameEpilog when its 90-minute clock runs out,
    /// and REROLL then asks for the title. Its PC Select scene only shows its
    /// own canvas for that (the developers' mission list, which a retail build
    /// turns off), so no button led anywhere. Load the title screen it asked for.
    public static bool LeaveForTitle(U.SceneManagement.Scene select)
    {
        if (!timeUp) return false;
        timeUp = false;
        Data.DumpSceneSource.LoadMenuReturn(select, "Title2");
        return true;
    }

    /// Player.TutorialUpdate, last lesson done: where the original waits two
    /// seconds and loads GoTutorialB, leave through the game's own exit step
    /// (epilog, then the Select scene) so Finish routes to the hub.
    public static System.Collections.IEnumerator IReturn(GameManager game)
    {
        yield return new U.WaitForSeconds(2f);
        game.gNp_DllExit();
    }

    /// GameManager.gYm_GameEpilog, tutorial branch (the last lesson above, or
    /// the tutorial title's idle timeout): return to the Prince's planet
    /// through the original Select destination.
    public static bool Finish(GlobalWork global)
    {
        if (!Active) return false;
        Active = false;
        global.playMission = returnMission;
        global.u8GameMode = returnMode;
        global.u8Destination = DefineEnum.GI_DEST.GI_DEST_OUJI;
        return true;
    }

    static string Pick(string[] table, int language) => table[language >= 0 && language < table.Length ? language : 1];

    static U.GameObject Clone(U.GameObject source, string name, string text)
    {
        var copy = (U.GameObject)U.Object.Instantiate(source, source.transform.parent);
        copy.name = name;
        copy.SetActive(true); // the Keyboard row is hidden on the 2P page
        if (copy.GetComponent<UITextLocalizer>() is { } localizer) U.Object.DestroyImmediate(localizer);
        if (text != null)
        {
            var label = copy.GetComponent<U.UI.Text>();
            label.text = text;
            // Longer labels ("Rock and Reroll") run past the cloned box instead of wrapping.
            label.horizontalOverflow = U.UI.HorizontalWrapMode.Overflow;
        }
        return copy;
    }

    /// Takes a row's parts out of the panel's tables before the row is destroyed.
    static void Unregister(UguiUtility panel, U.GameObject item)
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(UguiUtility);
        ((Dictionary<int, UguiFocus>)type.GetField("listUiFocus", Private).GetValue(panel)).Remove(item.GetHashCode());
        ((Dictionary<int, U.UI.Button>)type.GetField("listButton", Private).GetValue(panel)).Remove(item.GetHashCode());
        ((System.Collections.IDictionary)type.GetField("listUiObject", Private).GetValue(panel)).Remove(item.transform.GetHashCode());
        if (item.GetComponent<U.UI.Text>() is { } text)
            ((System.Collections.IDictionary)type.GetField("listText", Private).GetValue(panel)).Remove(text.GetHashCode());
    }

    static void Register(UguiUtility panel, U.GameObject label, U.GameObject button, U.GameObject text)
    {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(UguiUtility);
        ((Dictionary<int, UguiFocus>)type.GetField("listUiFocus", Private).GetValue(panel))[label.GetHashCode()] = label.GetComponent<UguiFocus>();
        foreach (var (field, item) in new (string, U.Component)[]
        {
            ("listUiObject", label.transform), ("listUiObject", button.transform), ("listUiObject", text.transform),
            ("listText", label.GetComponent<U.UI.Text>()), ("listText", text.GetComponent<U.UI.Text>()),
        })
        {
            var table = (System.Collections.IDictionary)type.GetField(field, Private).GetValue(panel);
            table[item.GetHashCode()] = item;
        }
        var click = type.GetMethod("ButtonClick", Private);
        var uiButton = button.GetComponent<U.UI.Button>();
        ((Dictionary<int, U.UI.Button>)type.GetField("listButton", Private).GetValue(panel))[button.GetHashCode()] = uiButton;
        uiButton.onClick.AddListener(() => click.Invoke(panel, new object[] { button, false }));
    }
}
