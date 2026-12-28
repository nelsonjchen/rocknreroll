using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Rewired;
using Image = UnityEngine.UI.Image;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Headless, no game data: the tutorial's controller picture for each pad, switching as another
/// pad is used, and the PS3 pad's logo with and without the expected PS4 picture.
///   Godot --headless --audio-driver Dummy --path csgame res://Host/tutorial_pad_art_contract.tscn
public partial class TutorialPadArtContract : Node
{
    const string Sixaxis = "03007a2e4c0500006802000000016800"; // a Sixaxis and a DualShock 3 both report it
    readonly List<string> failures = new();
    int checks, step = -1;
    void Check(bool condition, string label) { checks++; if (!condition) failures.Add(label); }

    sealed record Pad(string Label, TouchGamepad Source, Joystick Joystick, int Slot, TutorialDualSenseArt.Look Look);
    readonly List<Pad> pads = new();
    int[] order;
    TutorialJoypad.Status slot, oddSlot;
    TutorialDualSenseArt art, oddArt;
    Func<bool> share;

    public override void _Ready()
    {
        share = ReInput.SharePlayerOnePads;
        ReInput.SharePlayerOnePads = () => true;
        void Add(string label, string name, string guid, int slotIndex, TutorialDualSenseArt.Look look)
        {
            var source = new TouchGamepad();
            pads.Add(new(label, source, ReInput.ConnectTestJoystick(source, name, guid), slotIndex, look));
        }
        Add("Xbox", "Xbox Wireless Controller", "", TutorialPads.Xbox, null);
        Add("PS3", "PS3 Controller", Sixaxis, TutorialPads.PlayStation, TutorialDualSenseArt.Ps3);
        Add("DualShock 4", "PS4 Controller", "030000004c050000cc09000000010000", TutorialPads.PlayStation, null);
        Add("DualSense", "DualSense Wireless Controller", "030000004c050000e60c000000010000", TutorialPads.PlayStation, TutorialDualSenseArt.DualSense);
        Add("Switch Pro", "Nintendo Switch Pro Controller", "030000007e0500000920000000010000", TutorialPads.SwitchPro, null);
        // Every ordered pair of pads, so each switch happens in both directions.
        var walk = new List<int>();
        for (int a = 0; a < pads.Count; a++)
        for (int b = 0; b < pads.Count; b++)
            if (a != b) { walk.Add(a); walk.Add(b); }
        order = walk.ToArray();
        art = new(slot = Slot(Ps4Picture(1024, 626)));
        oddArt = new(oddSlot = Slot(Ps4Picture(512, 313)));
        Logo();
        Pictures();
        Hidden();
    }

    /// The pictures made on other threads are the ones the game's thread made: from the project's
    /// imported textures, as exported builds have, and from the files, as a checkout has.
    void Pictures()
    {
        var ahead = new TutorialPadPictures();
        ahead.Update();
        foreach (var look in new[] { TutorialDualSenseArt.DualSense, TutorialDualSenseArt.Ps3 })
        {
            for (int waits = 0; !ahead.Ready(look) && waits < 1000; waits++) System.Threading.Thread.Sleep(10);
            Check(ahead.Get(look) is { Length: 11 }, $"{look.Folder}: every picture is there");
            Check(ahead.Get(look) == ahead.Get(look), $"{look.Folder}: made once");
            var files = ProjectSettings.GlobalizePath($"res://Art/{look.Folder}");
            foreach (var name in TutorialPadPictures.Names)
            foreach (bool project in new[] { true, false })
            {
                string label = $"{look.Folder}/{name} from the {(project ? "project" : "file")}: ";
                if (project && !ResourceLoader.Exists($"res://Art/{look.Folder}/{name}.png")) { Check(false, label + "not imported"); continue; }
                using var made = TutorialPadPictures.ReadOne(look.Folder, name, files, project)?.GetImage();
                using var before = Before(look.Folder, name, files, project);
                Check(made != null && made.GetSize() == before.GetSize() && !made.HasMipmaps() && !before.HasMipmaps()
                    && made.GetFormat() == before.GetFormat() && made.GetData().AsSpan().SequenceEqual(before.GetData()), label + "the same pixels");
            }
        }
        Check(TutorialPadPictures.ReadOne("TutorialNone", "body", "/nowhere", true) == null, "a missing picture is null");
    }

    /// How the game's thread made it.
    static Godot.Image Before(string folder, string name, string files, bool project)
    {
        // Headless, GetImage is the texture's own image: turned over in a copy.
        var image = project ? (Godot.Image)ResourceLoader.Load<Texture2D>($"res://Art/{folder}/{name}.png").GetImage().Duplicate()
            : Godot.Image.LoadFromFile($"{files}/{name}.png");
        image.FlipY();
        var texture = new U.Texture2D(2, 2);
        texture.LoadImage(image);
        return texture.godotTexture.GetImage();
    }

    /// While its page is clear, a picture that isn't ready is not waited for; once the page shows, it is.
    void Hidden()
    {
        var page = Slot(Ps4Picture(1024, 626));
        var group = page.imgController1.transform.parent.gameObject.AddComponent<U.CanvasGroup>();
        // Its own pictures, not yet asked for.
        _ = new TutorialPadPictures();
        var pictures = new TutorialDualSenseArt(page);
        pads.Single(pad => pad.Label == "DualSense").Source.SetButton(JoyButton.X, true);
        group.alpha = 0;
        pictures.Update();
        Check(page.imgController1.sprite.texture.width == 1024, "a clear page does not wait for the picture");
        group.alpha = 1;
        pictures.Update();
        Check(page.imgController1.sprite.texture.width == 1800, "a page that shows has its picture at once");
    }

    public override void _Process(double delta)
    {
        try
        {
            // One press per frame: TutorialPads reads the pads once a frame.
            foreach (var pad in pads) pad.Source.ReleaseAll();
            if (step >= 0 && step < order.Length)
            {
                var pad = pads[order[step]];
                pad.Source.SetButton(JoyButton.X, true);
                art.Update(); oddArt.Update();
                U.PlayerLoop.Frame(0); // removes the last picture's layers
                Shown(pad);
            }
            else if (step == order.Length)
            {
                // Unplugging the pad in use shows a remaining one.
                Use("PS3");
            }
            else if (step == order.Length + 1)
            {
                Check(TutorialDualSenseArt.Wanted() == TutorialDualSenseArt.Ps3, "a released PS3 pad stays the one in use");
                ReInput.DisconnectTestJoystick(pads[1].Joystick);
            }
            else if (step == order.Length + 2)
            {
                art.Update();
                U.PlayerLoop.Frame(0);
                Check(TutorialPads.Active() != pads[1].Joystick && Layers(slot).Count == 0, "an unplugged PS3 pad's picture goes away");
                Finish();
                return;
            }
            step++;
        }
        catch (Exception e) { failures.Add(e.ToString()); Finish(); }
    }

    void Use(string label)
    {
        pads.Single(pad => pad.Label == label).Source.SetButton(JoyButton.X, true);
        art.Update();
    }

    void Finish()
    {
        SetProcess(false);
        ReInput.SharePlayerOnePads = share;
        foreach (var failure in failures.Distinct()) GD.PushError(failure);
        GD.Print(failures.Count == 0 ? $"TutorialPadArtContract PASS {checks}" : $"TutorialPadArtContract FAIL {failures.Count} of {checks}");
        GetTree().Quit(failures.Count == 0 ? 0 : 1);
    }

    void Shown(Pad pad)
    {
        string label = $"{pad.Label} (step {step}): ";
        Check(TutorialPads.Active() == pad.Joystick, label + "the pad used last is the active one");
        Check(TutorialPads.Slot(-1) == pad.Slot, label + "picture slot");
        Check(TutorialDualSenseArt.Wanted() == pad.Look, label + "picture set");
        bool drawn = pad.Look != null, ps3 = pad.Look == TutorialDualSenseArt.Ps3;
        Check(slot.imgController1.sprite.texture.width == (drawn ? 1800 : 1024), label + "body picture");
        Check((slot.imgL2ButtonOn != null) == drawn && (slot.imgR2ButtonOff != null) == drawn, label + "L2 and R2 pictures");
        // TutorialJoypad lights them, but first runs in the frame after a picture that appears on a page that shows.
        Check(!drawn || !slot.imgL2ButtonOn.enabled && !slot.imgR2ButtonOn.enabled, label + "L2 and R2 are not lit");
        // Behind the body: four trigger pictures and the antenna. Above it: the logo.
        var layers = Layers(slot);
        Check(layers.Count == (ps3 ? 6 : drawn ? 5 : 0), label + $"added layers ({layers.Count})");
        Check(layers.Contains("PlayStationLogo") == ps3, label + "the logo is on the PS3 pad only");
        // An unexpected PS4 picture: the same pad with a plain button and no antenna.
        Check(oddSlot.imgController1.sprite.texture.width == (drawn ? 1800 : 512), label + "body picture beside an unexpected PS4 picture");
        Check(Layers(oddSlot).Count == (drawn ? 4 : 0), label + "nothing is cut from an unexpected PS4 picture");
        // Page 2's arrows end on the top edge of the drawn pictures' L1/R1; other pads keep REROLL's places.
        var arrow = slot.objArrowL.transform.localPosition;
        Check(arrow.x == -450 && slot.objArrowR.transform.localPosition.x == 450, label + "arrows over the middle of L1 and R1");
        Check(drawn ? Math.Abs(550 - (arrow.y - 39) - (ps3 ? 36 : 88)) < .5f : arrow.y == RerollArrow, label + $"arrow height {arrow.y}");
        if (!ps3) return;
        var body = slot.imgController1.transform;
        var logo = body.parent.Find("PlayStationLogo");
        Check(logo.GetSiblingIndex() > body.GetSiblingIndex(), label + "the logo is above the body");
        // Its painted middle is the button's: 138 units above the body's middle, at scale 0.4.
        var at = logo.localPosition - body.localPosition;
        Check(Math.Abs(at.x) < .5f && Math.Abs(at.y - 138 * .4f) < .5f, label + $"the logo is on the PS button ({at.x}, {at.y})");
    }

    static List<string> Layers(TutorialJoypad.Status slot)
    {
        var parent = slot.imgController1.transform.parent;
        var names = new List<string>();
        for (int i = 0; i < parent.childCount; i++)
        {
            var child = parent.GetChild(i).gameObject;
            if (child != null && (child.name.StartsWith("PlayStation") || child.name.EndsWith("_Trigger"))) names.Add(child.name);
        }
        return names;
    }

    void Logo()
    {
        var sprite = TutorialDualSenseArt.CutLogo(Ps4Picture(1024, 626));
        Check(sprite != null, "the logo is cut from the expected picture");
        if (sprite != null)
        {
            var texture = sprite.texture;
            bool edge = true, white = true;
            for (int y = 0; y < texture.height; y++)
            for (int x = 0; x < texture.width; x++)
            {
                var c = texture.GetPixel(x, y);
                if (x == 0 || y == 0 || x == texture.width - 1 || y == texture.height - 1) edge &= c.a == 0;
                white &= c.r > .8f && c.g > .8f && c.b > .8f;
            }
            Check(edge, "no square: the cut's edge is clear");
            Check(white, "no dark fringe: clear pixels keep the logo's colour");
            // Asymmetric like the real mark, which reaches the top: upright whichever way it is stored.
            Check(texture.GetPixel(15, texture.height - 6).a > .9f && texture.GetPixel(15, 5).a == 0, "the logo is upright");
        }
        Check(TutorialDualSenseArt.CutLogo(null) == null, "no picture, no logo");
        Check(TutorialDualSenseArt.CutLogo(Ps4Picture(512, 313)) == null, "another size, no logo");
        Check(TutorialDualSenseArt.CutLogo(new U.Texture2D(1024, 626)) == null, "a blank picture, no logo");
        Check(TutorialDualSenseArt.CutLogo(Ps4Picture(1024, 626, mark: false)) == null, "a picture without the logo, no logo");
    }

    // Stands in for REROLL's PS4 picture: an antenna ball at the top, a dark button and a pale mark.
    static U.Texture2D Ps4Picture(int width, int height, bool mark = true)
    {
        var texture = new U.Texture2D(width, height);
        void Fill(int left, int top, int w, int h, float grey)
        {
            for (int y = top; y < top + h; y++)
            for (int x = left; x < left + w; x++) texture.SetPixel(x, height - 1 - y, new U.Color(grey, grey, grey, 1));
        }
        Fill(500, 8, 18, 18, .6f);
        Fill(480, 350, 46, 46, .16f);
        if (mark) Fill(499, 362, 6, 10, .87f);
        texture.Apply();
        return texture;
    }

    const float RerollArrow = 430.25f;

    static TutorialJoypad.Status Slot(U.Texture2D ps4)
    {
        var parent = new U.GameObject("PS", true);
        Image Part(string name)
        {
            var part = new U.GameObject(name, true);
            part.transform.SetParent(parent.transform, false);
            var image = part.AddComponent<Image>();
            image.sprite = U.Sprite.Create(ps4, new U.Rect(0, 0, ps4.width, ps4.height), new U.Vector2(.5f, .5f));
            return image;
        }
        Image Arrow(string name, float x)
        {
            var image = Part(name);
            image.transform.localPosition = new U.Vector3(x, RerollArrow, 0);
            return image;
        }
        return new TutorialJoypad.Status
        {
            objArrowL = Arrow("ArrowL", -450), objArrowR = Arrow("ArrowR", 450),
            imgController1 = Part("Body"),
            imgL1ButtonOn = Part("L1On"), imgL1ButtonOff = Part("L1Off"), imgR1ButtonOn = Part("R1On"), imgR1ButtonOff = Part("R1Off"),
            imgLStick = Part("LStick"), imgRStick = Part("RStick"),
        };
    }
}
