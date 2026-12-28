using System;
using DefineEnum;
using MyGame;
using MyGame.InputStatus;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Retry on the in-mission pause screen (Chef's choice; off in Original
/// REROLL, Settings → Play). Select/Back asks "Retry this mission from the
/// start?" in REROLL's own Prince's-planet dialog (Yes/No, No first), and Yes
/// leaves through REROLL's own pause fade and teardown, then restarts the
/// same mission by REROLL's VS rematch route: su8Retry makes the Select
/// scene skip the planet and start the game again (SelectManager.Prolog;
/// SetRandomMission changes VS missions only). Nothing is saved or counted.
///
/// The King's talk is shorter on a retry, in REROLL's own lines: no loading-
/// screen musing (as REROLL's VS rematch, GlobalManager.gYm_GameMsg_Load); the
/// King opens with a quip at the Prince's quick return, one of his own lines
/// from elsewhere ("Hmm? HMM!?", tutorial; "Oops... Sorry. Playing that old
/// tune again.", planet), then the Make-a-Star opening keeps only its goal and
/// time pages ("around a full 10cm", "We can believe in you for 4:00 in Earth
/// time, but any longer..."). Openings of other shapes (constellations, the
/// special missions) have no single goal page to keep: the quip alone. Those
/// openings also bring in the HUD's clock and the North Star's target ring, so
/// the short talk does too.
///
/// REROLL has no single-player retry: after a failed mission it returns to
/// the planet. The prompt's label is REROLL's own "Retry" (UI_SYS_102, its VS
/// rematch button) except in Japanese, where that text is ツヅケル (continue)
/// and reads as Back here; the question is the port's.
///
/// Select/Back is free while paused: REROLL reads it during play only (it
/// toggles vibration, Player.sSetVibration, skipped at time scale 0). Every
/// pad family and the keyboard have a Back glyph.
///
/// Single-player missions only: not VS, the tutorials, the ending or the
/// attract demo. A new game's first level counts as a tutorial: it has no time
/// limit, and its own talk, song and end, which this route would lose.
public static class PauseRetry
{
    // REROLL's Define.ON, as a literal so the names-only stub needn't carry Define's constants.
    const int DefineOn = 1;
    internal const string PromptName = "Text_Retry";
    const string LabelJapanese = "リトライ";
    static readonly string[] Question =
    {
        "はじめから やりなおしますか？",
        "Retry this mission\nfrom the start?",
        "Recommencer cette mission\ndepuis le début ?",
        "Diese Mission\nvon vorn beginnen?",
        "Ricominciare la missione\ndall'inizio?",
        "¿Reintentar la misión\ndesde el principio?",
    };
    const string QuestionName = "Text_RetryQuestion";

    static bool Allowed(GlobalWork work) => Platform.GameSettings.PauseRetry && Eligible(work);

    /// The mission can retry; the Settings switch decides whether it does.
    static bool Eligible(GlobalWork work) =>
        work.u8GameInfoMode == GAMEINFO_MODE.GAMEINFO_MODE_1P && work.u8GameMode == GI_GMODE.GI_GMODE_NORMAL &&
        work.u8SwPlayDemo == 0 && work.playMission != GAMEINFO_MIS.GAMEINFO_MIS_ENDING &&
        work.playMission != GAMEINFO_MIS.GAMEINFO_MIS_TUTORIAL;

    static int Language(GlobalWork work) => (int)work.language is var l && l >= 0 && l < Question.Length ? l : 1;

    /// PauseMenu.Awake: adds the prompt to the pause guide, left of Settings.
    /// It is made for every eligible mission and shown while the switch is
    /// on (Sync), so turning Retry on or off in Settings over the pause screen
    /// changes the guide at once, as it changes Back.
    public static void AddPrompt(U.GameObject guide, GlobalWork work)
    {
        if (guide == null || work == null || !Eligible(work) || guide.transform.Find(PromptName) != null) return;
        if (guide.transform.Find("Text_Back") is not U.RectTransform back) return;
        var copy = (U.GameObject)U.Object.Instantiate(back.gameObject, guide.transform);
        copy.name = PromptName;
        if (copy.GetComponent<UITextLocalizer>() is { } localizer) U.Object.DestroyImmediate(localizer);
        int language = Language(work);
        copy.GetComponent<U.UI.Text>().text = language == 0 ? LabelJapanese : work.localKingText.GetLocaliseText("UI_SYS_102", language);
        if (copy.GetComponentInChildren<KeyImageCheck>() is { } icon) icon.KeyMap = KeyMap.Back;
        copy.SetActive(Platform.GameSettings.PauseRetry);
        PauseSettings.Layout(guide);
    }

    /// While paused: show the prompt exactly when Back retries.
    internal static void Sync(U.GameObject guide)
    {
        if (guide.transform.Find(PromptName) is { } prompt && prompt.gameObject.activeSelf != Platform.GameSettings.PauseRetry)
            prompt.gameObject.SetActive(Platform.GameSettings.PauseRetry);
    }

    /// PauseMenu.Update, single-player pause with no dialog open.
    public static bool Requested(InputController input, GlobalWork work, U.GameObject guide) =>
        work.u8Pause == DefineOn && Allowed(work) && !Setup.SettingsOverlay.IsOpen && !OptionsPage.Active &&
        (input.Pad().IsDown(KeyMap.Back) || PauseSettings.Clicked(guide, PromptName));

    /// Shows the Retry question in REROLL's dialog: a copy of REROLL's
    /// question line (its font, size and place) shown in place of it. The
    /// copy has no localizer, which would set REROLL's text when first shown.
    public static void AskRetry(U.UI.Text question, GlobalWork work)
    {
        if (question == null) return;
        var parent = question.transform.parent;
        var copy = parent.Find(QuestionName)?.gameObject;
        if (copy == null)
        {
            copy = (U.GameObject)U.Object.Instantiate(question.gameObject, parent);
            copy.name = QuestionName;
            if (copy.GetComponent<UITextLocalizer>() is { } localizer) U.Object.DestroyImmediate(localizer);
        }
        copy.GetComponent<U.UI.Text>().text = Question[Language(work)];
        question.gameObject.SetActive(false);
        copy.SetActive(true);
    }

    /// Hides the Retry question when the dialog closes (ShowDialog shows REROLL's again).
    public static void EndQuestion(U.UI.Text question)
    {
        if (question != null && question.transform.parent.Find(QuestionName) is { } copy) copy.gameObject.SetActive(false);
    }

    /// PauseMenu: Select/Back opens REROLL's pause dialog with the Retry question.
    public static void Ask(Action showDialog, U.UI.Text question, GlobalWork work)
    {
        showDialog();
        AskRetry(question, work);
    }

    /// As the fade to black begins: PauseMenu.GoToOujiStar, and in a VS game GameManager.sContinue_Yes
    /// (Yes to another round at the result) and sVSDraw (a draw is always played again).
    public static void Prepare(GlobalWork work) =>
        Data.DumpSceneSource.PrepareRetry(SingletonMonoBehaviour<GlobalManager>.Instance.gameObject.scene, work);

    /// PauseMenu.GoToOujiStar after REROLL's pause teardown: leave the mission
    /// for the Select scene, which restarts it (REROLL's VS rematch route).
    public static void Leave(GlobalWork work)
    {
        Begin(work);
        leaving = true;
        try { work.manGame.gNp_DllExit(); }
        finally { leaving = false; }
    }

    static bool leaving;

    /// GameManager.gYm_GameEpilog, after the teardown every exit shares: a
    /// retried mission is not a finished one, so REROLL's single-player end
    /// (rating, clear count, present and cousin pickups, the result or
    /// game-over scene) is skipped, as its VS rematch skips it.
    public static bool EndMission(GameManager game)
    {
        if (!leaving) return false;
        game.gNp_DllRequest(IDX_DLL.IDX_DLL_SELECT);
        return true;
    }

    /// After REROLL's pause teardown: restart the mission via the Select scene.
    public static void Begin(GlobalWork work)
    {
        U.Debug.Log($"[pause-retry] mission={work.playMission} destination={work.u8Destination}");
        work.su8Retry = DefineOn;
        work.u8Destination = GI_DEST.GI_DEST_EARTH;
        shortTalk = true;
        keepBlack = true;
    }

    static bool keepBlack;

    /// SelectManager.gNp_DllExit: the pause screen's black fade stays up while a
    /// retried mission loads. The Select scene has just dropped it, and on this
    /// route it returns before hiding its own King and backdrop; REROLL's black
    /// under the King's talk doesn't draw either, as the loading talk is skipped.
    public static void KeepBlack(GlobalManager game)
    {
        if (!keepBlack || game.objFade == null) return;
        game.objFade.SetActive(true);
        var image = game.objFade.GetComponent<U.UI.Image>();
        image.color = U.Color.black;
        image.canvasRenderer.SetAlpha(1f);
    }

    /// GameManager.sCtrl_Whirlpool, where REROLL drops its own black: the
    /// mission's opening swirl covers the screen from here.
    public static void Reveal(GlobalManager game)
    {
        if (!keepBlack) return;
        keepBlack = false;
        game.gYm_FadeStop();
    }

    static bool shortTalk;

    /// GlobalManager.gYm_GameMsg_Load: true leaves out the loading-screen talk.
    public static bool SkipLoadTalk => shortTalk;

    // A Make-a-Star opening: place, goal, time (two pages), farewell.
    static readonly System.Text.RegularExpressions.Regex MakeAStar = new(
        @"^(?<codes>[^@]*)@mKG_S_CMM_00[123]@(?<goal>@mKG_S_S\d\d_001@)(?<time>@mKG_S_CMM_004@@mKG_S_CMM_005@)@mKG_S_S\d\d_002@$");

    static readonly string[] Quips = { "@mKG_O_TTR_030@", "@mKG_O_SLC_063@" };
    // REROLL's opening codes (Make-a-Star, without its %b), and $r, which shows the clock where the
    // mission has one (GlobalManager.gYm_Game2dRequestTargetTime).
    const string PlainCodes = "&h$c?1&1$r";

    /// MsgSys.gYm_GameMsg_GameStart, normal missions: the message to request
    /// for the opening. Outside a retry, REROLL's own.
    public static string StartMessage(KingText text, string id)
    {
        // An opening without the swirl: never leave the talk under the black.
        if (keepBlack) Reveal(SingletonMonoBehaviour<GlobalManager>.Instance);
        if (!shortTalk || text == null) return id;
        shortTalk = false;
        string quip = Quips[U.Random.Range(0, Quips.Length)];
        var match = MakeAStar.Match(text.GetTextData(id) ?? "");
        string script = match.Success
            ? match.Groups["codes"].Value + quip + match.Groups["goal"].Value + match.Groups["time"].Value
            : PlainCodes + quip;
        // The North Star's opening shows its target with $s, which also writes a size into the text.
        if (SingletonMonoBehaviour<GlobalWork>.Instance.u8GameType == GI_GAMETYPE.GI_GAMETYPE_E)
            SingletonMonoBehaviour<GlobalManager>.Instance.gYm_SpecialReqE();
        string shortId = id + "_PORT_RETRY";
        var entry = text.data.Find(item => item.id == shortId);
        if (entry == null) text.data.Add(entry = new KingText.kingTextData { id = shortId });
        entry.data = script;
        return shortId;
    }
}
