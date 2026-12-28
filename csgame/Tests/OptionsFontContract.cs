using System;
using System.IO;
using System.Linq;
using System.Reflection;
using DefineEnum;
using Godot;
using MyGame;

namespace KatamariReroll.Tests;

/// Every character the port draws on REROLL's option pages and rows
/// (Host.OptionsPage.PortText: the Play page and the bird's extra rows, in all
/// six languages) is in the font those pages use, SeuratPro-B
/// (resources.assets 1175), so nothing falls back to another font.
/// A switch's OFF and ON are REROLL's own words; its French ones agree with REROLL's
/// feminine rows, so the port's rows show its French "No" and "Yes" instead. The
/// tutorial song has the name REROLL's sound library gives it.
/// Its name is the first level's.
/// KATAMARI_IMPORT is the imported folder (default local/imported/cs). Headless.
public partial class OptionsFontContract : Node
{
    public override void _Ready()
    {
        int failures = 0;
        try
        {
            var import = System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT")
                ?? Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "../local/imported/cs"));
            var path = Path.Combine(import, "resources.assets", "resources.assets.1175.ttf");
            var font = new FontFile();
            if (font.LoadDynamicFont(path) != Error.Ok) throw new Exception($"can't load {path}");
            GD.Print($"[options-font] {font.GetFontName()} from {path}");
            var texts = Host.OptionsPage.PortText().ToList();
            foreach (var text in texts)
            {
                var missing = text.Where(c => !char.IsWhiteSpace(c) && !font.HasChar(c)).Distinct().ToArray();
                if (missing.Length == 0) continue;
                failures++;
                GD.PrintErr($"[options-font] \"{text}\" is missing {string.Join(" ", missing.Select(c => $"U+{(int)c:X4} {c}"))}");
            }
            GD.Print($"[options-font] {texts.Count} labels, {texts.Sum(t => t.Length)} characters, {failures} with missing glyphs");
        }
        catch (Exception e) { failures++; GD.PrintErr($"[options-font] {e.Message}"); }
        try { failures += Values(); }
        catch (Exception e) { failures++; GD.PrintErr($"[options-font] {e}"); }
        GD.Print(failures == 0 ? "[options-font] PASS" : "[options-font] FAIL");
        GetTree().Quit(failures == 0 ? 0 : 1);
    }

    /// What the pages' own rows show, with each text's ID standing in for REROLL's words.
    static int Values()
    {
        int failures = 0;
        void Check(bool condition, string label) { if (!condition) failures++; GD.Print((condition ? "  ok " : "  FAIL ") + label); }
        const BindingFlags inside = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        var instance = typeof(SingletonMonoBehaviour<GlobalWork>).GetField("instance", inside);
        var before = instance.GetValue(null);
        var holder = new UnityEngine.GameObject("GlobalWork");
        holder.SetActive(false);
        var work = holder.AddComponent<GlobalWork>();
        var table = UnityEngine.ScriptableObject.CreateInstance<Entity_king_text>();
        // REROLL's table has a seventh column, Traditional Chinese, empty for the song.
        foreach (var id in new[] { "UI_SYS_029", "UI_SYS_030", "UI_SYS_220", "UI_SYS_221", "UI_MON_036" })
            table.list.Add(new() { TEXT_ID = id, SPEAKER = "", AUDIO_FILENAME = "", TEXT_DATA = Enumerable.Range(0, 7).Select(l => l == 6 && id == "UI_MON_036" ? "" : id).ToList() });
        typeof(Entity_king_text).GetMethod("OnEnable", inside).Invoke(table, null);
        work.localKingText = table;
        try
        {
            instance.SetValue(null, work);
            // WANDA WANDA or You Are Smart plays in the level after the tutorial, not in the tutorial.
            for (int language = 0; language < 6; language++)
                Check(!Host.OptionsPage.SongLabel[language].Contains(Host.TutorialReplay.Label[language], StringComparison.OrdinalIgnoreCase), $"language {language}: \"{Host.OptionsPage.SongLabel[language]}\" is not named after the tutorial");
            foreach (var language in Enumerable.Range(0, 7))
            {
                work.language = (LANGUAGE)language;
                var expected = language == 2 ? "UI_SYS_030 UI_SYS_029" : "UI_SYS_221 UI_SYS_220";
                var song = language == 6 ? "You Are Smart" : "UI_MON_036";
                foreach (var row in Host.OptionsPage.Play.Rows().Concat(Host.OptionsPage.Presentation.Rows()).Concat(Host.OptionsPage.UsDisc.Rows()).Where(row => row.Values != null))
                {
                    var shown = row.Values();
                    if (row.Label == Host.OptionsPage.SongLabel) Check(shown.SequenceEqual(new[] { song, "WANDA WANDA" }), $"language {language}, {row.Label[1]}: {string.Join(" / ", shown)}");
                    else Check(string.Join(" ", shown) == expected, $"language {language}, {row.Label[1]}: {string.Join(" / ", shown)}");
                }
            }
        }
        finally { instance.SetValue(null, before); }
        return failures;
    }
}
