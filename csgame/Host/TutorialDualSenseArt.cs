using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace KatamariReroll.Host;

/// The DualSense and PS3 pictures (tools/tutorial-art) in REROLL's PS slot,
/// shown while such a pad is the one in use; a DualShock 4 keeps REROLL's own.
/// Both sets share one canvas and stick positions. The antenna, and the logo on
/// the PS3 pad's PS button, are cut from REROLL's PS4 picture at runtime.
/// The stick movement and button state logic remain in TutorialJoypad.
public sealed class TutorialDualSenseArt
{
    /// Folder: under Art/. ArrowTip: the row of the picture (from the top) where page 2's L1/R1
    /// arrows end. Logo: the PS button gets the logo.
    internal sealed record Look(string Folder, float? ArrowTip, bool Logo);
    internal static readonly Look DualSense = new("TutorialDualSense", 88, false), Ps3 = new("TutorialPS3", 36, true);

    const float VerticalShift = -43f;
    // The slot's images are 1800x1100 units at scale 0.4; REROLL's PS4 picture is 1024x626 pixels on them.
    const float Scale = .4f, Ps4Pixel = 1800f / 1024f;
    // The middle of the PS3 picture's PS button, from the picture's centre (draw_ps3.py's PS_BUTTON).
    const float PsButtonUp = 550 - 412;
    // From the middle of REROLL's arrow image to its tip.
    const float ArrowHalf = 39;

    readonly TutorialJoypad.Status slot;
    readonly Image[] images;
    readonly Sprite[] original;
    readonly Vector3[] originalPositions;
    readonly Vector3 leftPosition, rightPosition, light1Position, light2Position, arrowLPosition, arrowRPosition;
    readonly TutorialPadPictures art;
    readonly List<GameObject> added = new();
    readonly Sprite antenna;
    Sprite logo;
    bool logoCut;
    Look applied;

    public TutorialDualSenseArt(TutorialJoypad.Status slot)
    {
        this.slot = slot;
        art = TutorialPadPictures.Current;
        images = new[] { slot.imgController1, slot.imgLStick, slot.imgRStick,
            slot.imgL1ButtonOn, slot.imgL1ButtonOff, slot.imgR1ButtonOn, slot.imgR1ButtonOff };
        original = Array.ConvertAll(images, image => image == null ? null : image.sprite);
        originalPositions = Array.ConvertAll(images, image => image == null ? Vector3.zero : image.transform.localPosition);
        leftPosition = slot.imgLStick.transform.localPosition;
        rightPosition = slot.imgRStick.transform.localPosition;
        light1Position = slot.objLight1 != null ? slot.objLight1.localPosition : Vector3.zero;
        light2Position = slot.objLight2 != null ? slot.objLight2.localPosition : Vector3.zero;
        arrowLPosition = slot.objArrowL != null ? slot.objArrowL.transform.localPosition : Vector3.zero;
        arrowRPosition = slot.objArrowR != null ? slot.objArrowR.transform.localPosition : Vector3.zero;
        // The antenna: x 490-528, top 125 rows.
        if (IsPs4Picture(original[0]?.texture))
            antenna = Sprite.Create(original[0].texture, new Rect(490, 626 - 125, 38, 125), new Vector2(.5f, .5f));
    }

    static bool IsPs4Picture(Texture2D texture) => texture != null && texture.width == 1024 && texture.height == 626;

    /// The picture for the pad in use, or null for REROLL's own.
    /// `KATAMARI_TEST_DUALSENSE=1` forces the DualSense for the virtual-pad harness.
    internal static Look Wanted()
    {
        if (Environment.GetEnvironmentVariable("KATAMARI_TEST_DUALSENSE") == "1") return DualSense;
        return Of(TutorialPads.Active());
    }

    internal static Look Of(Rewired.Joystick pad) => pad == null ? null : pad.isPs3 ? Ps3 : pad.isDualSense ? DualSense : null;

    public void Update()
    {
        var look = Wanted();
        if (look == applied) return;
        Sprite[] sprites = null;
        if (look != null)
        {
            // While the page is still clear there is time.
            if (!art.Ready(look) && !Seen()) return;
            sprites = art.Get(look);
            if (sprites == null) look = null; // a missing file: REROLL's own picture
            if (look == applied) return;
        }
        applied = look;
        Restore();
        if (look != null) Show(look, sprites);
        slot.Init();
    }

    bool Seen()
    {
        for (var at = slot.imgController1.transform; at != null; at = at.parent)
            if (at.GetComponent<CanvasGroup>() is { alpha: <= 0 }) return false;
        return true;
    }

    void Restore()
    {
        foreach (var layer in added) UnityEngine.Object.Destroy(layer);
        added.Clear();
        for (int i = 0; i < images.Length; i++)
        {
            if (images[i] == null) continue;
            images[i].sprite = original[i];
            images[i].transform.localPosition = originalPositions[i];
        }
        if (slot.objLight1 != null) slot.objLight1.localPosition = light1Position;
        if (slot.objLight2 != null) slot.objLight2.localPosition = light2Position;
        if (slot.objArrowL != null) slot.objArrowL.transform.localPosition = arrowLPosition;
        if (slot.objArrowR != null) slot.objArrowR.transform.localPosition = arrowRPosition;
        slot.imgL2ButtonOn = slot.imgL2ButtonOff = slot.imgR2ButtonOn = slot.imgR2ButtonOff = null;
    }

    void Show(Look look, Sprite[] sprites)
    {
        // Shift every visible part together so the shell top matches PS4/Xbox.
        var shift = new Vector3(0, VerticalShift, 0);
        for (int i = 0; i < images.Length; i++)
        {
            if (images[i] == null) continue;
            images[i].sprite = sprites[i];
            images[i].transform.localPosition = originalPositions[i] + shift;
        }
        // The centres of the pictures' stick caps in the 1800x1100 body canvas, at the slot's 0.4 scale.
        slot.imgLStick.transform.localPosition = new Vector3(-90.91f, -308.76f + VerticalShift, leftPosition.z);
        slot.imgRStick.transform.localPosition = new Vector3(91.05f, -308.76f + VerticalShift, rightPosition.z);
        // Source crop ball centre y=16/125; follow the translated antenna.
        if (slot.objLight1 != null) slot.objLight1.localPosition = new Vector3(-.7f, -62.3f + VerticalShift, light1Position.z);
        if (slot.objLight2 != null) slot.objLight2.localPosition = new Vector3(-.7f, -62.3f + VerticalShift, light2Position.z);
        if (look.ArrowTip is { } tip)
        {
            // REROLL's places are behind these pictures, whose shoulders are higher. The arrows stand
            // in the L1/R1 pictures' units, over the middle of the button, in front of L2/R2.
            float up = 550 - tip + ArrowHalf;
            if (slot.objArrowL != null) slot.objArrowL.transform.localPosition = new Vector3(-450, up, arrowLPosition.z);
            if (slot.objArrowR != null) slot.objArrowR.transform.localPosition = new Vector3(450, up, arrowRPosition.z);
        }
        var body = slot.imgController1;
        if (antenna != null)
        {
            // The antenna stands behind the shell; only the cone tip and ball show above it.
            var rect = Layer(body, antenna, "PlayStationAntenna");
            rect.sizeDelta = new Vector2(38, 125) * Ps4Pixel;
            rect.anchoredPosition = new Vector2(0f, -95f + VerticalShift);
            rect.SetSiblingIndex(body.transform.GetSiblingIndex());
        }
        if (look.Logo && PsLogo() is { } mark)
        {
            // The logo at the size REROLL draws it, its middle on the button's.
            var rect = Layer(body, mark, "PlayStationLogo");
            rect.sizeDelta = new Vector2(LogoWidth, LogoHeight) * Ps4Pixel;
            rect.localPosition = body.transform.localPosition
                + new Vector3(-LogoOffset * Ps4Pixel, PsButtonUp - LogoOffset * Ps4Pixel, 0) * Scale;
            rect.SetSiblingIndex(body.transform.GetSiblingIndex() + 1);
        }
        slot.imgL2ButtonOn = Trigger(slot.imgL1ButtonOff, sprites[7]); slot.imgL2ButtonOff = Trigger(slot.imgL1ButtonOff, sprites[8]);
        slot.imgR2ButtonOn = Trigger(slot.imgR1ButtonOff, sprites[9]); slot.imgR2ButtonOff = Trigger(slot.imgR1ButtonOff, sprites[10]);
        // TutorialJoypad lights them; when it has just been switched on it first runs in the next frame.
        slot.imgL2ButtonOn.enabled = slot.imgR2ButtonOn.enabled = false;
    }

    RectTransform Layer(Image source, Sprite sprite, string name)
    {
        var copy = UnityEngine.Object.Instantiate(source.gameObject, source.transform.parent, false);
        added.Add(copy);
        copy.name = name;
        copy.SetActive(true);
        copy.GetComponent<Image>().sprite = sprite;
        return (RectTransform)copy.transform;
    }

    Image Trigger(Image source, Sprite sprite)
    {
        var rect = Layer(source, sprite, source.gameObject.name + "_Trigger");
        rect.SetAsFirstSibling(); // Triggers sit behind the face and bumpers.
        return rect.GetComponent<Image>();
    }

    // ---- The PlayStation logo ----

    // The logo on REROLL's PS4 picture (pixels from the top left), inside the
    // PS button's flat face. The mark's own middle is half a pixel right of and
    // above the crop's.
    const int LogoLeft = 486, LogoTop = 359, LogoWidth = 34, LogoHeight = 28;
    const float LogoOffset = .5f;

    Sprite PsLogo()
    {
        if (logoCut) return logo;
        logoCut = true;
        return logo = CutLogo(original[0]?.texture);
    }

    /// REROLL's logo without the button behind it, or null (a plain button) when the picture is not the expected one.
    internal static Sprite CutLogo(Texture2D ps4)
    {
        if (!IsPs4Picture(ps4)) return null;
        // Imported textures may read back either way up: the antenna's ball is
        // at the top, and the picture is clear between the grips.
        bool bottomUp = ps4.GetPixel(509, 625 - 16).a > .5f;
        if (!bottomUp && ps4.GetPixel(509, 16).a <= .5f) return null;
        float Grey(int x, int y) // from the crop's top left
        {
            var c = ps4.GetPixel(LogoLeft + x, bottomUp ? 625 - LogoTop - y : LogoTop + y);
            return Mathf.GammaToLinearSpace((c.r + c.g + c.b) / 3 * c.a);
        }
        float face = Grey(4, 4), ink = 0;
        for (int y = 0; y < LogoHeight; y++)
        for (int x = 0; x < LogoWidth; x++) ink = Math.Max(ink, Grey(x, y));
        if (ink - face < .4f) return null;
        // Every pixel is the logo's grey over the button's: keep the first, as coverage. This canvas
        // blends linear values, so linear coverage gives REROLL's own edges.
        float grey = Mathf.LinearToGammaSpace(ink);
        var pixels = new Color[LogoWidth * LogoHeight];
        for (int y = 0; y < LogoHeight; y++)
        for (int x = 0; x < LogoWidth; x++)
        {
            float coverage = (Grey(x, y) - face) / (ink - face);
            pixels[(LogoHeight - 1 - y) * LogoWidth + x] = new Color(grey, grey, grey, coverage < .02f ? 0 : coverage);
        }
        var texture = new Texture2D(LogoWidth, LogoHeight) { name = "ps_logo" };
        texture.SetPixels(pixels);
        texture.Apply();
        return Sprite.Create(texture, new Rect(0, 0, LogoWidth, LogoHeight), new Vector2(.5f, .5f));
    }
}
