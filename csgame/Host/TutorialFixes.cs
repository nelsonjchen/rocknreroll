using MyGame;
using MyGame.InputStatus;

namespace KatamariReroll.Host;

/// Opt-in (--fix-easy-tutorial-dash) fix for a REROLL tutorial lock. With
/// Easy controls, two pinches start the automatic Charge'n'Roll wiggle, which
/// ends only when the simulation reports a boost start or a huff. The first
/// tutorial page blocks boosts, so a page-1 pinch wiggled forever and ignored
/// all input until Start skipped the page. With the fix, the pinch does not
/// arm the wiggle while that page's boost block is in force.
public static class TutorialFixes
{
    public static bool EasyDash;
    public static bool EasyArt;
    /// --tutorial-easy-art: on whatever the Easy-art switch says.
    public static bool EasyArtFlag;

    /// The Easy-art switch, at the start and when settings.json could only be read later.
    public static void ReadSwitch()
    {
        Platform.GameSettings.FoundLate -= ReadSwitch;
        Platform.GameSettings.FoundLate += ReadSwitch;
        EasyArt = EasyArtFlag || Platform.GameSettings.TutorialEasyArt;
    }

    // The serialized label arrays address Type A only. The other two page
    // variants contain their own pairs at the same box paths. Once begun, the labels follow the views until
    // the tutorial is over, as the pictures do: turned off in an open view, they would stay on its words.
    public static void UpdateAlternateLabels(UnityEngine.GameObject[] pages, int viewMode)
    {
        if (pages == null) return;
        for (int i = 1; i < pages.Length; i++)
        {
            var root = pages[i]?.transform;
            if (root == null) continue;
            SetLabelPair(root, "2/Text1", "2/TextDown", viewMode == 2);
            SetLabelPair(root, "4/Text1", "4/Text1Down", viewMode == 1);
        }
    }

    /// TutorialUI.Awake. The second page for the Simple control type shows REROLL's default keys, though the game reads
    /// the player's own there; every other page shows those. Before the pictures are made.
    public static void ShowOwnKeys(UnityEngine.GameObject[] secondPages)
    {
        if (!RerollFixes.On || secondPages is not { Length: > 1 } || secondPages[1] == null) return;
        foreach (var picture in secondPages[1].GetComponentsInChildren<KeyImageCheck>(true))
            OptionsPage.SetField(picture, "keyboradInputType", InputController.eKeyboradInputType.Game);
        if (secondPages[1].transform.Find("2/Image1")?.GetComponent<KeyImageCheck>() is not { } look) return;
        // A second picture beside it, as the page for Usual controls has. The key is set before the copy is made:
        // a picture whose key changes later is drawn anew in every frame.
        look.KeyMap = KeyMap.Cancel;
        var cancel = UnityEngine.Object.Instantiate(look.gameObject, look.transform.parent, false);
        look.KeyMap = KeyMap.L1;
        cancel.name = "ImageCancel";
        cancel.SetActive(false);
        var box = look.transform.parent.gameObject.AddComponent<LookBox>();
        (box.Look, box.Cancel, box.Down) = (look.gameObject, cancel, look.transform.parent.Find("TextDown")?.gameObject);
    }

    /// The second page's box 2 for the Simple control type. In the look-around view its words say how to leave it, which
    /// a look key that looks around there (W A S D) can't do: then it shows the Cancel key.
    sealed class LookBox : UnityEngine.MonoBehaviour
    {
        public UnityEngine.GameObject Look, Cancel, Down;

        void Update()
        {
            var input = SingletonMonoBehaviour<InputController>.Instance;
            bool cancel = Down != null && Down.activeSelf && SingletonMonoBehaviour<GlobalWork>.Instance.oujiViewMode[0] == 2 && input.Pad().IconType == IconType.Keybord && !LookKeys.Closes(input);
            if (Cancel.activeSelf == cancel) return;
            Cancel.SetActive(cancel);
            Look.SetActive(!cancel);
        }
    }

    static void SetLabelPair(UnityEngine.Transform root, string normal, string alternate, bool showAlternate)
    {
        var a = root.Find(normal);
        var b = root.Find(alternate);
        if (a == null || b == null) return;
        if (a.gameObject.activeSelf == showAlternate) a.gameObject.SetActive(!showAlternate);
        if (b.gameObject.activeSelf != showAlternate) b.gameObject.SetActive(showAlternate);
    }

    /// Player.DoStickSimulation2: true while the simulation blocks boosts
    /// (Tutorial A, page 1: SetTutorialA page 0 until step 3 selects page 2).
    public static bool BlocksEasyDash(GlobalWork global) =>
        EasyDash && global.u8GameMode == DefineEnum.GI_GMODE.GI_GMODE_TUTORIAL && global.siTutorial.u8Step < 3;
}
