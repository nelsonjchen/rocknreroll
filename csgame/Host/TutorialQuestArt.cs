using System;
using System.IO;
using UnityEngine;
using UnityEngine.UI;

namespace KatamariReroll.Host;

/// The Meta Quest Touch controller pair on the tutorial's controller page. It
/// uses REROLL's Joy-Con pair slot ("Switch"), which PC REROLL ships but never
/// shows: two separate controllers, each with its own antenna and light, and
/// sticks that move on their own. The Touch bodies, grips and stick caps are
/// drawn by tools/tutorial-art/draw_quest_touch.py on the Joy-Con sprites' grid;
/// the antennas are REROLL's own, cut from its Joy-Con pictures at runtime.
/// TutorialJoypad keeps its stick movement and grip (L1/R1) logic.
/// Other controllers on the same virtual pad (VrControllers) get their own
/// drawn bodies on the same geometry; ringless ones have the antenna and its
/// light lowered onto the head. A missing set falls back to the Quest 2 Touch.
public sealed class TutorialQuestArt
{
    const string Folder = "TutorialQuestTouch";
    // The Joy-Con sprites are 512 px drawn 600 units wide at scale 0.7.
    const float PixelToParent = 600f / 512f * .7f;
    // Stick cap centres in the Touch sprites (layout.json) and the cap scale
    // that makes its 116 px disc 42 sprite px across.
    static readonly Vector2 StickLeft = new(212, 240), StickRight = new(314, 240);
    const float StickScale = .30f;
    // REROLL's antennas in its Joy-Con sprites (x, top, width, height in px).
    readonly record struct Crop(int x, int y, int width, int height);
    static readonly Crop AntennaLeft = new(226, 14, 40, 117), AntennaRight = new(260, 12, 40, 116);

    // Ringless bodies: the antenna and light move down onto the head (layout.json).
    const float RinglessAntennaDrop = 52;

    static readonly System.Collections.Generic.Dictionary<string, Sprite[]> art = new();

    readonly TutorialJoypad.Status slot;
    readonly Image[] images;
    readonly Sprite[] original;
    readonly Vector3 leftStick, rightStick, leftStickScale, rightStickScale;
    readonly Vector3 arrowLPosition, arrowRPosition;
    readonly Quaternion arrowLRotation, arrowRRotation;
    readonly Vector3 light1, light2;
    Image antennaL, antennaR;
    string applied;

    /// Whether the drawn pictures are present (otherwise the Xbox picture stays).
    public static bool Available => Load("touch") != null;

    public TutorialQuestArt(TutorialJoypad.Status slot)
    {
        this.slot = slot;
        images = new[] { slot.imgController1, slot.imgController2, slot.imgLStick, slot.imgRStick,
            slot.imgL1ButtonOn, slot.imgL1ButtonOff, slot.imgR1ButtonOn, slot.imgR1ButtonOff };
        original = Array.ConvertAll(images, image => image == null ? null : image.sprite);
        leftStick = slot.imgLStick.transform.localPosition;
        rightStick = slot.imgRStick.transform.localPosition;
        leftStickScale = slot.imgLStick.transform.localScale;
        rightStickScale = slot.imgRStick.transform.localScale;
        if (slot.objArrowL != null) { arrowLPosition = slot.objArrowL.transform.localPosition; arrowLRotation = slot.objArrowL.transform.localRotation; }
        if (slot.objLight1 != null) light1 = slot.objLight1.localPosition;
        if (slot.objLight2 != null) light2 = slot.objLight2.localPosition;
        if (slot.objArrowR != null) { arrowRPosition = slot.objArrowR.transform.localPosition; arrowRRotation = slot.objArrowR.transform.localRotation; }
    }

    static Sprite[] Load(string prefix)
    {
        if (art.TryGetValue(prefix, out var cached)) return cached;
        // Touch Plus uses the Quest 2 grips; the dark controllers have their own.
        string grip = prefix is "touch" or "touchplus" ? "grip" : prefix + "_grip";
        string[] names = { prefix + "_left", prefix + "_right", "stick", "stick",
            grip + "_l_on", grip + "_l", grip + "_r_on", grip + "_r" };
        var sprites = new Sprite[names.Length];
        for (int i = 0; i < names.Length && sprites != null; i++)
        {
            var bytes = ReadArt(names[i]);
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false); // no mipmaps: drawn as it is, not averaged (Texture2D.Averaged)
            if (bytes == null || !texture.LoadImage(bytes)) sprites = null;
            else sprites[i] = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(.5f, .5f));
        }
        return art[prefix] = sprites;
    }

    static byte[] ReadArt(string name)
    {
        // Exported builds carry only the imported texture; harness projects have another res://.
        var resource = $"res://Art/{Folder}/{name}.png";
        if (Godot.ResourceLoader.Exists(resource))
            return Godot.ResourceLoader.Load<Godot.Texture2D>(resource).GetImage().SavePngToBuffer();
        var repo = Directory.GetParent(Directory.GetParent(Application.DataRoot).FullName).Parent.FullName;
        var checkout = Path.Combine(repo, "csgame/Art", Folder, name + ".png");
        return File.Exists(checkout) ? File.ReadAllBytes(checkout) : null;
    }

    public void Update()
    {
        string prefix = null;
        if (TutorialPads.IsQuestTouch())
        {
            prefix = VrControllers.ArtPrefix(VrControllers.Current());
            if (Load(prefix) == null) prefix = Load("touch") != null ? "touch" : null;
        }
        if (prefix == applied) return;
        applied = prefix;
        bool desired = prefix != null;
        var sprites = desired ? art[prefix] : null;
        for (int i = 0; i < images.Length; i++)
            if (images[i] != null) images[i].sprite = desired ? sprites[i] : original[i];
        var left = slot.imgController1.transform.localPosition;
        var right = slot.imgController2.transform.localPosition;
        slot.imgLStick.transform.localPosition = desired ? At(left, StickLeft, leftStick.z) : leftStick;
        slot.imgRStick.transform.localPosition = desired ? At(right, StickRight, rightStick.z) : rightStick;
        slot.imgLStick.transform.localScale = desired ? new Vector3(StickScale, StickScale, 1) : leftStickScale;
        slot.imgRStick.transform.localScale = desired ? new Vector3(StickScale, StickScale, 1) : rightStickScale;
        // The L1/R1 arrows point down at the Joy-Con shoulders; on Touch they
        // point sideways at the grips on the handles' inner sides. Positions
        // are in the grip image's own units (600 per 512 px).
        if (slot.objArrowL != null)
        {
            slot.objArrowL.transform.localPosition = desired ? new Vector3(57, -122, arrowLPosition.z) : arrowLPosition;
            slot.objArrowL.transform.localRotation = desired ? Quaternion.Euler(0, 0, -90) : arrowLRotation;
        }
        if (slot.objArrowR != null)
        {
            slot.objArrowR.transform.localPosition = desired ? new Vector3(-42, -122, arrowRPosition.z) : arrowRPosition;
            slot.objArrowR.transform.localRotation = desired ? Quaternion.Euler(0, 0, 90) : arrowRRotation;
        }
        slot.Init();
        if (antennaL != null) UnityEngine.Object.Destroy(antennaL.gameObject);
        if (antennaR != null) UnityEngine.Object.Destroy(antennaR.gameObject);
        antennaL = antennaR = null;
        float drop = desired && prefix != "touch" ? RinglessAntennaDrop : 0;
        var lower = new Vector3(0, -drop * PixelToParent, 0);
        if (slot.objLight1 != null) slot.objLight1.localPosition = light1 + lower;
        if (slot.objLight2 != null) slot.objLight2.localPosition = light2 + lower;
        if (desired)
        {
            antennaL = Antenna(slot.imgController1, original[0], AntennaLeft, drop);
            antennaR = Antenna(slot.imgController2, original[1], AntennaRight, drop);
        }
    }

    static Vector3 At(Vector3 body, Vector2 pixel, float z) =>
        new(body.x + (pixel.x - 256) * PixelToParent, body.y + (256 - pixel.y) * PixelToParent, z);

    // REROLL's antenna pixels, shown behind the Touch body so the ring hides its foot.
    static Image Antenna(Image body, Sprite joyCon, Crop crop, float drop)
    {
        var texture = joyCon?.texture;
        if (texture == null || texture.width != 512 || texture.height != 512) return null;
        var copy = UnityEngine.Object.Instantiate(body.gameObject, body.transform.parent, false);
        copy.name = body.gameObject.name + "_QuestAntenna";
        copy.SetActive(true);
        var image = copy.GetComponent<Image>();
        image.sprite = Sprite.Create(texture, new Rect(crop.x, 512 - crop.y - crop.height, crop.width, crop.height), new Vector2(.5f, .5f));
        var rect = (RectTransform)image.transform;
        rect.sizeDelta = new Vector2(crop.width, crop.height) * (600f / 512f);
        rect.localPosition = At(body.transform.localPosition, new Vector2(crop.x + crop.width / 2f, crop.y + drop + crop.height / 2f), body.transform.localPosition.z);
        rect.SetSiblingIndex(body.transform.GetSiblingIndex());
        return image;
    }
}
