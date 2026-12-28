#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DefineEnum;
using Godot;
using KatamariReroll.Platform;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Headless, no game data, through the game's own CountryScroller with stand-in flags: the credits show the Comoros the
/// flag they had in March 2004 (Chef's choice), and every other country, and Original REROLL, REROLL's picture.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/credit_flags_contract.tscn
/// KATAMARI_SHOTS=folder also saves the drawing.
public partial class CreditFlagsContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    const int Countries = 195, Comoros = 103;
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

    CountryScroller scroller;
    U.RectTransform rows;
    U.Sprite[] rerolls;

    public override void _Ready()
    {
        var folder = Path.Combine(Path.GetTempPath(), "rocknreroll-flags-" + Guid.NewGuid().ToString("N"));
        var saved = U.Application.UserRoot;
        int code = 1;
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "settings.json"), "{}");
            U.Application.UserRoot = folder;
            Open();
            GameSettings.Set("preset", "original");
            for (int i = 0; i < Countries; i++) Check(ReferenceEquals(Roll(i), rerolls[i]), $"Original REROLL: country {i} has REROLL's flag");
            GameSettings.Set("preset", "chef");
            for (int i = 0; i < Countries; i++) if (i != Comoros) Check(ReferenceEquals(Roll(i), rerolls[i]), $"Chef's choice: country {i} has REROLL's flag");
            var flag = Roll(Comoros);
            Check(!ReferenceEquals(flag, rerolls[Comoros]), "Chef's choice: the Comoros still have REROLL's green flag of 1996");
            if (!ReferenceEquals(flag, rerolls[Comoros])) Drawing(flag);
            // The credits throw away what nothing shows as they close.
            U.Resources.UnloadUnusedAssets();
            Check(ReferenceEquals(Roll(Comoros), flag), "the credits played again show the same drawing");
            GD.Print($"credit-flags-contract: {(failures == 0 ? "PASS" : $"FAIL {failures} of")} {checks}");
            code = failures == 0 ? 0 : 1;
        }
        catch (Exception e) { GD.PushError(e.ToString()); }
        finally { U.Application.UserRoot = saved; Directory.Delete(folder, true); }
        GetTree().Quit(code);
    }

    void Open()
    {
        var work = Add<GlobalWork>();
        var names = U.ScriptableObject.CreateInstance<Entity_king_text>();
        for (int i = 0; i < Countries; i++) names.list.Add(new() { TEXT_ID = "OT_OBJ_" + (1501 + i), SPEAKER = "", AUDIO_FILENAME = "", TEXT_DATA = Enumerable.Repeat("name " + i, 7).ToList() });
        typeof(Entity_king_text).GetMethod("OnEnable", Any).Invoke(names, null);
        work.localKingText = names;
        work.language = LANGUAGE.ENGLISH;
        rerolls = Enumerable.Range(0, Countries).Select(i => U.Sprite.Create(new U.Texture2D(66, 44) { name = $"flag{i:000}" }, new U.Rect(0, 0, 66, 44), new U.Vector2(.5f, .5f))).ToArray();
        rows = (U.RectTransform)new U.GameObject("rows", true).transform;
        for (int i = 0; i < 5; i++)
        {
            var row = new U.GameObject("row", true);
            row.AddComponent<U.UI.Image>();
            row.AddComponent<U.CanvasGroup>();
            row.transform.SetParent(rows, false);
            var name = new U.GameObject("name", true);
            name.AddComponent<U.UI.Text>();
            name.transform.SetParent(row.transform, false);
        }
        scroller = Add<CountryScroller>();
        Set(scroller, "_gWork", work);
        Set(scroller, "_rect_ContentParent", rows);
        Set(scroller, "_sprite", rerolls);
        Set(scroller, "_maxChildCount", rows.childCount);
    }

    /// A country is rolled up: the flag its row gets.
    U.Sprite Roll(int country)
    {
        Set(scroller, "_list_countryMonoIndex", new List<int> { 1500 + country });
        rows.localPosition = U.Vector3.zero;
        var step = (IEnumerator)typeof(CountryScroller).GetMethod("ChangeChild", Any).Invoke(scroller, null);
        while (step.MoveNext()) { }
        var row = rows.GetChild(rows.childCount - 1);
        Check(row.GetChild(0).GetComponent<U.UI.Text>().text == "name " + country, $"country {country} has its own name");
        return row.GetComponent<U.UI.Image>().sprite;
    }

    /// Yellow, white, red and blue stripes, a green triangle at the hoist, and on it a white crescent open to the right
    /// with four stars in a line between its tips.
    void Drawing(U.Sprite flag)
    {
        var texture = flag.texture;
        int width = texture.width, height = texture.height;
        Check(width * 44 == height * 66 && flag.rect.width == width && flag.rect.height == height, $"it has the others' shape ({width}x{height})");
        Check(flag.rect.width / flag.pixelsPerUnit == .66f && flag.rect.height / flag.pixelsPerUnit == .44f, "and their size");
        if (System.Environment.GetEnvironmentVariable("KATAMARI_SHOTS") is { Length: > 0 } shots) File.WriteAllBytes(Path.Combine(shots, "comoros.png"), texture.EncodeToPNG());

        // From the upper left, 1 by 1.
        string At(float x, float y)
        {
            var c = texture.GetPixel((int)(x * width), height - 1 - (int)(y * height));
            if (c.a < 1) return "clear";
            return (c.r > .8f, c.g > .7f, c.b > .8f) switch
            {
                (true, true, true) => "white", (true, true, false) => "yellow", (true, false, false) => "red",
                _ => c.b > .5f && c.g < .4f ? "blue" : c.g > .4f && c.b < .4f && c.r < .2f ? "green" : $"({c})",
            };
        }
        void Is(string color, float x, float y, string what) => Check(At(x, y) == color, $"{what} is {At(x, y)}, not {color}");
        foreach (float x in new[] { .6f, .98f })
        {
            Is("yellow", x, .02f, "the first stripe"); Is("yellow", x, .23f, "the first stripe's end");
            Is("white", x, .27f, "the second"); Is("white", x, .48f, "the second's end");
            Is("red", x, .52f, "the third"); Is("red", x, .73f, "the third's end");
            Is("blue", x, .77f, "the last"); Is("blue", x, .98f, "the last's end");
        }
        Is("green", .01f, .1f, "the hoist above"); Is("green", .01f, .9f, "the hoist below"); Is("green", .46f, .5f, "the triangle's point");
        Is("yellow", .2f, .02f, "above the triangle"); Is("blue", .2f, .98f, "below the triangle");

        // Along the middle: the crescent, then green, as it is open to the right.
        var runs = Runs(Enumerable.Range(0, width / 2 - width / 50).Select(x => At((x + .5f) / width, .5f)));
        Check(string.Join(" ", runs.Select(r => r.Color)) == "green white green", $"the middle of the triangle reads {string.Join(" ", runs)}");
        // Down the line of the stars: the crescent's tip, four stars, the other tip.
        const float stars = 12.52f / 54;
        var down = Runs(Enumerable.Range(0, height).Select(y => At(stars, (y + .5f) / height))).Where(r => r.Color == "white").ToList();
        Check(down.Count is >= 4 and <= 6 && down.Count(r => r.Length > height / 20) == 4, $"four stars in a line: {string.Join(" ", down)}");
        var ends = Enumerable.Range(0, height).Where(y => At(stars - .02f, (y + .5f) / height) == "white").ToList();
        Check(ends[0] < height * .31f && ends[^1] > height * .69f, $"they are between the crescent's tips ({ends[0]} and {ends[^1]} of {height})");
    }

    readonly record struct Run(string Color, int Length) { public override string ToString() => $"{Color}x{Length}"; }

    /// The colours met, without the mixed ones at the edges.
    static List<Run> Runs(IEnumerable<string> colors)
    {
        var runs = new List<Run>();
        foreach (var color in colors.Where(c => c[0] != '('))
            if (runs.Count > 0 && runs[^1].Color == color) runs[^1] = new(color, runs[^1].Length + 1);
            else runs.Add(new(color, 1));
        return runs;
    }
}
#else
namespace KatamariReroll.Tests;
public partial class CreditFlagsContract : Godot.Node { }
#endif
