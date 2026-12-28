using System;
using System.Collections.Generic;
using MyGame.InputStatus;
using UnityEngine;

namespace KatamariReroll.Host;

/// Button prompts for pads REROLL never drew. REROLL's rule for which icon set
/// shows (PS icons for a Sony pad, Xbox icons for every other pad) is
/// unchanged; these only redraw a few of its icons so they show the buttons
/// the player is actually holding. Every icon starts from REROLL's own pixels,
/// read from the player's copy of the game.
///
/// PlayStation Back: PS4 REROLL's Back is the touchpad click (its pad table
/// reads DS4 button 13, and its text is "Pad Button", UI_SYS_191); PC REROLL
/// moved it to SHARE, a button PS4 and PS5 games can't use. On a DualShock 4
/// or DualSense the touchpad also presses Back (Compat/Rewired), and the Back
/// prompt shows the touchpad: a dark panel in the pad's shape with a dotted
/// texture, shaded with REROLL's own SHARE pill pixels. The touchscreen pad keeps REROLL's SHARE.
///
/// DualSense Options: REROLL's OPTIONS icon is an upright pill with the DS4's
/// printed label under it. On a DualSense the Options button is a short
/// capsule leaning about 11 degrees outward at the top, beside the touchpad,
/// with three bars printed above it. REROLL's pill pixels are resampled into
/// that tilted capsule, and the bars are drawn with the tutorial DualSense
/// art's proportions (tools/tutorial-art).
///
/// PS3 pad (Sixaxis, DualShock 3): Back is SELECT and Start is START, with no
/// touchpad. The pill keeps REROLL's pixels and only its printed label changes:
/// the letters are cut from REROLL's own SHARE and OPTIONS labels, with L cut
/// from the E and C from the O. The word is all that tells the two apart, so it
/// is drawn larger than REROLL's labels. "SELECT Button" and "START Button" are
/// REROLL's "SHARE Button" and "OPTIONS Button" with the word replaced (its own "START Button",
/// UI_SYS_169, is an Xbox pad's: Italian has another word for those).
///
/// Meta Quest Touch: the Quest build maps the grips to LB and RB (the triggers
/// are LT and RT, as on an Xbox pad). The LB and RB tabs keep REROLL's L and R
/// and say LG and RG (left and right grip): the B is cleared from REROLL's
/// tab and a G is drawn with the stroke width and height of REROLL's letters.
public static class PadPrompts
{
    /// The name QuestScreen gives the Touch controllers' virtual pad.
    public const string QuestTouchName = "Meta Quest Touch Controllers";
    const int Width = 320, Height = 160;
    // One REROLL icon has several redraws: SHARE is a touchpad or SELECT.
    static readonly Dictionary<(Texture2D, bool ps3), Texture2D> cache = new();

    /// REROLL's icon, or the version drawn for the pad showing it.
    public static Texture2D Apply(int padIndex, KeyMap key, IconType iconType, Texture2D original)
    {
        if (original == null || original.width != Width || original.height != Height) return original;
        bool ps3 = iconType == IconType.PS4 && key is (KeyMap.Back or KeyMap.Start) && IsPs3(padIndex);
        bool touchpad = !ps3 && iconType == IconType.PS4 && key == KeyMap.Back && SonyPad(padIndex) is { IsTouch: false };
        bool options = !ps3 && iconType == IconType.PS4 && key == KeyMap.Start && IsDualSense(padIndex);
        bool questGrip = iconType == IconType.PC && key is (KeyMap.L1 or KeyMap.R1) && IsQuestTouch(padIndex);
        if (!ps3 && !touchpad && !options && !questGrip) return PadColors.Apply(padIndex, key, iconType, original);
        if (cache.TryGetValue((original, ps3), out var drawn)) return drawn;
        if (original.godotTexture == null) return original; // its file couldn't be read yet
        drawn = ps3 ? DrawPs3Label(original, key) ?? original : touchpad ? DrawTouchpad(original) : options ? DrawOptions(original) : DrawQuestGrip(original, key == KeyMap.L1) ?? original;
        cache[(original, ps3)] = drawn;
        return drawn;
    }

    // ---- PlayStation confirm button and Triangle ----

    /// Setting key: "auto" (default), "cross" or "circle".
    public const string ConfirmSetting = Setup.SetupScreen.PsConfirmSetting;

    /// Whether Circle confirms (and Cross cancels) with PS icons. Auto keeps
    /// REROLL's rule, Circle in Japanese; Settings can fix either button. REROLL
    /// tests this wherever it swaps the buttons, prompts and texts included.
    public static bool CircleConfirms(DefineEnum.LANGUAGE language) =>
        Platform.GameSettings.GetString(ConfirmSetting, "auto") switch
        {
            "cross" => false,
            "circle" => true,
            _ => language == DefineEnum.LANGUAGE.JAPANESE,
        };

    /// What REROLL's icon and pad types don't tell a prompt already on screen (KeyImageCheck): whether
    /// Circle confirms, and which pad of its kind the icons are drawn for (Apply), which changes when a
    /// DualShock 4 gives way to a DualSense, and whether its buttons are colored (PadColors). A changed value means the picture is stale. Read once a
    /// frame per pad, for every prompt checks it each frame.
    public static int StateThisFrame(int padIndex, DefineEnum.LANGUAGE language)
    {
        if (padIndex < 0 || padIndex >= states.Length) return 0;
        ref var state = ref states[padIndex];
        var frame = Godot.Engine.GetProcessFrames();
        if (frame != state.Frame || language != state.Language)
            state = (frame, language, (int)Drawn(padIndex) << 2 | (PadColors.Shown(padIndex, SonyPad(padIndex) != null) ? 2 : 0) | (CircleConfirms(language) ? 1 : 0));
        return state.Value;
    }
    static readonly (ulong Frame, DefineEnum.LANGUAGE Language, int Value)[] states = NewStates();
    static (ulong, DefineEnum.LANGUAGE, int)[] NewStates()
    {
        var fresh = new (ulong, DefineEnum.LANGUAGE, int)[2];
        Array.Fill(fresh, (ulong.MaxValue, default, 0));
        return fresh;
    }

    /// Whether StateThisFrame is no longer the one a prompt was made for (`shown`, which takes the new one).
    public static bool Changed(ref int shown, int padIndex, DefineEnum.LANGUAGE language)
    {
        int state = StateThisFrame(padIndex, language);
        if (state == shown) return false;
        shown = state;
        return true;
    }

    /// REROLL's text id for the confirm button with PS icons, Circle or Cross, by CircleConfirms instead of the
    /// language alone. Any other id stays.
    public static string ConfirmTextId(string rerollId, DefineEnum.LANGUAGE language) =>
        rerollId is CircleText or CrossText ? CircleConfirms(language) ? CircleText : CrossText : rerollId;
    const string CircleText = "UI_SYS_177", CrossText = "UI_SYS_178";

    enum PadArt { Original, Sony, DualSense, QuestTouch, Ps3 }
    static PadArt Drawn(int padIndex) =>
        SonyPad(padIndex) is { } sony ? sony.IsTouch ? PadArt.Original : IsPs3(padIndex) ? PadArt.Ps3 : IsDualSense(padIndex) ? PadArt.DualSense : PadArt.Sony
        : QuestTouchConnected() && IsQuestTouch(padIndex) ? PadArt.QuestTouch : PadArt.Original;

    // Finding the last pad used polls every pad, so only where the Touch controllers' pad exists.
    static bool QuestTouchConnected()
    {
        foreach (var joystick in Rewired.ReInput.ConnectedJoysticks)
            if (joystick.rawName == QuestTouchName) return true;
        return false;
    }

    /// The options screen's controls panel: Back, as on PC, or Triangle with
    /// PS icons, as on PS4 REROLL (KatamariPauseController.PauseState).
    public static bool ControlsPanelDown(MyGame.InputPadBase pad) =>
        pad.IsDown(KeyMap.Back) || (pad.IconType == IconType.PS4 && pad.IsDown(KeyMap.Y));

    /// The options screen's Back prompt (controls panel) shows Triangle with PS icons.
    public static KeyMap OptionsHintKey(Component check, KeyMap key, int padIndex) =>
        key == KeyMap.Back && check.gameObject.scene.name == "Option"
        && SingletonMonoBehaviour<MyGame.InputController>.Instance.Pad(padIndex).IconType == IconType.PS4
            ? KeyMap.Y : key;

    /// PC REROLL's Japanese options screen opens the official site with Y. Never in the port (see IsOfficialSiteHint).
    public static bool OfficialSiteShortcut => false;

    /// PC REROLL's Japanese options screen shows "△ 公式サイトへ" (to the official
    /// site) for its Y shortcut. PS4 REROLL has no such shortcut and the port
    /// removed it (Triangle opens the controls panel), so the hint stays hidden.
    public static bool IsOfficialSiteHint(Component languageOnOff)
    {
        if (languageOnOff.gameObject.scene.name != "Option") return false;
        foreach (var check in languageOnOff.GetComponentsInChildren<KeyImageCheck>(true))
            if (check.IconKey == KeyMap.Y) return true;
        return false;
    }

    /// The text id for the Back button's name on PS icons: REROLL's PS4 "Pad
    /// Button" (UI_SYS_191) for a DualShock 4 or DualSense, "SELECT Button" for a
    /// PS3 pad, otherwise REROLL's PC text (SHARE, for the touchscreen pad's Share key).
    public static string BackTextId(string rerollId) => SonyPad(0) is { IsTouch: false } pad ? pad.isPs3 ? SelectTextId : "UI_SYS_191" : rerollId;

    /// The text id where REROLL names OPTIONS on PS icons: for a PS3 pad,
    /// "START Button", or its PC text for the title screen, "Press Start".
    public static string StartTextId(string rerollId) => SonyPad(0)?.isPs3 != true ? rerollId
        : rerollId switch { "UI_SYS_186" => StartTextIdPs3, "UI_SYS_244" => "UI_SYS_243", _ => rerollId };

    const string SelectTextId = "PORT_SELECT_BUTTON", StartTextIdPs3 = "PORT_START_BUTTON";

    /// Adds "SELECT Button" and "START Button" to REROLL's UI texts, made from its "SHARE Button" and "OPTIONS Button" in each language.
    public static void AddTexts(List<Entity_king_text.Param> texts)
    {
        Add(SelectTextId, "UI_SYS_185", "SHARE", "SELECT");
        Add(StartTextIdPs3, "UI_SYS_186", "OPTIONS", "START");
        void Add(string id, string from, string word, string by)
        {
            var source = texts.Find(text => text.TEXT_ID == from);
            if (source == null || texts.Exists(text => text.TEXT_ID == id)) return;
            texts.Add(new() { TEXT_ID = id, AUDIO_FILENAME = "", SPEAKER = "", TEXT_DATA = source.TEXT_DATA.ConvertAll(text => text?.Replace(word, by)) });
        }
    }

    // InputPadRewired.IconType shows PS icons for the first assigned joystick
    // named "DualShock"; that joystick decides which PlayStation pad is drawn.
    internal static Rewired.Joystick SonyPad(int padIndex)
    {
        var player = Rewired.ReInput.players.GetPlayer("Player" + padIndex);
        if (player == null) return null;
        foreach (var joystick in player.controllers.Joysticks)
            if (joystick.name.IndexOf("DualShock", StringComparison.Ordinal) > 0) return joystick;
        return null;
    }

    static bool IsDualSense(int padIndex) =>
        Environment.GetEnvironmentVariable("KATAMARI_TEST_DUALSENSE") == "1" || SonyPad(padIndex)?.isDualSense == true;

    static bool IsPs3(int padIndex) => SonyPad(padIndex)?.isPs3 == true;

    // Xbox icons show for every non-Sony pad. For Player 1 the last pad used
    // decides (every pad drives the Prince outside 2-player play, and a Quest
    // player may also pair a gamepad); other players use their first pad.
    static bool IsQuestTouch(int padIndex)
    {
        if (padIndex == 0) return TutorialPads.Active()?.rawName == QuestTouchName;
        var player = Rewired.ReInput.players.GetPlayer("Player" + padIndex);
        if (player == null) return false;
        foreach (var joystick in player.controllers.Joysticks) return joystick.rawName == QuestTouchName;
        return false;
    }

    // ---- PlayStation touchpad and DualSense Options ----

    // REROLL's pill (rows from the top): 66 px wide, its round cap from row 12
    // to 45, clean body down to row 108 (its label covers the rest).
    const float PillCenterX = 159.5f, PillHalfWidth = 33f, CapTop = 12f, CapBottom = 45f, BodyBottom = 108f;
    const int LabelTop = 111;
    // The DualSense capsule: 62 x 100 px, tilted 11 degrees, under a 36 px mark.
    const float HalfW = 31f, HalfL = 50f, Tilt = 11f, CenterX = 160f, CenterY = 106f, Gap = 8f, MarkHeight = 36f;
    const float Outline = 3.2f;
    static readonly Color White = new(1f, 1f, 1f, 1f);
    static readonly Color Edge = new(27 / 255f, 24 / 255f, 22 / 255f, 233 / 255f);

    // The touchpad: 216 px wide at the top and 120 px high, narrower at the
    // bottom with rounder corners, like the pad's. The space beside it keeps
    // the prompt's text as far away as a round button does. Its texture is
    // staggered rows of dots.
    const float PadHalfW = 108f, PadHalfH = 60f, PadTaper = 12f, PadTopRadius = 14f, PadBottomRadius = 34f, PadRim = 5f;
    const float DotRadius = 4.4f, DotStep = 19f, DotRow = 16.4f, DotInset = 15f;
    static readonly Color PadRimColor = new(225 / 255f, 225 / 255f, 228 / 255f, 1f), DotColor = new(222 / 255f, 222 / 255f, 226 / 255f, .8f);

    static Texture2D DrawTouchpad(Texture2D original)
    {
        var rows = TopDown(original, read => LabelPixels(read) >= LabelPixels(Flip(read)));
        var pixels = new Color[Width * Height];
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            float lx = x + .5f - CenterX, ly = y + .5f - Height / 2f;
            float d = Touchpad(lx, ly), coverage = Mathf.Clamp01(.5f - d);
            if (coverage <= 0) continue;
            // The middle of REROLL's pill, from its cap to its foot, shades the panel.
            var color = Sample(rows, PillCenterX, CapBottom + (ly + PadHalfH) / (2 * PadHalfH) * (BodyBottom - CapBottom));
            color = Over(PadRimColor, Mathf.Clamp01(1 + d / PadRim), color);
            // The nearest dot; only whole dots, clear of the rim.
            float row = Mathf.Round(ly / DotRow), shift = (int)row % 2 == 0 ? 0 : DotStep / 2;
            float dotX = Mathf.Round((lx - shift) / DotStep) * DotStep + shift, dotY = row * DotRow;
            if (Touchpad(dotX, dotY) < -DotInset)
                color = Over(DotColor, Mathf.Clamp01(DotRadius + .5f - Mathf.Sqrt((lx - dotX) * (lx - dotX) + (ly - dotY) * (ly - dotY))), color);
            color.a *= coverage;
            pixels[y * Width + x] = color;
        }
        return Texture(pixels, "key_touchpad");
    }

    // Distance to the touchpad's edge from its centre (ly runs top to bottom); negative inside.
    static float Touchpad(float lx, float ly)
    {
        float r = ly > 0 ? PadBottomRadius : PadTopRadius;
        float qx = Math.Abs(lx) - PadHalfW + PadTaper * (ly + PadHalfH) / (2 * PadHalfH) + r, qy = Math.Abs(ly) - PadHalfH + r;
        return Mathf.Sqrt(Math.Max(qx, 0) * Math.Max(qx, 0) + Math.Max(qy, 0) * Math.Max(qy, 0)) + Math.Min(Math.Max(qx, qy), 0) - r;
    }

    static Texture2D DrawOptions(Texture2D original)
    {
        // REROLL's white label sits at the bottom of the pill icons.
        var rows = TopDown(original, read => LabelPixels(read) >= LabelPixels(Flip(read)));
        // Options leans its top right, beside the touchpad's right edge.
        float angle = Tilt;
        float a = angle * Mathf.Deg2Rad, c = Mathf.Cos(a), s = Mathf.Sin(a);
        var pixels = new Color[Width * Height];
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            float dx = x + .5f - CenterX, dy = y + .5f - CenterY;
            float lx = dx * c + dy * s, ly = -dx * s + dy * c;
            float coverage = Mathf.Clamp01(.5f - Capsule(lx, ly));
            if (coverage <= 0) continue;
            var color = Sample(rows, PillCenterX + lx * PillHalfWidth / HalfW, PillRow(ly + HalfL));
            color.a *= coverage;
            pixels[y * Width + x] = color;
        }
        // The mark sits above the capsule on its axis, upright.
        float reach = HalfL + Gap + MarkHeight / 2;
        float markX = CenterX + reach * s, markY = CenterY - reach * c;
        var shapes = OptionsMark(markX, markY);
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            float d = Distance(shapes, x + .5f, y + .5f);
            if (d > Outline + 1) continue;
            ref var p = ref pixels[y * Width + x];
            p = Over(Edge, Mathf.Clamp01(Outline + .5f - d), p);
            p = Over(White, Mathf.Clamp01(.5f - d), p);
        }
        return Texture(pixels, "key_options_dualsense");
    }

    // Signed distance to the capsule, in its own axes (ly runs top to bottom).
    static float Capsule(float lx, float ly)
    {
        float qy = Math.Max(Math.Abs(ly) - (HalfL - HalfW), 0);
        return Mathf.Sqrt(lx * lx + qy * qy) - HalfW;
    }

    // REROLL's pill row for a distance from the capsule's top: its own cap for
    // the top end, then its body stretched over the rest (including the base,
    // which the capsule's outline rounds).
    static float PillRow(float fromTop)
    {
        if (fromTop < HalfW) return CapTop + fromTop * (CapBottom - CapTop) / HalfW;
        return CapBottom + (fromTop - HalfW) * (BodyBottom - CapBottom) / (2 * HalfL - HalfW);
    }

    static Color Sample(Color[] rows, float x, float y)
    {
        x = Mathf.Clamp(x - .5f, 0, Width - 1.001f); y = Mathf.Clamp(y - .5f, 0, Height - 1.001f);
        int x0 = (int)x, y0 = (int)y;
        float fx = x - x0, fy = y - y0;
        Color P(int px, int py) => rows[py * Width + px];
        return Color.Lerp(Color.Lerp(P(x0, y0), P(x0 + 1, y0), fx), Color.Lerp(P(x0, y0 + 1), P(x0 + 1, y0 + 1), fx), fy);
    }

    // Opaque white pixels in the label band.
    static int LabelPixels(Color[] rows)
    {
        int count = 0;
        for (int i = LabelTop * Width; i < rows.Length; i++)
            if (IsWhite(rows[i])) count++;
        return count;
    }

    // A rounded box: centre, half extents, clockwise angle in degrees, corner radius.
    readonly record struct Box(float X, float Y, float HalfW, float HalfH, float Angle, float Radius);

    // The Options bars: three equal bars in a 42:34 box (bars 6/34 tall at 0, 14, 28).
    static Box[] OptionsMark(float cx, float cy)
    {
        const float height = MarkHeight * .85f, width = height * 42f / 34f, bar = 7f;
        float top = cy - height / 2;
        var boxes = new Box[3];
        for (int i = 0; i < 3; i++)
            boxes[i] = new Box(cx, top + (i * 14 + 3) * height / 34, width / 2, bar / 2, 0, 1.5f);
        return boxes;
    }

    static float Distance(Box[] boxes, float x, float y)
    {
        float best = float.MaxValue;
        foreach (var b in boxes)
        {
            float a = b.Angle * Mathf.Deg2Rad, c = Mathf.Cos(a), s = Mathf.Sin(a);
            float dx = x - b.X, dy = y - b.Y;
            // Undo the clockwise (screen-space) rotation.
            float lx = dx * c + dy * s, ly = -dx * s + dy * c;
            float qx = Math.Abs(lx) - (b.HalfW - b.Radius), qy = Math.Abs(ly) - (b.HalfH - b.Radius);
            float outside = Mathf.Sqrt(Math.Max(qx, 0) * Math.Max(qx, 0) + Math.Max(qy, 0) * Math.Max(qy, 0));
            float d = outside + Math.Min(Math.Max(qx, qy), 0) - b.Radius;
            best = Math.Min(best, d);
        }
        return best;
    }

    // ---- PS3 SELECT and START ----

    // REROLL's label rows (from the top), and the pill's round end behind them.
    const int LettersTop = 112, LettersBottom = 156;
    const float PillBottom = 146f, LetterGap = 4f, LabelOutline = 3f;
    // At REROLL's size the words are 7 px high on a 720-line screen. SELECT is a little
    // condensed, and both sit left of the pill's middle: the button's text starts at the picture's edge.
    const float WordScale = 1.45f, WordWidth = 232f, WordCenterX = 152f;

    // A letter: its white coverage over the label rows.
    sealed record Glyph(float[] Ink, int Width);

    static Texture2D DrawPs3Label(Texture2D original, KeyMap key)
    {
        // REROLL's other pill has the rest of the letters.
        var other = SingletonMonoBehaviour<MyGame.InputController>.Instance.keyImage
            .GetPadTexture(IconType.PS4, key == KeyMap.Back ? KeyMap.Start : KeyMap.Back);
        return other == null || other.width != Width || other.height != Height ? null
            : key == KeyMap.Back ? DrawPs3Label(original, original, other, true) : DrawPs3Label(original, other, original, false);
    }

    internal static Texture2D DrawPs3Label(Texture2D pill, Texture2D share, Texture2D options, bool select)
    {
        Color[] Rows(Texture2D icon) => TopDown(icon, read => LabelPixels(read) >= LabelPixels(Flip(read)));
        var rows = Rows(pill);
        var s = Letters(Rows(share), 5);   // S H A R E
        var o = Letters(Rows(options), 7); // O P T I O N S
        if (s == null || o == null) return null;
        Glyph S = s[0], A = s[2], R = s[3], E = s[4], T = o[2];
        var word = select ? new[] { S, E, LetterL(E), E, LetterC(o[0]), T } : new[] { S, T, A, R, T };

        // The pill without its label: REROLL's clean rows, then a round end.
        var pixels = new Color[Width * Height];
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            var color = rows[Math.Min(y, (int)BodyBottom) * Width + x];
            float dx = x + .5f - PillCenterX, dy = Math.Max(y + .5f - (PillBottom - PillHalfWidth), 0);
            color.a *= Mathf.Clamp01(PillHalfWidth + .5f - Mathf.Sqrt(dx * dx + dy * dy));
            pixels[y * Width + x] = y <= BodyBottom ? rows[y * Width + x] : color;
        }

        // The word, evenly spaced, then REROLL's dark halo around it.
        const int height = LettersBottom - LettersTop;
        float total = -LetterGap;
        foreach (var letter in word) total += letter.Width + LetterGap;
        var ink = new float[Width * height];
        float left = PillCenterX - total / 2;
        foreach (var letter in word)
        {
            int start = Mathf.RoundToInt(left);
            for (int y = 0; y < height; y++)
            for (int x = 0; x < letter.Width; x++)
                ink[y * Width + start + x] = Math.Max(ink[y * Width + start + x], letter.Ink[y * letter.Width + x]);
            left += letter.Width + LetterGap;
        }
        // Enlarged, its bottom row where REROLL's is.
        int wordTop = LettersBottom - Mathf.CeilToInt(height * WordScale), wordHeight = LettersBottom - wordTop;
        ink = Enlarge(ink, height, wordHeight, Math.Min(WordScale, WordWidth / total));
        const int reach = (int)LabelOutline + 1;
        for (int y = wordTop - reach; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            float halo = 0;
            for (int dy = -reach; dy <= reach; dy++)
            for (int dx = -reach; dx <= reach; dx++)
            {
                int ix = x + dx, iy = y + dy - wordTop;
                if (ix < 0 || ix >= Width || iy < 0 || iy >= wordHeight) continue;
                halo = Math.Max(halo, ink[iy * Width + ix] * Mathf.Clamp01(LabelOutline + .5f - Mathf.Sqrt(dx * dx + dy * dy)));
            }
            ref var p = ref pixels[y * Width + x];
            p = Over(new Color(0, 0, 0, .5f), halo, p);
            int row = y - wordTop;
            if (row >= 0 && row < wordHeight) p = Over(White, ink[row * Width + x], p);
        }
        return Texture(pixels, select ? "key_select_ps3" : "key_start_ps3");
    }

    static float[] Enlarge(float[] ink, int height, int newHeight, float widthScale)
    {
        float At(int x, int y) => x < 0 || x >= Width || y < 0 || y >= height ? 0 : ink[y * Width + x];
        var large = new float[Width * newHeight];
        for (int y = 0; y < newHeight; y++)
        for (int x = 0; x < Width; x++)
        {
            float sx = (x + .5f - WordCenterX) / widthScale + PillCenterX - .5f, sy = height - (newHeight - y - .5f) / WordScale - .5f;
            int x0 = Mathf.FloorToInt(sx), y0 = Mathf.FloorToInt(sy);
            float top = Mathf.Lerp(At(x0, y0), At(x0 + 1, y0), sx - x0), bottom = Mathf.Lerp(At(x0, y0 + 1), At(x0 + 1, y0 + 1), sx - x0);
            large[y * Width + x] = Mathf.Lerp(top, bottom, sy - y0);
        }
        return large;
    }

    // The label's letters, left to right; null unless there are `count`. No
    // column of white pixels touches two letters in REROLL's labels.
    static List<Glyph> Letters(Color[] rows, int count)
    {
        const int height = LettersBottom - LettersTop;
        var letters = new List<Glyph>();
        int start = -1;
        for (int x = 0; x <= Width; x++)
        {
            bool white = false;
            for (int y = LettersTop; x < Width && y < LettersBottom; y++) white |= IsWhite(rows[y * Width + x]);
            if (white && start < 0) start = x;
            if (white || start < 0) continue;
            // A pixel to each side holds the smoothed edge.
            int left = start - 1, width = x - start + 2;
            if (left < 0 || left + width > Width) return null;
            var ink = new float[width * height];
            for (int y = 0; y < height; y++)
            for (int i = 0; i < width; i++)
            {
                // The halo and the pill behind the letters stay below .3.
                var c = rows[(LettersTop + y) * Width + left + i];
                ink[y * width + i] = Mathf.Clamp01((Math.Min(c.r, Math.Min(c.g, c.b)) * c.a - .3f) / .6f);
            }
            // Those side pixels can also hold the next letter's edge (the P's beside the T).
            for (int y = 0; y < height; y++)
            {
                ink[y * width] = Math.Min(ink[y * width], ink[y * width + 1]);
                ink[(y + 1) * width - 1] = Math.Min(ink[(y + 1) * width - 1], ink[(y + 1) * width - 2]);
            }
            letters.Add(new(ink, width));
            start = -1;
        }
        return letters.Count == count ? letters : null;
    }

    // The E's stem and bottom arm.
    static Glyph LetterL(Glyph e)
    {
        var (top, bottom, stroke) = Measure(e);
        var ink = new float[e.Ink.Length];
        for (int y = 0; y < ink.Length / e.Width; y++)
        for (int x = 0; x < e.Width; x++)
        {
            float px = x + .5f, py = y + .5f, half = stroke / 2;
            // Above the arm only the stem stays; its top end is round like REROLL's.
            float stem = Mathf.Clamp01(half + .5f - Segment(px, py, 1 + half, top + half, 1 + half, bottom - half));
            ink[y * e.Width + x] = y >= bottom - stroke - 1 ? e.Ink[y * e.Width + x] : stem;
        }
        return new(ink, e.Width);
    }

    // The O, open at the right, with round ends like REROLL's S.
    static Glyph LetterC(Glyph o)
    {
        var (top, bottom, stroke) = Measure(o);
        float cy = (top + bottom) / 2, open = (bottom - top) * .2f, half = stroke / 2;
        var ink = (float[])o.Ink.Clone();
        for (int y = 0; y < ink.Length / o.Width; y++)
        for (int x = o.Width / 2; x < o.Width; x++)
        {
            float py = y + .5f, away = Math.Abs(py - cy);
            if (away >= open + half) continue;
            // Each end's cap sits on the ring's own middle line at that height.
            float t = (open + half) / ((bottom - top) / 2 - half);
            float ex = o.Width / 2f + (o.Width / 2f - 1 - half) * Mathf.Sqrt(1 - t * t), ey = cy + (py < cy ? -1 : 1) * (open + half);
            float d = Mathf.Sqrt((x + .5f - ex) * (x + .5f - ex) + (py - ey) * (py - ey));
            ink[y * o.Width + x] = Math.Min(ink[y * o.Width + x], Mathf.Clamp01(half + .5f - d));
        }
        return new(ink, o.Width);
    }

    // A letter's rows and its stroke: the left side's width at mid height.
    static (float top, float bottom, float stroke) Measure(Glyph letter)
    {
        int height = letter.Ink.Length / letter.Width, top = height, bottom = 0;
        for (int i = 0; i < letter.Ink.Length; i++)
            if (letter.Ink[i] > .5f) { top = Math.Min(top, i / letter.Width); bottom = Math.Max(bottom, i / letter.Width + 1); }
        float stroke = 0;
        // Between the E's arms, where only its stem is inked.
        int row = top + (bottom - top) * 3 / 10;
        for (int x = 0; x < letter.Width / 2; x++) stroke += letter.Ink[row * letter.Width + x];
        return (top, bottom, stroke);
    }

    // ---- Meta Quest Touch grips ----

    // REROLL's letter rows (from the top) lie inside this band on every tab.
    const int LetterBandTop = 25, LetterBandBottom = 135;

    static Texture2D DrawQuestGrip(Texture2D original, bool left)
    {
        // The LB and RB tabs have one rounded top corner: narrower at the top.
        var pixels = TopDown(original, rows => OpaqueSpan(rows, 24) < OpaqueSpan(rows, Height - 25));
        // REROLL's two letters: the first keeps (L or R), the second (B) goes.
        var runs = new List<(int start, int end)>();
        int top = Height, bottom = -1, runStart = -1;
        for (int x = 0; x <= Width; x++)
        {
            bool ink = false;
            for (int y = LetterBandTop; x < Width && y < LetterBandBottom; y++)
                if (IsWhite(pixels[y * Width + x])) { ink = true; top = Math.Min(top, y); bottom = Math.Max(bottom, y); }
            if (ink && runStart < 0) runStart = x;
            if (!ink && runStart >= 0) { runs.Add((runStart, x - 1)); runStart = -1; }
        }
        if (runs.Count != 2) return null;
        // The stroke: the first letter's stem, at its narrowest across the
        // middle rows (clear of L's foot and R's bowl).
        float stroke = float.MaxValue;
        for (int y = top + (bottom - top) * 3 / 10; y <= bottom - (bottom - top) / 5; y++)
        {
            int x = runs[0].start;
            while (x < Width && !IsWhite(pixels[y * Width + x])) x++;
            int start = x;
            while (x < Width && IsWhite(pixels[y * Width + x])) x++;
            if (x > start) stroke = Math.Min(stroke, x - start);
        }
        if (stroke < 4 || stroke > 30) return null;
        // Clear the B with the tab's own colour from the gap between the
        // letters (the tab only shades top to bottom).
        int gap = (runs[0].end + runs[1].start) / 2;
        for (int y = top - 3; y <= bottom + 3; y++)
        for (int x = gap + 1; x <= Math.Min(runs[1].end + 4, Width - 1); x++)
            pixels[y * Width + x] = pixels[y * Width + gap];
        // The G: as tall as REROLL's letters, round top and bottom joined by
        // straight sides, open at the upper right, with a crossbar at the
        // middle and its right side running down from the bar.
        float height = bottom + 1 - top;
        float outer = height * .37f, r = outer - stroke / 2;
        float cx = runs[1].start + outer, upper = top + outer, lower = bottom + 1 - outer;
        float bar = (top + bottom + 1) / 2f + stroke / 2;
        for (int y = top - 2; y <= bottom + 2; y++)
        for (int x = runs[1].start - 2; x <= Math.Min((int)(cx + outer) + 2, Width - 1); x++)
        {
            float px = x + .5f, py = y + .5f;
            float d = Math.Min(Math.Min(
                Arc(px, py, cx, upper, r, 30, 180),
                Arc(px, py, cx, lower, r, -180, 0)), Math.Min(Math.Min(
                Segment(px, py, cx - r, upper, cx - r, lower),
                Segment(px, py, cx + r, bar, cx + r, lower)),
                Segment(px, py, cx + stroke * .3f, bar, cx + r, bar)));
            float coverage = Mathf.Clamp01(.5f - (d - stroke / 2));
            if (coverage > 0) pixels[y * Width + x] = Over(White, coverage, pixels[y * Width + x]);
        }
        return Texture(pixels, left ? "key_lg_quest" : "key_rg_quest");
    }

    // Distance to a circular arc (angles in degrees, counterclockwise from
    // +x with y up), with round ends.
    static float Arc(float x, float y, float cx, float cy, float r, float from, float to)
    {
        float dx = x - cx, dy = cy - y;
        float angle = Mathf.Atan2(dy, dx) * Mathf.Rad2Deg;
        if (angle >= from && angle <= to) return Math.Abs(Mathf.Sqrt(dx * dx + dy * dy) - r);
        float End(float degrees)
        {
            float a = degrees * Mathf.Deg2Rad, ex = cx + r * Mathf.Cos(a), ey = cy - r * Mathf.Sin(a);
            return Mathf.Sqrt((x - ex) * (x - ex) + (y - ey) * (y - ey));
        }
        return Math.Min(End(from), End(to));
    }

    static float Segment(float x, float y, float ax, float ay, float bx, float by)
    {
        float vx = bx - ax, vy = by - ay, wx = x - ax, wy = y - ay;
        float t = Mathf.Clamp01((wx * vx + wy * vy) / (vx * vx + vy * vy));
        float ex = wx - t * vx, ey = wy - t * vy;
        return Mathf.Sqrt(ex * ex + ey * ey);
    }

    static int OpaqueSpan(Color[] rows, int y)
    {
        int first = -1, last = -1;
        for (int x = 0; x < Width; x++)
            if (rows[y * Width + x].a > .25f) { if (first < 0) first = x; last = x; }
        return first < 0 ? 0 : last - first;
    }

    // ---- Shared ----

    static bool IsWhite(Color c) => c is { a: > .9f, r: > .9f, g: > .9f, b: > .9f };

    // REROLL's pixels with the top row first. Imported sprite textures may
    // read back either way up, so a test on the icon's shape decides.
    static Color[] TopDown(Texture2D original, Func<Color[], bool> isTopDown)
    {
        var rows = original.GetPixels();
        return isTopDown(rows) ? rows : Flip(rows);
    }

    static Color[] Flip(Color[] rows)
    {
        var flipped = new Color[rows.Length];
        for (int y = 0; y < Height; y++)
            Array.Copy(rows, y * Width, flipped, (Height - 1 - y) * Width, Width);
        return flipped;
    }

    // A new texture takes Unity's bottom-up rows, whichever way the source read back.
    static Texture2D Texture(Color[] topDown, string name)
    {
        var texture = new Texture2D(Width, Height) { name = name };
        texture.SetPixels(Flip(topDown));
        texture.Apply();
        texture.Reduced = new(texture.BottomRowFirst);
        return texture;
    }

    static Color Over(Color top, float coverage, Color under)
    {
        float a = top.a * coverage;
        if (a <= 0) return under;
        float outA = a + under.a * (1 - a);
        if (outA <= 0) return new Color(0, 0, 0, 0);
        return new Color(
            (top.r * a + under.r * under.a * (1 - a)) / outA,
            (top.g * a + under.g * under.a * (1 - a)) / outA,
            (top.b * a + under.b * under.a * (1 - a)) / outA,
            outA);
    }
}
