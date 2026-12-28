using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DefineEnum;
using MyGame;
using MyGame.InputStatus;
using U = UnityEngine;
using UnityEngine.SceneManagement;

namespace KatamariReroll.Host;

/// The port's own options drawn as REROLL pages.
/// A page is REROLL's Display Settings scene (`Quality`, level11) from the
/// player's copy, opened the way the bird's X opens it, with the port's rows
/// in its row slots: REROLL's fonts, Prince cursor, `<<`/`>>` buttons, sounds
/// and Back prompt. Its `QualityManager` is removed before it starts, so the
/// page never reads REROLL's display settings or writes quality.setting.
/// Changes go to settings.json and apply at once; only switches that apply at
/// once are here (the rest stay in the ⌘, panel, reached by the last row).
///
/// Row 0 is "Rock and Reroll  << Play >>": Left/Right steps through the pages,
/// the way the bird's Player row flips 1P/2P. The settings follow, 85 apart as
/// on REROLL's page, up to seven of them. REROLL's pages don't scroll, so
/// neither do these.
public static class OptionsPage
{
    public const string SceneName = "Quality";
    internal const int Slots = 8;
    internal const float FirstY = 323f, Spacing = 85f;

    /// One row: a label in REROLL's six languages (JP, EN, FR, DE, IT, ES).
    /// A choice row has values in the game's language and the chosen value's
    /// index; a button row has `Open` instead (Confirm, Right or `>>`).
    public sealed class Row
    {
        public string[] Label;
        public Func<string[]> Values;
        public Func<int> Get;
        public Action<int> Set;
        public Action Open;
        public string[] OpenValue;
        public Func<bool> Shown;
        internal bool IsButton => Open != null;
    }

    public sealed class Page
    {
        public string[] Name;
        public Func<IReadOnlyList<Row>> Rows;
        public Func<bool> Shown;
    }

    /// How the screen under a page is frozen and thawed. Freeze runs before
    /// the page loads, Hide once it has loaded (so nothing flashes), Show as
    /// it unloads, Thaw one frame later, after `closed`.
    public sealed class Opener
    {
        public Action Freeze, Hide, Show, Thaw;
        /// The screen's own view stays behind the page: the page's camera and light are off, and its scene is not
        /// the active one, whose light settings are the ones that count.
        public bool KeepsView;
    }

    /// A port page is loading or open; `DepthOfFieldOption` and the openers leave it alone.
    public static bool Active { get; private set; }
    static Page pending;
    static bool keepsView;
    static Action afterClose;

    public static void Install() => SceneManager.sceneLoaded += Loaded;

    static void Loaded(Scene scene, LoadSceneMode mode)
    {
        if (scene.name != SceneName || pending == null) return;
        var page = pending;
        pending = null;
        var manager = Array.Find(scene.GetRootGameObjects(), go => go.name == "Manager");
        if (manager == null) return;
        if (manager.GetComponent<QualityManager>() is { } original) U.Object.DestroyImmediate(original);
        if (keepsView)
            foreach (var root in scene.GetRootGameObjects())
            {
                foreach (var camera in root.GetComponentsInChildren<U.Camera>(true)) camera.enabled = false;
                foreach (var light in root.GetComponentsInChildren<U.Light>(true)) light.enabled = false;
            }
        // REROLL's labels fill in their Quality text in Start; the Back prompt keeps its own.
        foreach (var localizer in manager.GetComponentsInChildren<UITextLocalizer>(true))
            if (localizer.gameObject.name != "Text_Back") U.Object.DestroyImmediate(localizer);
        manager.AddComponent<OptionsPageView>().Page = page;
    }

    /// The bird's options screen opens the pages, frozen as REROLL freezes it
    /// for Display Settings (`KatamariPauseController.IShowSetting`): its
    /// canvas is hidden, its Update stops and its buttons take no clicks until
    /// the page has closed and one more frame has passed.
    public static void OpenFromBird(KatamariPauseController bird, Page page, Action closed = null)
    {
        if (bird == null) return;
        var panel = Field<UguiUtility>(bird, "mainUguiUtility");
        var canvas = Field<U.Canvas>(bird, "mainCanvas");
        Open(bird, page, new Opener
        {
            Freeze = () => { SetField(bird, "isSetting", true); if (panel != null) panel.BlocksRaycast = false; },
            Hide = () => { if (canvas != null) canvas.enabled = false; },
            Show = () => { if (canvas != null) canvas.enabled = true; },
            Thaw = () =>
            {
                SetField(bird, "isSetting", false);
                SetField(bird, "redraw", true);
                if (panel != null) panel.BlocksRaycast = true;
            },
        }, closed);
    }

    /// Opens `page` over `host`'s screen (any page can be reached from it with
    /// row 0). `closed` runs before the screen takes input again.
    public static void Open(U.MonoBehaviour host, Page page, Opener opener, Action closed = null)
    {
        if (Active || host == null || page == null) return;
        host.StartCoroutine(IOpen(host, page, opener, closed));
    }

    static IEnumerator IOpen(U.MonoBehaviour host, Page page, Opener opener, Action closed)
    {
        Active = true;
        pending = page;
        keepsView = opener.KeepsView;
        afterClose = null;
        var previous = SceneManager.GetActiveScene();
        opener.Freeze?.Invoke();
        yield return SceneManager.LoadSceneAsync(SceneName, LoadSceneMode.Additive);
        opener.Hide?.Invoke();
        yield return null;
        var scene = SceneManager.GetSceneByName(SceneName);
        if (scene.IsValid())
        {
            while (scene.IsValid() && !scene.isLoaded) yield return null;
            if (scene.IsValid() && !opener.KeepsView) SceneManager.SetActiveScene(scene);
            while (scene.IsValid()) yield return null;
        }
        pending = null;
        opener.Show?.Invoke();
        if (previous.IsValid() && previous.isLoaded) SceneManager.SetActiveScene(previous);
        else if (host != null && host.gameObject.scene.IsValid()) SceneManager.SetActiveScene(host.gameObject.scene);
        yield return null;
        Active = false;
        closed?.Invoke();
        opener.Thaw?.Invoke();
        var next = afterClose;
        afterClose = null;
        next?.Invoke();
    }

    /// The view asks for this before it closes: runs once the screen under the page is thawed.
    internal static void ThenOpen(Action action) => afterClose = action;

    internal static string Pick(string[] table, int language) =>
        table[language >= 0 && language < table.Length ? language : 1];

    const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    internal static T Field<T>(object owner, string name) where T : class =>
        owner.GetType().GetField(name, Members)?.GetValue(owner) as T;
    internal static void SetField(object owner, string name, object value) =>
        owner.GetType().GetField(name, Members)?.SetValue(owner, value);

    /// The game reads the keys the player chose, as in play, not the ones its menus always use.
    internal static bool ReadsGameKeys(MyGame.InputController input) =>
        input.GetType().GetField("keyboradInputType", Members)?.GetValue(input) is MyGame.InputController.eKeyboradInputType.Game;

    /// REROLL's keyboard setup is open and takes the next key for a control.
    internal static bool WaitsForKey()
    {
        var page = typeof(QualityManager).Assembly.GetType("SubSceneKeyboardConfig") is { } type ? UnityEngine.Object.FindObjectOfType(type) as UnityEngine.MonoBehaviour : null;
        return page != null && page.isActiveAndEnabled && page.GetType().GetField("pross", Members)?.GetValue(page) is 1;
    }

    // ---- The pages ----

    static string Text(string id)
    {
        var work = SingletonMonoBehaviour<GlobalWork>.Instance;
        return work.localKingText.GetLocaliseText(id, (int)work.language);
    }

    static int Language => (int)SingletonMonoBehaviour<GlobalWork>.Instance.language;

    /// OFF / ON, REROLL's own words from its Display Settings page. Its French ones agree with the
    /// feminine names of its rows, and the port's rows are masculine, plural or verbs: No / Yes there.
    static string[] OnOff() => (LANGUAGE)Language == LANGUAGE.FRENCH ? new[] { Text("UI_SYS_030"), Text("UI_SYS_029") } : new[] { Text("UI_SYS_221"), Text("UI_SYS_220") };

    static Row Switch(string[] label, Func<bool> get, Action<bool> set) => new()
    {
        Label = label,
        Values = OnOff,
        Get = () => get() ? 1 : 0,
        Set = value => set(value == 1),
    };

    static void Save(string key, bool on) => Platform.GameSettings.TrySet(key, on);

    internal static readonly string[] RetryLabel = { "ポーズでリトライ", "Retry from Pause", "Réessayer en pause", "Erneut versuchen", "Riprova in pausa", "Reintentar en pausa" };
    internal static readonly string[] TutorialLabel = { "チュートリアル項目", "Tutorial Replay", "Rejouer le didacticiel", "Tutorial wiederholen", "Rigioca il tutorial", "Repetir el tutorial" };
    internal static readonly string[] SoundLabel = { "サウンド", "Sound", "Son", "Ton", "Audio", "Sonido" };
    internal static readonly string[] ConfirmLabel = { "決定ボタン", "Confirm Button", "Touche de validation", "Bestätigen", "Tasto conferma", "Botón de aceptar" };
    internal static readonly string[][] ConfirmValues =
    {
        new[] { "自動", "×ボタン", "○ボタン" },
        new[] { "Auto", "Cross", "Circle" },
        new[] { "Auto", "Croix", "Rond" },
        new[] { "Auto", "Kreuz", "Kreis" },
        new[] { "Auto", "Croce", "Cerchio" },
        new[] { "Auto", "Botón ×", "Botón ○" },
    };
    internal static readonly string[] PadSharingLabel = { "全パッドで操作", "All Pads Play", "Toutes les manettes", "Alle Controller aktiv", "Tutti i controller", "Todos los mandos" };
    internal static readonly string[] EasyArtLabel = { "カンタン操作の図", "Easy Tutorial Art", "Images\u00a0: commandes simples", "Bilder: Einf. Steuerung", "Figure comandi semplici", "Guía de controles sencillos" };
    internal static readonly string[] PadColorsLabel = { "ボタンの色", "Button Colors", "Couleur des boutons", "Tastenfarben", "Colori tasti", "Color de botones" };
    internal static readonly string[] KingLinesLabel = { "キーボードの話", "Keyboard Talk", "Répliques clavier", "Tastatur-Sprüche", "Frasi sulla tastiera", "Frases de teclado" };
    internal static readonly string[] SongLabel = { "最初のステージの曲", "First Level Song", "Musique du 1er niveau", "Musik im ersten Level", "Musica primo livello", "Música del primer nivel" };
    // The first is only for a language where REROLL's sound library has no name for it (UI_MON_036).
    internal static readonly string[] SongValues = { "You Are Smart", "WANDA WANDA" };
    internal static readonly string[] DubLabel = { "北米版の吹き替え", "US Family Dub", "Doublage US", "US-Synchronisation", "Doppiaggio USA", "Doblaje EE. UU." };
    internal static readonly string[] VoicesLabel = { "巻き込みボイス", "Pickup Voices", "Voix de ramassage", "Aufsammel-Stimmen", "Voci raccolta", "Voces al recoger" };
    // Shared with setup's "change it later" lines (Setup.WhereToChange), so they name the same rows.
    internal static readonly string[] MoreLabel = Setup.WhereToChange.MoreLabel;

    /// The last row of every page: the ⌘, panel (setup, preset, saves, About,
    /// and the switches that apply at the next start).
    static Row More() => new()
    {
        Label = MoreLabel,
        OpenValue = TutorialReplay.SettingsValue,
        Open = () => Setup.SettingsOverlay.Open(),
    };

    /// Play: the ⌘, panel's Play switches that apply at once. Smooth 60 fps
    /// motion and the preset apply at the next start, so they stay in the ⌘,
    /// panel.
    public static readonly Page Play = new()
    {
        Name = new[] { "プレイ", "Play", "Jeu", "Spiel", "Gioco", "Juego" },
        Rows = () => new[]
        {
            Switch(RetryLabel, () => Platform.GameSettings.PauseRetry, on => Save("pauseRetry", on)),
            Switch(TutorialLabel, () => Platform.GameSettings.TutorialReplay, on => Save("tutorialReplay", on)),
            Switch(SoundLabel, () => AudioOutput.Enabled, AudioOutput.Choose),
            More(),
        },
    };

    /// Controls: REROLL's own Control Type and Vibration for Player 1 (the
    /// bird's rows, written to GlobalWork as the bird writes them, saved with
    /// the game; SettingsControls), and the port's
    /// PlayStation confirm button. Vibration hides without a pad, as on the bird.
    public static readonly Page Controls = new()
    {
        Name = new[] { "操作", "Controls", "Commandes", "Steuerung", "Comandi", "Controles" },
        Rows = () =>
        {
            var rows = new List<Row>();
            var game = SettingsControls.Rows();
            if (game != null)
                foreach (var choice in game)
                {
                    var c = choice;
                    rows.Add(new Row
                    {
                        Label = new[] { c.Label, c.Label, c.Label, c.Label, c.Label, c.Label },
                        Values = () => c.Options,
                        Get = c.Get,
                        Set = c.Set,
                        Shown = c.Enabled,
                    });
                }
            string[] confirm = { "auto", "cross", "circle" };
            rows.Add(new Row
            {
                Label = ConfirmLabel,
                // Languages without a table (Traditional Chinese) read English, as Pick does for every label.
                Values = () => ConfirmValues[Language >= 0 && Language < ConfirmValues.Length ? Language : 1],
                Get = () => Math.Max(0, Array.IndexOf(confirm, Platform.GameSettings.GetString(PadPrompts.ConfirmSetting, "auto"))),
                // REROLL's input and prompts read it each frame (PadPrompts.CircleConfirms).
                Set = value => Platform.GameSettings.TrySet(PadPrompts.ConfirmSetting, confirm[value]),
            });
            rows.Add(More());
            return rows;
        },
    };

    /// Presentation: the port's player-facing touches that apply at once or at
    /// their next use. Fill wide windows applies at the next start and stays in
    /// the ⌘, panel.
    public static readonly Page Presentation = new()
    {
        Name = Setup.WhereToChange.PresentationPageName,
        Rows = () => new[]
        {
            Switch(PadSharingLabel, () => Platform.GameSettings.PadSharing, on => Save("padSharing", on)),
            Switch(PadColorsLabel, () => Platform.GameSettings.PadColors, on => Save("padColors", on)),
            Switch(EasyArtLabel, () => Platform.GameSettings.TutorialEasyArt, on =>
            {
                Save("tutorialEasyArt", on);
                TutorialFixes.EasyArt = TutorialFixes.EasyArtFlag || on;
            }),
            Switch(KingLinesLabel, () => Platform.GameSettings.KingKeyboardLines, on => Save("kingKeyboardLines", on)),
            new Row
            {
                Label = SongLabel,
                Values = () => new[] { Text("UI_MON_036") is { Length: > 0 } name ? name : SongValues[0], SongValues[1] },
                Get = () => Platform.GameSettings.UsTutorialSong ? 1 : 0,
                Set = value => Save("usTutorialSong", value == 1),
            },
            More(),
        },
    };

    /// US PS2: the imported disc's dub and pickup voices (only once a disc is
    /// imported). The "Over 10 cm" signs load once at start and stay in the ⌘, panel.
    public static readonly Page UsDisc = new()
    {
        Name = Setup.WhereToChange.UsPageName,
        Shown = () => Setup.SettingsOverlay.HasUsDisc(),
        Rows = () =>
        {
            var rows = new List<Row>();
            // A damaged disc can give the voices without the films.
            if (Setup.SettingsOverlay.HasUsFilms()) rows.Add(Switch(DubLabel, () => Platform.GameSettings.UsDub, on => Save("usDub", on)));
            rows.Add(Switch(VoicesLabel, () => Platform.GameSettings.UsVoices, on => Save("usVoices", on)));
            rows.Add(More());
            return rows;
        },
    };

    public static readonly Page[] Pages = { Play, Controls, Presentation, UsDisc };

    /// Every label the port draws on REROLL's pages and rows, for the font check.
    public static IEnumerable<string> PortText()
    {
        yield return "Rock and Reroll";
        var tables = new List<string[]> { RetryLabel, TutorialLabel, SoundLabel, ConfirmLabel, PadSharingLabel, PadColorsLabel, EasyArtLabel, KingLinesLabel,
            SongLabel, SongValues, DubLabel, VoicesLabel, MoreLabel,
            TutorialReplay.Label, TutorialReplay.Action, TutorialReplay.SettingsLabel, TutorialReplay.SettingsValue };
        tables.AddRange(ConfirmValues);
        foreach (var page in Pages) tables.Add(page.Name);
        foreach (var table in tables)
            foreach (var text in table) yield return text;
    }
}

/// Runs the port pages on REROLL's Display Settings scene, as `QualityManager`
/// runs REROLL's: Left/Right or a click on `<<`/`>>` changes the focused row
/// (SE 1), moving the cursor plays SE 2, Cancel, Esc or a right click close
/// the page (SE 0), and a click on the Back icon closes it silently, as
/// `QualityManager.ButtonClick` does. Row 0 steps through the pages; a button
/// row opens with Confirm, Right or `>>`.
public sealed class OptionsPageView : U.MonoBehaviour
{
    internal OptionsPage.Page Page;
    UguiUtility panel;
    List<OptionsPage.Page> pages;
    IReadOnlyList<OptionsPage.Row> all;
    List<OptionsPage.Row> rows;
    int cursorLine = 1, language, shownCount;
    bool closing, ready;

    void Start()
    {
        panel = GetComponentInChildren<UguiUtility>(true);
        var work = SingletonMonoBehaviour<GlobalWork>.Instance;
        if (panel == null || work == null || Page == null) { Close(); return; }
        language = (int)work.language;
        pages = OptionsPage.Pages.Where(page => page == Page || (page.Shown?.Invoke() ?? true)).ToList();
        if (!pages.Contains(Page)) pages.Insert(0, Page);
        panel.OnButtonClick = ButtonClick;
        panel.OnFocusChange = FocusChange;
        panel.OnChancel = _ => { };
        if (panel.UIObjectGet("Text2P") is { } twoPlayer) twoPlayer.SetActive(false);
        Show(Page);
        panel.SetFocus(1);
        ready = true;
    }

    void Show(OptionsPage.Page page)
    {
        Page = page;
        all = page.Rows();
        ShowRows();
    }

    void ShowRows()
    {
        shownCount = CountShown();
        rows = all.Where(Shown).Take(OptionsPage.Slots - 1).ToList();
        Layout();
        Draw();
    }

    static bool Shown(OptionsPage.Row row) => row.Shown?.Invoke() ?? true;

    int CountShown()
    {
        int count = 0;
        for (int i = 0; i < all.Count; i++) if (Shown(all[i])) count++;
        return count;
    }

    /// A pad plugged in or out shows or hides a row (Vibration), as on REROLL's options screen.
    /// The cursor stays on its row, or on the one that took its place.
    void FollowRows()
    {
        if (CountShown() == shownCount) return;
        var current = cursorLine >= 1 && cursorLine < Used ? rows[cursorLine - 1] : null;
        ShowRows();
        if (current == null) return;
        int kept = rows.IndexOf(current);
        cursorLine = kept >= 0 ? kept + 1 : Math.Min(cursorLine, rows.Count);
        panel.SetFocus(cursorLine);
    }

    int Used => rows.Count + 1;
    bool Paged => pages.Count > 1;

    void Layout()
    {
        int used = Used;
        // With one page its name is a heading, not a setting: the cursor never stops on it.
        if (!Paged && panel.UIObjectGet("TextItem0")?.GetComponent<UguiFocus>() is { } heading)
            ((Dictionary<int, UguiFocus>)typeof(UguiUtility).GetField("listUiFocus", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(panel)).Remove(heading.gameObject.GetHashCode());
        for (int slot = 0; slot < OptionsPage.Slots; slot++)
        {
            bool shown = slot < used;
            bool button = slot > 0 && shown && rows[slot - 1].IsButton;
            foreach (var name in new[] { "TextItem" + slot, "TextItemExp" + slot, "Button" + slot + "L", "Button" + slot + "R" })
            {
                if (panel.UIObjectGet(name) is not { } item) continue;
                bool arrow = name.StartsWith("Button");
                // A button row keeps only `>>`, as the bird's Keyboard row has one button.
                item.SetActive(shown && !(arrow && slot == 0 && !Paged) && !(button && name.EndsWith("L")));
                if (shown && item.transform is U.RectTransform rect)
                    rect.anchoredPosition = new U.Vector2(rect.anchoredPosition.x, OptionsPage.FirstY - OptionsPage.Spacing * slot);
            }
            if (!shown) continue;
            if (panel.UIObjectGet("TextItem" + slot)?.GetComponent<U.UI.Text>() is { } label)
            {
                // Port labels can be longer than REROLL's; they run on rather than wrap.
                label.horizontalOverflow = U.UI.HorizontalWrapMode.Overflow;
                label.text = slot == 0 ? "Rock and Reroll" : OptionsPage.Pick(rows[slot - 1].Label, language);
            }
        }
        MatchSizes();
        // Vertical wrap: last -> first and back (row 0 too when it steps pages).
        int first = Paged ? 0 : 1;
        for (int slot = first; slot < used; slot++)
        {
            var focus = Focus(slot);
            if (focus == null) continue;
            focus.UpKeyMove = Focus(slot == first ? used - 1 : slot - 1);
            focus.DownKeyMove = Focus(slot == used - 1 ? first : slot + 1);
        }
    }

    /// REROLL's hidden rows (slot 3, Texture, and 6) have no `UIFontSetter`, so
    /// they stay 36 pt where the others drop to 32 pt in English, French,
    /// German, Italian and Spanish. Every slot takes slot 1's size as its
    /// setter makes it (`UIFontSetter.SetFontSetting`).
    void MatchSizes()
    {
        foreach (var prefix in new[] { "TextItem", "TextItemExp" })
        {
            var reference = panel.UIObjectGet(prefix + "1");
            if (reference?.GetComponent<U.UI.Text>() is not { } referenceText) continue;
            int size = SetterSize(reference.GetComponent<UIFontSetter>()) ?? referenceText.fontSize;
            for (int slot = 0; slot < Used; slot++)
                if (panel.UIObjectGet(prefix + slot)?.GetComponent<U.UI.Text>() is { } text && text.fontSize != size)
                {
                    // The port's uGUI redraws a label on a text change, not a size change.
                    text.fontSize = size;
                    var shown = text.text;
                    text.text = "";
                    text.text = shown;
                }
        }
    }

    int? SetterSize(UIFontSetter setter)
    {
        if (setter == null) return null;
        int Get(string name) => (int)typeof(UIFontSetter).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(setter);
        var lang = (DefineEnum.LANGUAGE)language;
        int size = lang == DefineEnum.LANGUAGE.TAIWAN ? Get("fontSizeForAsia")
            : lang is DefineEnum.LANGUAGE.ENGLISH or DefineEnum.LANGUAGE.FRENCH or DefineEnum.LANGUAGE.GERMAN
                or DefineEnum.LANGUAGE.ITALIAN or DefineEnum.LANGUAGE.SPANISH ? Get("fontSizeForEFIGS") : 0;
        return size != 0 ? size : null;
    }

    UguiFocus Focus(int slot) => panel.UIObjectGet("TextItem" + slot)?.GetComponent<UguiFocus>();

    /// The ⌘, panel was open over the page: its switches may have changed there.
    internal void PanelClosed() { if (ready && !closing) Draw(); }

    void Draw()
    {
        panel.SetText("TextItemExp0", OptionsPage.Pick(Page.Name, language));
        for (int slot = 1; slot < Used; slot++)
        {
            var row = rows[slot - 1];
            if (row.IsButton) { panel.SetText("TextItemExp" + slot, OptionsPage.Pick(row.OpenValue, language)); continue; }
            var values = row.Values();
            panel.SetText("TextItemExp" + slot, values[Math.Clamp(row.Get(), 0, values.Length - 1)]);
        }
    }

    void Update()
    {
        if (closing || !ready) return;
        QuestionKeys.Tick();
        FollowRows();
        var input = SingletonMonoBehaviour<InputController>.Instance;
        if (input.IsChancelDown())
        {
            Sound(0);
            Close();
            return;
        }
        if (input.Pad().IsDown(KeyMap.Left)) Change(cursorLine, -1);
        else if (input.Pad().IsDown(KeyMap.Right)) Change(cursorLine, 1);
        else if (input.IsSelectDown(0, isMouse: false) && cursorLine >= 1 && cursorLine < Used && rows[cursorLine - 1].IsButton)
            Change(cursorLine, 1);
    }

    void Change(int slot, int step)
    {
        if (slot == 0 && Paged)
        {
            int count = pages.Count;
            Show(pages[((pages.IndexOf(Page) + step) % count + count) % count]);
            Sound(1);
            return;
        }
        if (slot < 1 || slot >= Used) return;
        var row = rows[slot - 1];
        if (row.IsButton)
        {
            if (step < 0) return;
            Sound(1);
            OptionsPage.ThenOpen(row.Open);
            Close();
            return;
        }
        int values = row.Values().Length;
        row.Set(((row.Get() + step) % values + values) % values);
        Sound(1);
        Draw();
    }

    void FocusChange(int menuID, int focusID, U.GameObject obj)
    {
        if (closing) return;
        if (ready && focusID != cursorLine) Sound(2);
        cursorLine = focusID;
    }

    void ButtonClick(int menuID, U.GameObject button, bool longPress)
    {
        if (closing) return;
        if (button.name == "Image_icon") { Close(); return; }
        for (int slot = 0; slot < Used; slot++)
        {
            int step = button.name == "Button" + slot + "L" ? -1 : button.name == "Button" + slot + "R" ? 1 : 0;
            if (step == 0) continue;
            if (cursorLine != slot) { cursorLine = slot; panel.SetFocus(slot); }
            Change(slot, step);
            return;
        }
    }

    static void Sound(int clip) => SingletonMonoBehaviour<SoundController>.Instance.Play(
        SoundController.eChannel.SE, SoundData.eClipGroup.CommonBank, clip, loop: false, 1f, 0f, 1f, 0uL);

    void Close()
    {
        if (closing) return;
        closing = true;
        if (panel != null) panel.BlocksRaycast = false;
        SceneManager.UnloadSceneAsync(OptionsPage.SceneName);
    }
}
