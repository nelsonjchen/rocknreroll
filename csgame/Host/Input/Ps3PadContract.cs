using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Rewired;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Headless, no game data: a PS3 pad (Sixaxis, DualShock 3) is recognised, rests still, and is
/// named and prompted as itself, while every other pad keeps its own handling.
///   Godot --headless --audio-driver Dummy --path csgame res://Host/Input/ps3_pad_contract.tscn
public partial class Ps3PadContract : Node
{
    const string Sixaxis = "03007a2e4c0500006802000000016800"; // the user's, over USB on macOS
    const string RerollText = "Sony DualShock";
    readonly List<string> failures = new();
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) failures.Add(label); }

    public override void _Ready()
    {
        try
        {
            Recognition();
            DeadZone();
            Texts();
            Labels();
            foreach (var failure in failures) GD.PushError(failure);
            GD.Print(failures.Count == 0 ? $"Ps3PadContract PASS {checks}" : $"Ps3PadContract FAIL {failures.Count} of {checks}");
            GetTree().Quit(failures.Count == 0 ? 0 : 1);
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }

    // Player 1's only pad while `test` runs.
    static void With(string name, string guid, Action<Joystick, TouchGamepad> test)
    {
        var pad = new TouchGamepad();
        var joystick = ReInput.ConnectTestJoystick(pad, name, guid);
        try { test(joystick, pad); }
        finally { ReInput.DisconnectTestJoystick(joystick); }
    }

    void Recognition()
    {
        // name, GUID, Options name, Back text id, Start text id
        const string share = "UI_SYS_185", options = "UI_SYS_186", select = "PORT_SELECT_BUTTON", start = "PORT_START_BUTTON", touchpad = "UI_SYS_191";
        var pads = new (string name, string guid, bool ps3, string shown, string back, string start)[]
        {
            ("PS3 Controller", Sixaxis, true, "PS3 Controller", select, start),
            ("Some driver's name", "050000004c0500006802000000010000", true, "PS3 Controller", select, start),
            ("PS3 Controller", "", true, "PS3 Controller", select, start),
            ("Sony PLAYSTATION(R)3 Controller", "", true, "PS3 Controller", select, start),
            // A clone or arcade stick under the same name keeps REROLL's rule for pads that aren't Sony's.
            ("PS3 Controller", "03000000888800000803000000000000", false, "PS3 Controller", share, options),
            ("Razer Panthera PS3 Controller", "03000000321500000204000000010000", false, "Razer Panthera PS3...", share, options),
            ("Piranha Xtreme PS3 Controller", "", false, "Piranha Xtreme PS3...", share, options),
            ("PS4 Controller", "030000004c050000cc09000000010000", false, RerollText, touchpad, options),
            ("DualSense Wireless Controller", "030000004c050000e60c000000010000", false, "DualSense", touchpad, options),
            ("Xbox 360 Controller", "030000005e0400008e02000000010000", false, "Xbox Controller", share, options),
            ("Nintendo Switch Pro Controller", "030000007e0500000920000000000000", false, "Switch Pro Controller", share, options),
        };
        foreach (var expect in pads)
            With(expect.name, expect.guid, (joystick, _) =>
            {
                string label = $"{expect.name} [{expect.guid}]";
                Check(joystick.isPs3 == expect.ps3, $"{label}: PS3 pad {joystick.isPs3}");
                if (expect.ps3) Check(joystick.isSony, $"{label}: not a Sony pad, so Xbox icons");
                string shown = PadNames.SettingsName(joystick.id, RerollText);
                Check(shown == expect.shown, $"{label}: Options shows \"{shown}\"");
                Check(PadPrompts.BackTextId(share) == expect.back, $"{label}: Back text {PadPrompts.BackTextId(share)}");
                Check(PadPrompts.StartTextId(options) == expect.start, $"{label}: Start text {PadPrompts.StartTextId(options)}");
                Check(PadPrompts.StartTextId("UI_SYS_244") == (expect.ps3 ? "UI_SYS_243" : "UI_SYS_244"), $"{label}: the title screen's text {PadPrompts.StartTextId("UI_SYS_244")}");
            });
        With("PS3 Controller", Sixaxis, (_, pad) =>
        {
            pad.SetButton(JoyButton.Touchpad, true);
            Check(!ReInput.players.GetPlayer(0).GetButton("Back"), "A PS3 pad has no touchpad to press Back with");
            pad.ReleaseAll();
            pad.SetButton(JoyButton.Back, true);
            Check(ReInput.players.GetPlayer(0).GetButton("Back"), "SELECT is Back");
        });
        With("PS4 Controller", "030000004c050000cc09000000010000", (_, pad) =>
        {
            pad.SetButton(JoyButton.Touchpad, true);
            Check(ReInput.players.GetPlayer(0).GetButton("Back"), "A DualShock 4's touchpad is still Back");
        });
    }

    void DeadZone()
    {
        // Where the worn pad's sticks came to rest ((0.145, -0.090) may still have had a thumb on it),
        // and (0.122, -0.090), one sensor step past a measured one.
        var rests = new Vector2[]
        {
            new(.098f, -.035f), new(.090f, -.059f), new(.114f, -.090f), new(.114f, -.051f), new(.129f, -.043f),
            new(-.051f, -.098f), new(-.035f, -.067f), new(.129f, -.027f),
            new(.145f, -.090f), new(.122f, -.090f),
        };
        Vector2 Read(string name, string guid, Vector2 raw)
        {
            var read = Vector2.Zero;
            With(name, guid, (_, pad) =>
            {
                pad.SetAxis(JoyAxis.LeftX, raw.X); pad.SetAxis(JoyAxis.LeftY, raw.Y);
                read = ReInput.players.GetPlayer(0).GetStick(leftStick: true);
            });
            return read;
        }
        foreach (var rest in rests)
            Check(Read("PS3 Controller", Sixaxis, rest) == Vector2.Zero, $"At rest at {rest} the stick reads {Read("PS3 Controller", Sixaxis, rest)}");
        Check(Mathf.IsEqualApprox(Read("PS3 Controller", Sixaxis, new(.2f, 0)).X, .05f / .85f), "Past the rest radius the 0.15 scale is unchanged");
        Check(Mathf.IsEqualApprox(Read("PS4 Controller", "030000004c050000cc09000000010000", new(.17f, 0)).X, .02f / .85f), "A DualShock 4 has no wider rest");
        // The cousin select takes Confirm with a stick worn past its dead zone; a pushed one is never at rest.
        foreach (var (name, guid, zone) in new[] { ("PS4 Controller", "030000004c050000cc09000000010000", .15f), ("DualSense Wireless Controller", "030000004c050000e60c000000010000", .15f),
            ("Nintendo Switch Pro Controller", "030000007e0500000920000000000000", .15f), ("Xbox One Controller", "030000005e040000ea02000000000000", .20f), ("Xbox 360 Controller", "030000005e0400008e02000000010000", .25f) })
        {
            bool AtRest(float tilt) => Read(name, guid, new(tilt, 0)) is var read && StickRest.AtRest(new(read.X, read.Y));
            Check(Read(name, guid, new(zone + .03f, 0)) != Vector2.Zero && AtRest(zone + .03f) && AtRest(-zone - .1f), $"{name}: a worn stick is at rest");
            Check(AtRest(0) && !AtRest(.5f) && !AtRest(-1), $"{name}: a pushed stick isn't");
        }
        Check(Read("PS3 Controller", Sixaxis, Vector2.Right) == Vector2.Right, "Full tilt is still full");
        Check(Mathf.IsEqualApprox(Read("PS3 Controller", Sixaxis, new(.5f, 0)).X, .35f / .85f), "Half tilt matches the DualShock 4's");
        Check(Mathf.IsEqualApprox(Read("PS4 Controller", "030000004c050000cc09000000010000", new(.5f, 0)).X, .35f / .85f), "DualShock 4 dead zone unchanged");
        Check(Mathf.IsEqualApprox(Read("Xbox 360 Controller", "030000005e0400008e02000000010000", new(.5f, 0)).X, .25f / .75f), "Xbox 360 dead zone unchanged");
        Check(Mathf.IsEqualApprox(Read("PS3 Controller", "03000000888800000803000000000000", new(.5f, 0)).X, .4f / .9f), "A clone's dead zone unchanged");
    }

    void Texts()
    {
        var texts = new List<Entity_king_text.Param>
        {
            new() { TEXT_ID = "UI_SYS_169", TEXT_DATA = new() { "STARTボタン", "START Button", "Touche START", "START-Taste", "Pulsante START", "Botón START", "" } },
            new() { TEXT_ID = "UI_SYS_185", TEXT_DATA = new() { "SHAREボタン", "SHARE Button", "Touche SHARE", "SHARE-Taste", "Tasto SHARE", "Botón SHARE", "" } },
            new() { TEXT_ID = "UI_SYS_186", TEXT_DATA = new() { "OPTIONSボタン", "OPTIONS Button", "Touche OPTIONS", "OPTIONS-Taste", "Tasto OPTIONS", "Botón OPTIONS", "" } },
        };
        PadPrompts.AddTexts(texts);
        PadPrompts.AddTexts(texts);
        Check(texts.Count == 5 && texts[3].TEXT_DATA.SequenceEqual(new[] { "SELECTボタン", "SELECT Button", "Touche SELECT", "SELECT-Taste", "Tasto SELECT", "Botón SELECT", "" }),
            "SELECT is named in each language, once");
        Check(texts.Count == 5 && texts[4].TEXT_DATA.SequenceEqual(new[] { "STARTボタン", "START Button", "Touche START", "START-Taste", "Tasto START", "Botón START", "" }),
            "START is named in each language, once");
        Check(texts[0].TEXT_DATA[4] == "Pulsante START", "An Xbox pad's START keeps REROLL's text");
    }

    // Stand-ins for REROLL's pills: a grey pill and white block letters in its label rows.
    static U.Texture2D Pill(params int[] letterWidths)
    {
        var pixels = new U.Color[320 * 160];
        void Fill(int x0, int x1, int y0, int y1, U.Color color)
        {
            for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++) pixels[(159 - y) * 320 + x] = color;
        }
        Fill(127, 192, 12, 140, new(.4f, .4f, .45f, .6f));
        int left = 80;
        foreach (int width in letterWidths) { Fill(left, left + width, 114, 154, new(1, 1, 1, 1)); left += width + 4; }
        var texture = new U.Texture2D(320, 160);
        texture.SetPixels(pixels); texture.Apply();
        return texture;
    }

    void Labels()
    {
        var share = Pill(26, 26, 32, 27, 24);
        var options = Pill(28, 21, 22, 5, 28, 22, 23);
        foreach (var (select, letters) in new[] { (true, 6), (false, 5) })
        {
            var drawn = PadPrompts.DrawPs3Label(select ? share : options, share, options, select);
            Check(drawn?.name == (select ? "key_select_ps3" : "key_start_ps3"), "The label is redrawn");
            if (drawn == null) continue;
            var pixels = drawn.GetPixels();
            // Columns of white in the label rows.
            int runs = 0; bool inside = false;
            for (int x = 0; x < 320; x++)
            {
                bool white = Enumerable.Range(0, 160).Any(y => pixels[y * 320 + x] is { r: > .9f, g: > .9f, b: > .9f, a: > .9f });
                if (white && !inside) runs++;
                inside = white;
            }
            Check(runs == letters, $"{drawn.name} has {runs} letters");
            // REROLL's letters are 40 rows high here: too small to read on a 720-line screen.
            int rows = Enumerable.Range(0, 160).Count(y => Enumerable.Range(0, 320).Any(x => (x < 127 || x >= 192) && pixels[y * 320 + x] is { r: > .9f, g: > .9f, b: > .9f, a: > .9f }));
            Check(rows >= 50, $"{drawn.name}'s letters are {rows} rows high");
        }
        Check(PadPrompts.DrawPs3Label(share, Pill(), options, true) == null, "An icon without REROLL's label stays as it is");
    }
}
