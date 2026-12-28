using System.Collections.Generic;
using MyGame;
using MyGame.InputStatus;
using KatamariReroll.Host.Render;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Autoload on REROLL's title save screen (Title2; Settings → Saves; on in
/// Chef's choice): the Prince starts in front of the last-played save, and
/// "Continuing m in 3" counts down under the logo, in a ring that runs down with it. At zero, or at once with OK
/// or the forward input, he rolls into the letter with REROLL's own animation and
/// the game continues without REROLL's question. Anything else the player does
/// stops the countdown for good and leaves REROLL's own screen.
///
/// Which save, and when it doesn't count down: SaveFlow.TitleSlot. With autoload
/// off, nothing here runs and the screen is REROLL's.
public static class AutoloadTitle
{
    // In REROLL's six languages (JP, EN, FR, DE, IT, ES). Drafts except the
    // English: they need a native reader's check. {0} is the letter's picture.
    internal static readonly string[] CountText =
    {
        "{0}をつづけます… {1}", "Continuing {0} in {1}", "Reprise de {0} dans {1}",
        "Weiter mit {0} in {1}", "La partita {0} continua tra {1}", "Continuando {0} en {1}",
    };
    internal static readonly string[] MoveText =
    {
        "王子を動かすと、ほかのデータをえらべます", "Move to choose another game", "Bougez pour choisir une autre partie",
        "Beweg dich, um ein anderes Spiel zu wählen", "Muoviti per scegliere un'altra partita", "Muévete para elegir otra partida",
    };
    // REROLL's own pictures of the letters, as its "Continue m game?" question uses them.
    static readonly string[] Letters = { "<sprite=\"Sprite Packer\" index=2 tint=1>", "<sprite=\"Sprite Packer\" index=1 tint=1>", "<sprite=\"Sprite Packer\" index=0 tint=1>" };

    internal const int TextSize = 36;
    internal const float MoveWidth = 1100f;
    // The ring around the number, and the space between it and the words.
    internal const float RingSize = 63f, RingWidth = 7.5f, RingGap = 18f;

    static AutoloadWatch watch;
    static U.UI.Text label;
    static U.UI.Image[] cards;

    /// The game window has the player's attention. A test window never gets focus: harnesses replace this.
    public static System.Func<bool> Focused = () => Godot.DisplayServer.WindowIsFocused();

    /// Title2Manager, before the save screen shows: puts the Prince in front of the slot
    /// and, when it will count down, watches for the player from now on.
    public static void Open(Title2Manager manager, CoroCoroController corocoro)
    {
        (watch, label, cards) = (null, null, null);
        if (SaveFlow.AutoloadOn)
        {
            // Kept even when no save can be read: one may come back (SaveTrouble).
            cards = OptionsPage.Field<U.UI.Image[]>(manager, "_image_saveData");
            label = OptionsPage.Field<U.UI.Text>(manager, "_text_newGame");
        }
        int slot = SaveFlow.TitleSlot(Godot.Input.IsKeyPressed(Godot.Key.Shift), out bool countDown);
        if (slot < 0) return;
        corocoro.PortStartAt(slot);
        AutosaveUi.MarkTitle(label, cards);
        if (!countDown) return;
        watch = manager.gameObject.AddComponent<AutoloadWatch>();
        (watch.Slot, watch.Cards, watch.Label) = (slot, cards, label);
        watch.NoData = OptionsPage.Field<U.UI.Text[]>(manager, "_text_noData")[slot];
        watch.Guide = OptionsPage.Field<U.GameObject>(manager, "_go_uiGuide");
        watch.Selector = OptionsPage.Field<Title2Selector>(manager, "_title2Selector");
        watch.Question = OptionsPage.Field<UIDialogYesNo>(manager, "_uiDialogYesNo").textMP_description;
    }

    /// A panel opened over the game (⌘,), which stops every script until it closes.
    internal static void Paused() { if (watch != null) watch.Pause(); }

    /// The panel closed: the last-used slot or autosave may have been changed in it.
    internal static void Resumed() { if (label != null) AutosaveUi.MarkTitle(label, cards); }

    /// Title2Manager.StartSplash, the save screen is up: false when the player controls it as in REROLL.
    public static bool CountDown() => watch != null && watch.Begin();

    /// Title2Manager.ShowDialog: the Prince caught the letter by autoload, so REROLL's question isn't asked.
    public static bool Continuing => watch != null && watch.Rolling;

    /// The line's words before and after the number.
    internal static (string Before, string After) Words(int language, int slot)
    {
        var text = OptionsPage.Pick(CountText, language);
        // The picture of m has its own space around it, as REROLL's question knows.
        if (slot == 1) text = text.Replace(" {0}", "{0}").Replace("{0} ", "{0}");
        var parts = text.Replace("{0}", Letters[slot]).Split("{1}");
        return (parts[0].TrimEnd(), parts[1].TrimStart());
    }

    /// Where the middles of the words and the ring go, for the whole line to be centered. The ring
    /// stays there for all three numbers.
    internal static (float Before, float Ring, float After, float Width) Line(float before, float after)
    {
        float ring = before > 0f ? before + RingGap : 0f, rest = ring + RingSize + (after > 0f ? RingGap : 0f), width = rest + after;
        return (before / 2f - width / 2f, ring + RingSize / 2f - width / 2f, rest + after / 2f - width / 2f, width);
    }
}

/// The countdown's rules, without the scene.
public sealed class AutoloadCountdown
{
    public const float Seconds = 3f;
    public enum Result { Waiting, Continue, Stopped }

    /// One frame of the player's input. Press flags are edges, never held state.
    public struct Input
    {
        public U.Vector2 Left, Right; // sticks and their keys, up positive
        public bool Ok, Other;        // Other: cancel or any other button, key or click
        public U.Vector2 Pointer;     // in screen heights
        public bool OnCard;
    }

    // A push reaches where REROLL turns the Prince, this far from where the stick rests. The rest
    // follows a stick that drifts outward this slowly (per second), and a released one at once.
    const float Push = 0.4f, FromRest = 0.3f, Drift = 0.25f;
    // One stick held forward this long isn't the first half of both: the player is steering.
    const float OneForward = 0.4f;
    const float PointerMove = 0.01f;
    const float Settle = 0.2f;
    // At least this long to stop it after coming back.
    const float AfterPause = 1f;

    Stick left, right;
    U.Vector2 pointer;
    float oneForward, settling = Settle;

    public float Left { get; private set; } = Seconds;
    /// What the ring shows of it, 1 to 0. It never grows: after a pause that gave time back (AfterPause) it
    /// runs down slower.
    public float Ring { get; private set; } = 1f;
    public Result State { get; private set; }
    public int Number => U.Mathf.Clamp(U.Mathf.CeilToInt(Left), 1, (int)Seconds);

    /// The window is away or a panel is open. What the player did meanwhile doesn't count,
    /// nor the click or button that brought the game back.
    public void Pause()
    {
        settling = Settle;
        Left = U.Mathf.Max(Left, AfterPause);
    }

    /// For good: autoload was turned off or another save was chosen in the panel, or the save is gone.
    public void Stop() => State = Result.Stopped;

    /// `counting`: the save screen is up. Before that, input already decides.
    public Result Tick(float seconds, in Input input, bool counting)
    {
        if (State != Result.Waiting) return State;
        if (settling > 0f)
        {
            settling -= seconds;
            left.Rest = input.Left;
            right.Rest = input.Right;
            pointer = input.Pointer;
            oneForward = 0f;
            return State;
        }
        if (counting)
        {
            Ring *= U.Mathf.Max(Left - seconds, 0f) / Left;
            Left -= seconds;
        }
        bool leftPushed = left.Pushed(input.Left, seconds), rightPushed = right.Pushed(input.Right, seconds);
        bool leftUp = leftPushed && IsUp(input.Left), rightUp = rightPushed && IsUp(input.Right);
        oneForward = leftUp != rightUp ? oneForward + seconds : 0f;
        if (pointer == U.Vector2.zero) pointer = input.Pointer; // no mouse event yet
        bool pointed = input.OnCard && (input.Pointer - pointer).magnitude > PointerMove;

        if (input.Other || leftPushed && !leftUp || rightPushed && !rightUp || oneForward > OneForward || pointed) return State = Result.Stopped;
        if (input.Ok || leftUp && rightUp || Left <= 0f) State = Result.Continue;
        return State;
    }

    static bool IsUp(U.Vector2 stick) => stick.y > U.Mathf.Abs(stick.x);

    struct Stick
    {
        public U.Vector2 Rest;

        public bool Pushed(U.Vector2 now, float seconds)
        {
            Rest = now.magnitude < Rest.magnitude ? now : (U.Vector2)U.Vector3.MoveTowards(Rest, now, Drift * seconds);
            return now.magnitude > Push && (now - Rest).magnitude > FromRest;
        }
    }
}

/// Runs the countdown on the title's save screen: reads the player, draws the two
/// lines in place of REROLL's footer, and hands the screen over when it ends.
public sealed class AutoloadWatch : U.MonoBehaviour
{
    // REROLL's 1920 x 1080 canvas units.
    const float CountY = 138f, MoveY = -443f;

    internal int Slot;
    internal U.UI.Image[] Cards;
    internal U.UI.Text Label, NoData;
    internal U.GameObject Guide;
    internal Title2Selector Selector;
    internal TMPro.TextMeshProUGUI Question;
    /// The Prince is rolling into the letter by himself.
    internal bool Rolling { get; private set; }

    readonly AutoloadCountdown countdown = new();
    U.GameObject line;
    TMPro.TextMeshProUGUI number;
    CountdownRing ring;
    float ringX;
    U.UI.Text move;
    int shown;

    /// The save screen is up. False when the player already stopped the countdown.
    internal bool Begin()
    {
        if (NoData.gameObject.activeSelf) countdown.Stop(); // the file went away since Open()
        if (countdown.State == AutoloadCountdown.Result.Stopped) return false;
        Guide.SetActive(false);
        if (countdown.State == AutoloadCountdown.Result.Continue) { Roll(); return true; }
        DrawLine();
        move = ((U.GameObject)U.Object.Instantiate(Label.gameObject, Label.transform.parent)).GetComponent<U.UI.Text>();
        if (move.GetComponent<UITextLocalizer>() is { } localizer) DestroyImmediate(localizer);
        Place(move.rectTransform, "Text_AutoloadMove", MoveY);
        move.alignment = U.TextAnchor.MiddleCenter;
        move.fontSize = AutoloadTitle.TextSize;
        move.color = new U.Color(0.43f, 0.43f, 0.43f);
        move.text = OptionsPage.Pick(AutoloadTitle.MoveText, Language);
        Show();
        return true;
    }

    void DrawLine()
    {
        var parent = (U.RectTransform)Centered(new U.GameObject("AutoloadCount", true), Label.transform.parent, 0f, CountY);
        line = parent.gameObject;
        var (before, after) = AutoloadTitle.Words(Language, Slot);
        var (left, right) = (Words("Text_AutoloadCount", before), Words("Text_AutoloadAfter", after));
        number = Words("Text_AutoloadNumber", "3");
        var places = AutoloadTitle.Line(NativeCanvas.LineWidth(left), NativeCanvas.LineWidth(right));
        left.rectTransform.anchoredPosition = new U.Vector2(places.Before, 0f);
        right.rectTransform.anchoredPosition = new U.Vector2(places.After, 0f);
        ringX = places.Ring;
        float ringY = NativeCanvas.InkCenter(number).y;
        Circle("Image_AutoloadTrack", new U.Color32(205, 205, 205, 255));
        ring = Circle("Image_AutoloadRing", new U.Color32(228, 58, 131, 255));

        TMPro.TextMeshProUGUI Words(string name, string words)
        {
            var copy = (U.GameObject)U.Object.Instantiate(Question.gameObject, parent);
            copy.name = name;
            Centered(copy, parent, 0f, 0f);
            var text = copy.GetComponent<TMPro.TextMeshProUGUI>();
            text.rectTransform.sizeDelta = new U.Vector2(AutoloadTitle.MoveWidth, text.rectTransform.sizeDelta.y);
            text.fontSize = AutoloadTitle.TextSize;
            text.color = new U.Color(0.3f, 0.3f, 0.3f);
            text.text = words;
            return text;
        }

        CountdownRing Circle(string name, U.Color color)
        {
            var circle = new U.GameObject(name, true).AddComponent<CountdownRing>();
            Centered(circle.gameObject, parent, ringX, ringY);
            circle.rectTransform.sizeDelta = new U.Vector2(AutoloadTitle.RingSize, AutoloadTitle.RingSize);
            (circle.color, circle.Width, circle.raycastTarget) = (color, AutoloadTitle.RingWidth, false);
            return circle;
        }
    }

    static U.Transform Centered(U.GameObject go, U.Transform parent, float x, float y)
    {
        var rect = (U.RectTransform)go.transform;
        if (rect.parent != parent) rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = rect.pivot = new U.Vector2(0.5f, 0.5f);
        rect.anchoredPosition = new U.Vector2(x, y);
        go.SetActive(true);
        return rect;
    }

    internal void Pause() => countdown.Pause();

    static int Language => (int)SingletonMonoBehaviour<GlobalWork>.Instance.language;

    static void Place(U.RectTransform rect, string name, float y)
    {
        rect.name = name;
        rect.sizeDelta = new U.Vector2(AutoloadTitle.MoveWidth, rect.sizeDelta.y);
        rect.anchoredPosition = new U.Vector2(0f, y);
        rect.gameObject.SetActive(true);
    }

    void Show()
    {
        ring.Amount = countdown.Ring;
        if (shown == countdown.Number) return;
        shown = countdown.Number;
        number.text = shown.ToString();
        number.rectTransform.anchoredPosition = new U.Vector2(ringX - NativeCanvas.InkCenter(number).x, 0f);
    }

    void Update()
    {
        if (countdown.State != AutoloadCountdown.Result.Waiting) return;
        if (!AutoloadTitle.Focused()) { countdown.Pause(); return; }

        if (!SaveFlow.Autoloads(Slot)) countdown.Stop(); // changed in the panel
        var result = countdown.Tick(U.Mathf.Min(U.Time.deltaTime, 0.1f), Read(), line != null);
        if (line == null) return; // Begin() acts on it
        if (result == AutoloadCountdown.Result.Waiting) { Show(); return; }
        Destroy(line);
        Destroy(move.gameObject);
        if (result == AutoloadCountdown.Result.Continue) { Roll(); return; }
        Guide.SetActive(true);
        Selector.gameObject.SetActive(true);
    }

    void Roll()
    {
        Rolling = true;
        Godot.GD.Print($"[autoload] slot {Slot + 1}");
        Selector.PortForward();
    }

    AutoloadCountdown.Input Read()
    {
        var controller = SingletonMonoBehaviour<InputController>.Instance;
        var pad = controller.Pad();
        var input = new AutoloadCountdown.Input
        {
            Left = pad.GetAxis(StickMap.StickLeft),
            Right = pad.GetAxis(StickMap.StickRight),
            Ok = controller.IsSelectDown(0, isMouse: false),
            Other = controller.IsChancelDown(0),
        };
        // OK and cancel are A and B, or swapped; the sticks press the four directions too.
        // Ctrl is REROLL's R3, and the start of a shortcut.
        bool control = U.Input.GetKey(U.KeyCode.LeftControl) || U.Input.GetKey(U.KeyCode.RightControl);
        for (var key = KeyMap.X; key <= KeyMap.R2; key++) input.Other |= pad.IsDown(key) && !(control && key == KeyMap.R3);
        for (int i = 0; i < 4; i++) input.Other |= pad.IsDown(KeyMap.Left + i) && !pad.IsPush(KeyMap.StickLeftLeft + i);
        // Keys REROLL doesn't use, and clicks.
        input.Other |= U.Input.anyKeyDown && !control && controller.GetKeyboardInput() == 0 && OtherKeyDown();

        U.Vector2 pointer = U.Input.mousePosition;
        input.Pointer = pointer / U.Screen.height;
        foreach (var card in Cards) input.OnCard |= U.RectTransformUtility.RectangleContainsScreenPoint(card.rectTransform, pointer);
        return input;
    }

    /// Not system shortcuts (⌘Tab, ⌘, Ctrl+, and Alt+Tab) or keys like Caps Lock.
    static bool OtherKeyDown()
    {
        if (U.Input.GetKey(U.KeyCode.LeftCommand) || U.Input.GetKey(U.KeyCode.RightCommand) || U.Input.GetKey(U.KeyCode.LeftAlt) || U.Input.GetKey(U.KeyCode.RightAlt)) return false;
        for (var key = U.KeyCode.Backspace; key <= U.KeyCode.Mouse6; key++)
            if (key is not (>= U.KeyCode.F1 and <= U.KeyCode.F15 or U.KeyCode.CapsLock or U.KeyCode.Numlock or U.KeyCode.ScrollLock or U.KeyCode.Print)
                && U.Input.GetKeyDown(key)) return true;
        return false;
    }
}
