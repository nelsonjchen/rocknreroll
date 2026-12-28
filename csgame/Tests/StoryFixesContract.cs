#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using DefineEnum;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using MyGame;
using Rewired;
using UnityEngine.PostProcessing;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Headless, no game data, through the game's own GlobalManager and MsgSys with stand-in words:
/// - The credits have the shade the mission scene comes with, not the last mission's (every preset).
/// - The King's French and German article fits the button's name (Chef's choice; Original REROLL's words stay).
/// - A level's goal of 1.5 m has the decimal comma of the King's own lines (Chef's choice).
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/story_fixes_contract.tscn
/// The other story fixes need the game itself.
public partial class StoryFixesContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    int checks, failures;
    void Check(bool condition, string label)
    {
        checks++;
        if (condition) return;
        failures++;
        GD.PushError(label);
    }
    static void Set(object owner, string name, object value) => (owner.GetType().GetField(name, Any) ?? throw new MissingFieldException(owner.GetType().Name, name)).SetValue(owner, value);
    static T Add<T>() where T : U.Component { var holder = new U.GameObject(typeof(T).Name); holder.SetActive(false); return holder.AddComponent<T>(); }

    public override void _Ready()
    {
        var folder = Path.Combine(Path.GetTempPath(), "rocknreroll-story-" + Guid.NewGuid().ToString("N"));
        var saved = U.Application.UserRoot;
        int code = 1;
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "settings.json"), "{}");
            U.Application.UserRoot = folder;
            foreach (var preset in new[] { "chef", "original" })
            {
                GameSettings.Set("preset", preset);
                Credits(preset);
                Articles(preset);
            }
            GD.Print($"story-fixes-contract: {(failures == 0 ? "PASS" : $"FAIL {failures} of")} {checks}");
            code = failures == 0 ? 0 : 1;
        }
        catch (Exception e) { GD.PushError(e.ToString()); }
        finally { U.Application.UserRoot = saved; Directory.Delete(folder, true); }
        GetTree().Quit(code);
    }

    void Credits(string preset)
    {
        foreach (bool on in new[] { true, false })
        {
            var work = Add<GlobalWork>();
            work.stageData = U.ScriptableObject.CreateInstance<Entity_stage>();
            work.stageID = "1";
            work.objStage = Array.Empty<U.GameObject>();
            work.playMission = GAMEINFO_MIS.GAMEINFO_MIS_ENDING;
            work.u8GameMode = GI_GMODE.GI_GMODE_ENDING;
            var camera = new U.GameObject("camera").AddComponent<U.Camera>();
            work.camGame = new[] { camera, null };
            var profile = camera.gameObject.AddComponent<PostProcessingBehaviour>().profile = U.ScriptableObject.CreateInstance<PostProcessingProfile>();
            // As Make the Moon's last area leaves it.
            var shade = profile.ambientOcclusion.settings;
            shade.intensity = 6;
            shade.radius = 2.5f;
            profile.ambientOcclusion.settings = shade;
            profile.ambientOcclusion.enabled = on;
            var manager = Add<GlobalManager>();
            Set(manager, "gWork", work);
            manager.SetActiveStageObject();
            shade = profile.ambientOcclusion.settings;
            Check(shade.intensity == .5f && shade.radius == .03f, $"{preset}: the credits' shade is {shade.intensity} / {shade.radius}, not 0.5 / 0.03");
            Check(profile.ambientOcclusion.enabled == on, $"{preset}: the player's own setting for it ({on}) stays");
        }
    }

    void Articles(string preset)
    {
        bool chef = preset == "chef";
        var work = Add<GlobalWork>();
        var input = Add<InputController>();
        var hand = Add<InputPadRewired>();
        Set(input, "gamePad", new InputPadBase[] { hand, Add<InputPadRewired>() });
        Set(hand, "player", ReInput.players.GetPlayer("Player0"));
        Set(hand, "isKeyboardActive", false);
        typeof(SingletonMonoBehaviour<InputController>).GetField("instance", Any).SetValue(null, input);

        var table = U.ScriptableObject.CreateInstance<Entity_king_text>();
        void Text(string id, string french, string german) => table.list.Add(new() { TEXT_ID = id, SPEAKER = "", AUDIO_FILENAME = "", TEXT_DATA = new() { id, id, french, german, id, id, "" } });
        // The shapes of the lines: a colour before the button's name, and one name at the start of a row.
        Text("KG_C_NRT_010", "Un avec le {#7}{0}{#1}.", "Eins mit \"{#7}{0}{#1}\".");
        Text("KG_O_TTR_011", "Le un avec le {#4}{2}{#0}\nsur la {1}.", "Eins\nmit dem {#4}{2}{#0} auf dem {1}.");
        Text("KG_O_SLC_232", "Un le deux\nsur le {3} ou le {4}.", "Eins die {3} oder die {4}.");
        Text("KG_O_TTR_012", "Un avec le {2}.", "Eins mit dem {2}."); // another line is left alone
        Text("KG_S_S05_001", "Un {$s}.", "Eins {$s}.");
        foreach (var language in new[] { LANGUAGE.JAPANESE, LANGUAGE.ENGLISH, LANGUAGE.ITALIAN, LANGUAGE.SPANISH }) table.list[^1].TEXT_DATA[(int)language] = "One {$s}.";
        // The King's own numbers, as the lines have them.
        foreach (var (id, english, others) in new[] { ("KG_S_CMM_015", "It's 1.5m!", "1,5 m, ok."), ("KG_S_CMM_025", "2.5m. So.", "2,5m, so."), ("KG_S_S08_006", "Over 0.5m", "0,5 m") })
        {
            Text(id, others, others);
            foreach (var language in new[] { LANGUAGE.ITALIAN, LANGUAGE.SPANISH }) table.list[^1].TEXT_DATA[(int)language] = others;
            table.list[^1].TEXT_DATA[(int)LANGUAGE.ENGLISH] = english;
        }
        foreach (var (id, name) in new[] { ("UI_SYS_142", "L"), ("UI_SYS_143", "R"), ("UI_SYS_155", "X") }) Text(id, "Bouton " + name, name + "-Taste");
        foreach (var (id, name) in new[] { ("UI_SYS_168", "BACK"), ("UI_SYS_169", "START"), ("UI_SYS_180", "□"), ("UI_SYS_185", "SHARE"), ("UI_SYS_187", "L1"), ("UI_SYS_188", "R1") }) Text(id, "Touche " + name, name + "-Taste");
        Text("UI_SYS_191", "Touche pavé", "Pad-Taste");
        Text("UI_SYS_270", "manette", "Controller");
        typeof(Entity_king_text).GetMethod("OnEnable", Any).Invoke(table, null);
        work.localKingText = table;

        var talk = Add<MsgSys>();
        Set(talk, "gWork", work);
        Set(talk, "objWindowMouth", Array.Empty<U.GameObject>());
        talk.sMsgUnit = new MsgSys._MSGUNIT[1800];

        string Read(string id, LANGUAGE language)
        {
            work.language = language;
            foreach (var name in new[] { "psCrtUnit", "u16LineCount" }) Set(talk, name, 0);
            Set(talk, "fontWidth", 1);
            Set(talk, "pu16Data", "$c?1&1&h%b@m" + id + "@");
            talk.sCreateData();
            return string.Concat(talk.sMsgUnit.TakeWhile(u => u.u16Code != "@e").Select(u => u.u16Code switch { "@n" => "\n", "@w" or "$w" => "", "" => " ", _ => u.u16Code })).Trim('\n', ' ');
        }

        void Line(string pad, string id, LANGUAGE language, string right, string rerolls = null)
        {
            string wanted = chef || rerolls == null ? right : rerolls, read = Read(id, language);
            Check(read == wanted, $"{preset}, {pad}, {id} {language}: \"{read}\", not \"{wanted}\"");
        }

        // Make a Star 5 is the only one with such a goal. Its mark is the computer's, in any language.
        work.f32ClearDiameter = 150;
        var player = System.Globalization.CultureInfo.CurrentCulture;
        foreach (var (region, mark) in new[] { ("en-US", "."), ("de-DE", ","), ("fr-CH", "."), ("fr-CA", ","), ("ar-EG", ".") })
        foreach (var language in new[] { LANGUAGE.JAPANESE, LANGUAGE.ENGLISH, LANGUAGE.FRENCH, LANGUAGE.GERMAN, LANGUAGE.ITALIAN, LANGUAGE.SPANISH })
        {
            System.Globalization.CultureInfo.CurrentCulture = Platform.Region.ForGame(new System.Globalization.CultureInfo(region));
            string wanted = language == LANGUAGE.JAPANESE ? "１．５ｍ" : chef ? $"1{mark}5m" : "1.5m", read = Read("KG_S_S05_001", language);
            foreach (var id in new[] { "KG_S_CMM_015", "KG_S_CMM_025", "KG_S_S08_006" })
            {
                var line = work.localKingText.list.Find(row => row.TEXT_ID == id).TEXT_DATA[(int)language];
                var right = !chef || language == LANGUAGE.JAPANESE ? line : System.Text.RegularExpressions.Regex.Replace(line, @"(?<=\d)[.,](?=\d)", mark);
                Check(language == LANGUAGE.JAPANESE || Read(id, language) == right, $"{preset}, {language}, {region}, {id}: \"{Read(id, language)}\", not \"{right}\"");
            }
            System.Globalization.CultureInfo.CurrentCulture = player;
            Check(read.Contains(wanted), $"{preset}, {language}, {region}: the goal is \"{read}\", not \"{wanted}\"");
        }

        foreach (var (pad, guid, back, face, one, two) in new[]
        {
            ("PS4 Controller", "030000004c050000cc09000000010000", "pavé|Pad", "Touche □|□", "Touche L1|L1", "Touche R1|R1"),
            ("PS3 Controller", "03007a2e4c0500006802000000016800", "SELECT|SELECT", "Touche □|□", "Touche L1|L1", "Touche R1|R1"),
            ("Xbox 360 Controller", "030000005e0400008e02000000010000", "BACK|BACK", "Bouton X|X", "Bouton L|L", "Bouton R|R"),
        })
        {
            var stick = ReInput.ConnectTestJoystick(new TouchGamepad(), pad, guid);
            string F(string pair) => pair.Split('|')[0]; string G(string pair) => pair.Split('|')[1] + "-Taste";
            bool sony = pad.StartsWith("PS");
            Line(pad, "KG_C_NRT_010", LANGUAGE.FRENCH, $"Un avec {(sony ? "la" : "le")} {F(face)}.", $"Un avec le {F(face)}.");
            Line(pad, "KG_C_NRT_010", LANGUAGE.GERMAN, $"Eins mit \"{G(face)}\".");
            Line(pad, "KG_O_TTR_011", LANGUAGE.FRENCH, $"Le un avec la Touche {F(back)}\nsur la manette.", $"Le un avec le Touche {F(back)}\nsur la manette.");
            Line(pad, "KG_O_TTR_011", LANGUAGE.GERMAN, $"Eins\nmit der {G(back)} auf dem Controller.", $"Eins\nmit dem {G(back)} auf dem Controller.");
            Line(pad, "KG_O_SLC_232", LANGUAGE.FRENCH, sony ? $"Un le deux\nsur la {F(one)} ou la {F(two)}." : $"Un le deux\nsur le {F(one)} ou le {F(two)}.", $"Un le deux\nsur le {F(one)} ou le {F(two)}.");
            Line(pad, "KG_O_SLC_232", LANGUAGE.GERMAN, $"Eins die {G(one)} oder die {G(two)}.");
            Line(pad, "KG_O_TTR_012", LANGUAGE.FRENCH, $"Un avec le Touche {F(back)}.");
            Line(pad, "KG_O_TTR_012", LANGUAGE.GERMAN, $"Eins mit dem {G(back)}.");
            ReInput.DisconnectTestJoystick(stick);
        }
    }
}
#else
namespace KatamariReroll.Tests;
public partial class StoryFixesContract : Godot.Node { }
#endif
