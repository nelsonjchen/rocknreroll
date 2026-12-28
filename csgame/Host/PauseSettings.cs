using DefineEnum;
using MyGame;
using MyGame.InputStatus;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Square on the in-mission pause screen opens the port's options, drawn as
/// REROLL pages (OptionsPage, as the bird's "Rock and Reroll" row does; their
/// last row opens the ⌘, panel). Closing them returns to the pause screen,
/// still paused. REROLL's pause guide
/// gains a "□ Settings" prompt cloned from its Back prompt, placed before Back
/// (the right side holds the Prince and Earth picture), and its icon follows
/// the pad like the others.
///
/// Not in VS (the pause belongs to one player and has its own menu). A new
/// game's first level has it too, where REROLL hides the Prince's planet prompt.
/// Square is free there: REROLL's pause reads Start and Triangle only.
public static class PauseSettings
{
    // REROLL's Define.ON, as a literal so the names-only stub needn't carry Define's constants.
    const int DefineOn = 1;
    static string[] Label => Setup.WhereToChange.PauseLabel;
    const string PromptName = "Text_Settings";

    static bool Allowed(GlobalWork work) =>
        work.u8GameInfoMode != GAMEINFO_MODE.GAMEINFO_MODE_VS;

    /// PauseMenu.Awake: adds the prompt to the pause guide.
    public static void AddPrompt(U.GameObject guide, GlobalWork work)
    {
        if (guide == null || work == null || !Allowed(work) || guide.transform.Find(PromptName) != null) return;
        if (guide.transform.Find("Text_Back") is not U.RectTransform back ||
            guide.transform.Find("Text_PrinceStar") is not U.RectTransform star) return;
        var copy = (U.GameObject)U.Object.Instantiate(back.gameObject, guide.transform);
        copy.name = PromptName;
        if (copy.GetComponent<UITextLocalizer>() is { } localizer) U.Object.DestroyImmediate(localizer);
        int language = (int)work.language;
        copy.GetComponent<U.UI.Text>().text = Label[language >= 0 && language < Label.Length ? language : 1];
        if (copy.GetComponentInChildren<KeyImageCheck>() is { } icon) icon.KeyMap = KeyMap.X;
        Layout(guide);
    }

    /// The port's prompts sit before Back, right to left (Settings, then
    /// Retry), with the guide's own gap: the prompts' labels are left-aligned
    /// after their icons, so the gap between Back's label end and the Prince's
    /// planet prompt is the same between each pair. Rerun while paused: REROLL
    /// localizes Back's label in its Start.
    internal static void Layout(U.GameObject guide)
    {
        if (guide.transform.Find("Text_Back") is not U.RectTransform back ||
            guide.transform.Find("Text_PrinceStar") is not U.RectTransform star) return;
        float gap = star.anchoredPosition.x - back.anchoredPosition.x - back.GetComponent<U.UI.Text>().preferredWidth;
        var right = back;
        foreach (var name in new[] { PromptName, PauseRetry.PromptName })
        {
            if (guide.transform.Find(name) is not U.RectTransform prompt || !prompt.gameObject.activeSelf) continue;
            float x = right.anchoredPosition.x - gap - prompt.GetComponent<U.UI.Text>().preferredWidth;
            if (prompt.anchoredPosition.x != x) prompt.anchoredPosition = new U.Vector2(x, back.anchoredPosition.y);
            right = prompt;
        }
    }

    /// PauseMenu.Update, single-player pause: Square opens Settings.
    public static void Update(InputController input, GlobalWork work, bool dialogOpen, U.GameObject guide)
    {
        if (guide != null && guide.activeSelf) { PauseRetry.Sync(guide); Layout(guide); }
        if (dialogOpen || work.u8Pause != DefineOn || !Allowed(work) || Setup.SettingsOverlay.IsOpen || OptionsPage.Active) return;
        if (!input.Pad().IsDown(KeyMap.X) && !Clicked(guide, PromptName)) return;
        SingletonMonoBehaviour<SoundController>.Instance.Play(
            SoundController.eChannel.SE, SoundData.eClipGroup.CommonBank, 1, loop: false, 1f, 0f, 1f, 0uL);
        Open(work);
    }

    /// The left button went down on the port's prompt: its icon or its label as
    /// drawn (the label's own rect is wider and reaches the next prompt).
    internal static bool Clicked(U.GameObject guide, string name)
    {
        if (!U.Input.GetMouseButtonDown(0) || guide == null || guide.transform.Find(name) is not U.RectTransform label || !label.gameObject.activeInHierarchy) return false;
        var camera = label.GetComponentInParent<U.Canvas>().rootCanvas.worldCamera;
        U.Vector2 pointer = U.Input.mousePosition;
        if (label.GetComponentInChildren<KeyImageCheck>() is { } icon && U.RectTransformUtility.RectangleContainsScreenPoint((U.RectTransform)icon.transform, pointer, camera)) return true;
        return U.RectTransformUtility.ScreenPointToLocalPointInRectangle(label, pointer, camera, out var at) &&
            at.y >= label.rect.yMin && at.y <= label.rect.yMax && at.x >= label.rect.xMin && at.x <= label.rect.xMin + label.GetComponent<U.UI.Text>().preferredWidth;
    }

    /// The pause screen under a page: REROLL's pause-disable switch stops
    /// PauseMenu reading Start, Triangle, Select and Square (PauseProc returns
    /// early), and the pause canvas hides until the page has closed. The mission
    /// stays in view: the page's scene has a camera of its own that would show the
    /// stage from somewhere else, in the page's light.
    static void Open(GlobalWork work)
    {
        var menu = U.Object.FindObjectOfType<PauseMenu>();
        if (menu == null) return;
        int disabled = work.u8SwPauseDisable;
        var canvas = menu.canvas != null ? menu.canvas.gameObject : null;
        OptionsPage.Open(menu, OptionsPage.Play, new OptionsPage.Opener
        {
            Freeze = () => work.u8SwPauseDisable = 1, // REROLL's Define.ON (a literal keeps Define out of the names-only stub)
            Hide = () => canvas?.SetActive(false),
            Show = () => canvas?.SetActive(true),
            Thaw = () => work.u8SwPauseDisable = disabled,
            KeepsView = true,
        });
    }
}
