using MyGame;
using MyGame.InputStatus;
using UnityEngine;
using UnityEngine.UI;

namespace KatamariReroll.Host;

/// The button that moves the King's talk on. REROLL's only sign that he waits is a star in the corner of his balloon,
/// 24 units large, white, that comes and goes once a second and is never more than half there. A new player looked at
/// his first talk for a while before trying a button.
///
/// Here REROLL's own picture of the button joins the star when a line has waited for two and a half seconds, to its
/// right: the words end left of the star in every language, and the result's numbers stand just under the balloon.
/// It is the button of the device in use.
/// Buttons that do nothing in a talk don't put it off. Once the player has moved three lines on it is known, and doesn't
/// come again until the next start of the game.
///
/// Never in lines that go on by themselves, in 2-player games (there it may be the other player's to press) or in the
/// title's demo. Chef's choice only: Original REROLL, US mode and PS2-faithful mode have the star alone. No row in Settings.
public static class TalkHint
{
    const int Wait = 150, FadeIn = 18; // MsgSys's own steps, 60 a second; a pause stops them
    const int Known = 3;
    // From the star's middle to the button's, and the size of REROLL's 320x160 pictures: a button is 48 units high, a wide key 70 wide.
    const float Beside = 50, Width = 116, Height = 58;
    // A long line's balloon reaches the edge of the screen, or past it with the star. The button stays this far inside,
    // on the balloon's lower edge: right of the result's numbers, which end 110 units from the screen's.
    const float Inside = 45, Edge = -41;

    static int movedOn, waited, page = -1;
    static bool on;
    static Image picture;
    static (IconType Icons, PadType Pad, int Prompts, int Keys) drawn;

    /// MsgSys.sDispSkipMark, each step of a talk. `shown`: the star is. `auto`: 0 when only the player can move the line on.
    /// `start`: where the page begins in the talk.
    public static void Step(MsgSys talk, GameObject star, bool shown, int auto, int start)
    {
        if (movedOn >= Known) return;
        bool taken = talk.gYm_MessageCheckTermKey() != 0; // the last page was moved on; the talk may stay up a little
        if (shown && auto == 0 && !taken && (page < 0 || page == start))
        {
            page = start;
            if (++waited >= Wait) Show(star);
            return;
        }
        if (page < 0) return;
        // A talk that Start or the game takes away doesn't count: the next step is the next talk's, which begins at 0.
        if (taken || start > 0 && start != page) movedOn++;
        page = -1;
        waited = 0;
        on = false;
        if (picture != null) picture.gameObject.SetActive(false);
    }

    static void Show(GameObject star)
    {
        // The mode is asked once a line: it reads a file.
        if (waited == Wait) on = Allowed() && Place(star);
        if (!on || picture == null) return;
        if (!RerollFixes.On) { on = false; picture.gameObject.SetActive(false); return; } // picked over the pause
        var input = SingletonMonoBehaviour<InputController>.Instance;
        var pad = input.Pad();
        var now = (pad.IconType, pad.PadType, PadPrompts.StateThisFrame(0, input.Language), MacKeycaps.Drawn);
        if (waited == Wait || now != drawn)
        {
            drawn = now;
            // In a level the confirm key is the one the player chose, elsewhere REROLL's.
            var keys = OptionsPage.ReadsGameKeys(input) ? InputController.eKeyboradInputType.Game : InputController.eKeyboradInputType.Default;
            var button = input.GetIconTexture(0, KeyMap.Enter, keyboradType: keys);
            if (picture.sprite != null) Object.Destroy(picture.sprite);
            picture.sprite = button == null ? null : Sprite.Create(button, new Rect(0, 0, button.width, button.height), new Vector2(.5f, .5f));
            picture.enabled = button != null;
        }
        if (waited <= Wait + FadeIn) picture.color = new Color(1, 1, 1, (waited - Wait) / (float)FadeIn);
    }

    static bool Allowed() =>
        RerollFixes.On && !Platform.StandaloneSettings.UsLocalization && !Platform.StandaloneSettings.FaithfulGameplay
        && SingletonMonoBehaviour<GlobalWork>.Instance is { } work && work.u8GameInfoMode != DefineEnum.GAMEINFO_MODE.GAMEINFO_MODE_VS && work.u8SwPlayDemo == 0;

    /// Under the star, so that it goes with it, but outside its coming and going, which is its picture's color alone.
    static bool Place(GameObject star)
    {
        if (star == null) return false;
        if (picture == null || picture.transform.parent != star.transform)
        {
            var added = new GameObject("TalkHint", true) { layer = star.layer };
            added.AddComponent<CanvasRenderer>();
            picture = added.AddComponent<Image>();
            picture.raycastTarget = false;
            var rect = (RectTransform)added.transform;
            rect.SetParent(star.transform, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(.5f, .5f);
            rect.sizeDelta = new Vector2(Width, Height);
        }
        var screen = (RectTransform)star.GetComponentInParent<Canvas>().rootCanvas.transform;
        float room = screen.rect.xMax - Inside - screen.InverseTransformPoint(star.transform.TransformPoint(((RectTransform)star.transform).rect.center)).x; // its pivot is beside it
        float mirrored = star.transform.localScale.x < 0 ? -1 : 1; // REROLL's star is
        picture.transform.localScale = new Vector3(mirrored, 1, 1);
        ((RectTransform)picture.transform).anchoredPosition = room < Beside ? new Vector2(room * mirrored, Edge) : new Vector2(Beside * mirrored, 0);
        picture.color = new Color(1, 1, 1, 0);
        picture.gameObject.SetActive(true);
        return true;
    }
}
