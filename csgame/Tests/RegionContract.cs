using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Godot;
using KatamariReroll.Data;
using KatamariReroll.Import;
using KatamariReroll.Platform;

namespace KatamariReroll.Tests;

/// Setup and loading on a computer set to any region (headless):
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/region_contract.tscn
/// - The game's own culture: REROLL's negative numbers and its searches in text work, dates and decimals stay the player's.
///   Japanese names are in Japanese order on a Japanese computer, other names in the usual order everywhere.
/// - Game data made under one region is read under every other, also data from before December 2026 with another minus sign.
/// - GameImport works in the invariant culture and gives the caller's back.
/// - With KATAMARI_DATA (REROLL's katamari_Data): REROLL's code comes out of the decompiler as the edit list expects it,
///   and the ids of converted data are plain numbers.
public partial class RegionContract : Node
{
    static readonly string[] Regions = { "en-US", "tr-TR", "az-Latn-AZ", "sv-SE", "da-DK", "de-DE", "th-TH", "en-TH", "ar-EG", "ar-SA", "he-IL", "fa-IR", "hu-HU", "ja-JP", "en-JP" };
    int checks, failed;

    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failed++;
        GD.Print((condition ? "  ok " : "  FAIL ") + label);
    }

    static T Under<T>(CultureInfo culture, Func<T> work)
    {
        var (before, ui) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try { CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = culture; return work(); }
        finally { (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (before, ui); }
    }
    static T Under<T>(string region, Func<T> work) => Under(new CultureInfo(region), work);

    public override void _Ready()
    {
        var scratch = Directory.CreateTempSubdirectory("region-contract").FullName;
        try
        {
            TheGame();
            Names();
            Languages();
            PhotoDate();
            Ids(scratch);
            Import(scratch);
            if (System.Environment.GetEnvironmentVariable("KATAMARI_DATA") is { Length: > 0 } data) { Code(scratch, data); Dump(scratch, data); }
            else GD.Print("  not run: KATAMARI_DATA isn't set (rebuilding REROLL's code, converting its data)");
        }
        catch (Exception e) { failed++; GD.PrintErr(e); }
        finally { Directory.Delete(scratch, true); }
        GD.Print($"region-contract: {(failed == 0 ? "PASS" : "FAIL")} {checks - failed}/{checks}");
        GetTree().Quit(failed == 0 ? 0 : 1);
    }

    void TheGame()
    {
        static bool Plain() => CultureInfo.CurrentCulture.CompareInfo.Name == (CultureInfo.CurrentCulture.TwoLetterISOLanguageName == "ja" || CultureInfo.CurrentCulture.Name.EndsWith("-JP") ? "ja-JP" : "") && CultureInfo.CurrentCulture.NumberFormat.NegativeSign == "-";
        bool onThread = false;
        var thread = new System.Threading.Thread(() => onThread = Plain());
        using (System.Threading.ExecutionContext.SuppressFlow()) thread.Start();
        thread.Join();
        Check(Plain() && onThread, $"the game started with it ({CultureInfo.CurrentCulture.Name}), on every thread");
        var now = new DateTime(2026, 12, 24, 17, 5, 0);
        foreach (var name in Regions)
        {
            var player = new CultureInfo(name);
            var game = Region.ForGame(player);
            var wrong = Under(game, () =>
            {
                var found = new List<string>();
                // 19 rows of REROLL's mission table have the item -1.
                if (!int.TryParse("-1", out int item) || item != -1 || (-1).ToString() != "-1") found.Add("-1 is no number");
                // Text searches as in REROLL's message and scene code. Thai skips punctuation, and Hungarian has "cs" for a letter.
                if ("water".StartsWith("--") || "a-b".IndexOf("-") != 1 || "@m@".IndexOf("@", 1) != 2 || "x".IndexOf("{") != -1) found.Add("punctuation is skipped");
                if (!"csiga".StartsWith("c") || !"Kaas".StartsWith("Ka")) found.Add("letters are joined");
                return found;
            });
            Check(wrong.Count == 0, $"{name}: REROLL reads its texts {string.Join(", ", wrong)}");
            string Shown(CultureInfo culture) => Under(culture, () => $"{now:yyyy/MM/dd HH:mm} {now:d} {1234.5f:N1} {1.5f} {"IMAGE".ToLower()} {"i".ToUpper()}");
            Check(game.Name == name && Shown(game) == Shown(player), $"{name}: dates, decimals and small letters stay the player's ({Shown(game)})");
        }
        // The number format picked by hand in a Mac's Language & Region, in another region than its own.
        foreach (var (region, mark, right) in new[] { ("en-US", ",", "1,5 1.234,5"), ("de-DE", ".", "1.5 1,234.5"), ("en-US", null, "1.5 1,234.5"), ("de-DE", "\u066B", "1,5 1.234,5") })
        {
            string shown = Under(Region.ForGame(new CultureInfo(region), mark), () => $"{1.5f} {1234.5f:N1}{(float.TryParse(1.5f.ToString(), out float back) && back == 1.5f ? "" : " not read back")}");
            Check(shown == right, $"{region} with \"{mark}\": {shown}, not {right}");
        }
        // The Collection's Names page sorts with string.Compare. In Japanese a long-vowel mark counts as the vowel before it.
        string Sorted(string region, params string[] names) => Under(Region.ForGame(new CultureInfo(region)), () =>
        {
            var list = new List<string>(names);
            list.Sort((a, b) => string.Compare(a, b));
            return string.Join(" ", list);
        });
        // A Mac calls the app's culture en-JP on a Japanese computer, since the app itself has no Japanese parts.
        foreach (var region in new[] { "ja-JP", "en-JP" })
            Check(Sorted(region, "\u30AD\u30EA\u30FC\u30F3", "\u30AD\u30EA\u30A2\u30F3") == "\u30AD\u30EA\u30A2\u30F3 \u30AD\u30EA\u30FC\u30F3", $"{region}: Kirian comes before Kiriin, as Japanese sorts them");
        // Lithuanian has y beside i, Czech has ch after h.
        foreach (var region in new[] { "en-US", "ja-JP", "en-JP", "lt-LT", "cs-CZ" })
            Check(Sorted(region, "Dora", "Chloe", "Ayako", "Akira", "Cora") == "Akira Ayako Chloe Cora Dora", $"{region}: other names are in the usual order");
    }

    /// The Names page is in the game's language, which isn't always the region's: Japanese on a computer set to the United States.
    void Names()
    {
        string Sorted(string region, params string[] names) => Under(Region.ForGame(new CultureInfo(region)), () =>
        {
            var list = new List<string>(names);
            list.Sort((a, b) => string.Compare(a, b));
            return string.Join(" ", list);
        });
        try
        {
            foreach (var region in new[] { "en-US", "de-DE", "th-TH", "ja-JP" })
            {
                Region.SortFor("japanese");
                Check(Sorted(region, "\u30AD\u30EA\u30FC\u30F3", "\u30AD\u30EA\u30A2\u30F3") == "\u30AD\u30EA\u30A2\u30F3 \u30AD\u30EA\u30FC\u30F3", $"the game in Japanese, {region}: names are in Japanese order");
                Check(Under(Region.ForGame(new CultureInfo(region)), () => "a-b".IndexOf("-") == 1 && !"water".StartsWith("--") && "@m@".IndexOf("@", 1) == 2), $"and REROLL's searches still work");
                Region.SortFor("english");
                Check(Sorted(region, "Dora", "Chloe", "Ayako", "Akira", "Cora") == "Akira Ayako Chloe Cora Dora", $"the game in English, {region}: the usual order");
            }
        }
        finally { Region.SortFor("english"); }
    }

    /// The first language in the computer's list that REROLL has. macOS and its apps go down that list too.
    void Languages()
    {
        foreach (var (list, right) in new[]
        {
            ("ca-ES es-ES", "spanish"), ("gsw-CH de-CH", "german"), ("eu_ES fr_FR es_ES", "french"), ("pt-PT en-GB es-ES", "english"), ("ko-KR", "english"),
            ("ko-KR ja-JP", "japanese"), ("ja", "japanese"), ("it-IT", "italian"), ("en-US de-DE", "english"), ("", "english"),
        })
            Check(SystemLanguages.Choose(list.Split(' ', StringSplitOptions.RemoveEmptyEntries)) == right, $"languages {(list == "" ? "none" : list)}: {right} ({SystemLanguages.Choose(list.Split(' ', StringSplitOptions.RemoveEmptyEntries))})");
        // Windows: its own language, then the player's list (a stand-in here; the real one is read only on Windows).
        foreach (var (shown, list, right) in new[]
        {
            ("ca_ES", "ca-ES es-ES", "spanish"), ("eu_ES", "eu-ES fr-FR", "french"), ("ca_ES", "es-ES ca-ES", "spanish"), ("pt_PT", "pt-PT en-GB es-ES", "english"),
            ("en_US", "de-DE en-US", "english"), ("de_DE", "", "german"), ("ca_ES", "", "english"), ("ca_ES", null, "english"), ("fr_FR", "throws", "french"),
        })
        {
            string[] Read() => list == "throws" ? throw new UnauthorizedAccessException("no") : list?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var got = SystemLanguages.Choose(SystemLanguages.Windows(shown, Read));
            Check(got == right, $"Windows in {shown}, preferred languages {list ?? "missing"}: {right} ({got})");
        }
        var mine = SystemLanguages.All();
        Check(mine.Length > 0 && (!OperatingSystem.IsMacOS() || SystemLanguages.Code(mine[0]) == OS.GetLocaleLanguage()), $"this computer's list is read ({string.Join(", ", mine)}; Godot says {OS.GetLocaleLanguage()})");
        GD.Print($"  this computer's game language: {StandaloneSettings.GameLanguage}, setup's {Setup.WhereToChange.Language()}");
        Check(StandaloneSettings.GameLanguage == Setup.WhereToChange.Language(), "the game and setup choose the same");
    }

    /// The Prince's camera keeps a photo's date in six characters. In Taiwan's own calendar 2026 is the year 115.
    void PhotoDate()
    {
        const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
        var cameraType = typeof(GlobalWork).Assembly.GetType("OujiCameraController", throwOnError: true); // by name: the public stub doesn't have it
        var taiwan = new CultureInfo("zh-TW");
        taiwan.DateTimeFormat.Calendar = new TaiwanCalendar();
        foreach (var (name, player) in new[] { ("en-US", new CultureInfo("en-US")), ("Taiwan's calendar", taiwan) })
        {
            var date = Under(Region.ForGame(player), () =>
            {
                // The shot, from where it has the picture: no scene, camera or sound.
                var camera = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(cameraType);
                void Set(object on, string field, object value) => on.GetType().GetFields(inside).First(f => f.Name == field || f.Name.StartsWith($"<{field}>")).SetValue(on, value);
                var game = (GlobalWork)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(GlobalWork));
                game.siGame = new SI_GAME();
                var view = new UnityEngine.RenderTexture(16, 16, 0);
                var image = new UnityEngine.GameObject("photo").AddComponent<UnityEngine.UI.RawImage>();
                image.texture = view;
                Set(camera, "_gWork", game);
                Set(camera, "_rImage", image);
                Set(camera, "rTexture", view);
                Set(camera, "_textureS", new UnityEngine.Texture2D[3]);
                var shot = (System.Collections.IEnumerator)cameraType.GetMethod("ToTexture2D", inside).Invoke(camera, null);
                Set(shot, "rt", view);
                shot.GetType().GetField("<>1__state", inside).SetValue(shot, 1);
                try { shot.MoveNext(); }
                catch (NullReferenceException) { } // the photo slots on the screen, after the photo is kept
                return new string(game.siGame.newPhotoDate[0]);
            });
            var today = DateTime.Now.ToString("yyMMdd", CultureInfo.InvariantCulture);
            Check(date == today, $"{name}: a photo taken today is dated {today} ({date})");
        }
    }

    // ---- Object ids in converted data

    static SerializedFileData Written(string root, string minus)
    {
        Directory.CreateDirectory(Path.Combine(root, "g"));
        File.WriteAllText(Path.Combine(root, "index.json"), """{"sources":{"s":{"group":"g","files":["scene"]}}}""");
        var text = "{\"objects\":[{\"id\":\"" + minus + "5\",\"c\":114,\"t\":\"MonoBehaviour\",\"d\":{\"m_Name\":\"five\",\"m_Skin\":[1]}},"
            + "{\"id\":\"" + minus + "9223036065170337245\",\"c\":43,\"t\":\"Mesh\",\"d\":{\"m_Name\":\"mesh\",\"m_Skin\":[1,2]}},{\"id\":\"7\",\"c\":1,\"t\":\"GameObject\",\"d\":{\"m_Name\":\"seven\"}}],\"externals\":[]}";
        using var compressor = new ZstdSharp.Compressor();
        File.WriteAllBytes(Path.Combine(root, "g/scene.json.zst"), compressor.Wrap(Encoding.UTF8.GetBytes(text)).ToArray());
        return new DumpStore(root).Load("scene");
    }

    void Ids(string scratch)
    {
        // Plain; Swedish; Hebrew; Arabic; Persian; Pashto: what the numbers of each looked like in a file.
        foreach (var (sign, minus) in new[] { ("plain", "-"), ("Swedish", "\u2212"), ("Hebrew", "\u200e-"), ("Arabic", "\u061c-"), ("Persian", "\u200e\u2212"), ("Pashto", "\u200e-\u200e") })
        {
            var unread = new List<string>();
            foreach (var region in Regions)
                try
                {
                    Under(region, () =>
                    {
                        var file = Written(Path.Combine(scratch, $"ids-{sign}-{region}"), minus);
                        string Name(long id) => SerializedFileData.Data(file.RuntimeObjects[id]).GetProperty("m_Name").GetString();
                        if (Name(-5) != "five" || Name(-9223036065170337245) != "mesh" || Name(7) != "seven") throw new FormatException("another object");
                        return 0;
                    });
                }
                catch (Exception e) when (e is FormatException or KeyNotFoundException) { unread.Add(region); }
            Check(unread.Count == 0, $"data with a {sign} minus sign is read in every region{(unread.Count > 0 ? "; not in " + string.Join(", ", unread) : "")}");
        }
    }

    // ---- Setup

    void Import(string scratch)
    {
        // A finished import, so that only the culture its stages would run in is seen.
        var (reroll, root) = (Path.Combine(scratch, "REROLL"), Path.Combine(scratch, "game-data"));
        foreach (var file in RerollCopy.Look(reroll).Missing)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(reroll, file)));
            File.WriteAllText(Path.Combine(reroll, file), "fixture");
        }
        File.WriteAllText(Path.Combine(reroll, "katamari_Data", "Managed", "Assembly-CSharp.dll"), "code");
        Directory.CreateDirectory(Path.Combine(root, "cs"));
        Directory.CreateDirectory(Path.Combine(root, "reroll", "audio"));
        File.WriteAllText(Path.Combine(root, "reroll", "audio", "host_manifest.json"), "{}");
        var sources = new JsonObject();
        foreach (var name in RerollCopy.UnitySources) sources[name] = new JsonObject { ["group"] = "none", ["files"] = new JsonArray(), ["failures"] = new JsonArray() };
        File.WriteAllText(Path.Combine(root, "cs", "index.json"), new JsonObject { ["sources"] = sources }.ToJsonString());
        File.WriteAllText(Path.Combine(root, GameImport.RecordName), new JsonObject
        {
            ["version"] = GameImport.Version, ["gameCode"] = GameImport.GameCode(reroll), ["reroll"] = reroll,
            ["stages"] = new JsonArray(GameImport.Stages.Select(s => (JsonNode)s).ToArray()),
        }.ToJsonString());
        var seen = new HashSet<string>();
        string after = Under("tr-TR", () =>
        {
            new GameImport(reroll, root) { Log = _ => { }, Progress = (_, _) => seen.Add(CultureInfo.CurrentCulture.Name + "|" + CultureInfo.CurrentUICulture.Name) }.Run();
            return CultureInfo.CurrentCulture.Name + "|" + CultureInfo.CurrentUICulture.Name;
        });
        Check(seen.SetEquals(new[] { "|" }), $"setup's stages run in no region's culture ({string.Join(", ", seen.Select(s => $"\"{s}\""))})");
        Check(after == "tr-TR|tr-TR", "and the player's is back afterwards");
    }

    static string Resource(string path) => File.ReadAllText(Path.Combine(ProjectSettings.GlobalizePath("res://"), path));

    void Code(string scratch, string data)
    {
        var expected = "";
        foreach (var region in new[] { "en-US", "tr-TR", "az-Latn-AZ", "sv-SE", "da-DK", "de-DE", "th-TH", "ar-EG" })
        {
            var build = new RecoveredBuild
            {
                RerollDir = Path.GetDirectoryName(Path.GetFullPath(data)), OutputDir = Path.Combine(scratch, "code-" + region),
                SourcesConfigJson = Resource("recovered-sources.json"), EditListJson = Resource("patches/recovered.editlist.json"), Log = _ => { },
            };
            string error = null, sum = null;
            // Without the app's assemblies the compiler stops; the edit list was applied by then.
            try { Under(region, build.Run); } catch (Exception e) when (e is InvalidDataException or EditList.MismatchException) { error = e.Message; }
            if (Directory.Exists(build.PatchedDir))
                sum = Convert.ToHexString(SHA256.HashData(Directory.GetFiles(build.PatchedDir, "*", SearchOption.AllDirectories)
                    .OrderBy(p => p, StringComparer.Ordinal).SelectMany(File.ReadAllBytes).ToArray()));
            if (region == "en-US") expected = sum;
            Check(error == null && build.Report.ContainsKey("patched_files") && sum == expected, $"{region}: REROLL's code is rebuilt the same {error?[..Math.Min(error.Length, 90)]}");
            Directory.Delete(build.OutputDir, true);
        }
    }

    void Dump(string scratch, string data)
    {
        foreach (var region in new[] { "sv-SE", "ar-EG", "fa-IR" })
        {
            var root = Path.Combine(scratch, "dump-" + region);
            Under(region, () => new UnityDump(data, root, ClassLayouts.Embedded()) { WritePayloads = false, Log = _ => { } }.Run(new[] { "bundle/mission" }));
            using var decompressor = new ZstdSharp.Decompressor();
            var ids = Directory.GetFiles(root, "*.json.zst", SearchOption.AllDirectories).SelectMany(file =>
            {
                using var document = JsonDocument.Parse(decompressor.Unwrap(File.ReadAllBytes(file)).ToArray());
                return document.RootElement.GetProperty("objects").EnumerateArray().Select(o => o.GetProperty("id").GetString()).ToArray();
            }).ToArray();
            Check(ids.Any(id => id.StartsWith('-')) && ids.All(id => id.TrimStart('-').All(char.IsAsciiDigit)), $"{region}: {ids.Length} converted objects have plain ids ({ids[0]})");
        }
        // A payload in REROLL's own files, asked for with the id of older data.
        using var dumped = JsonDocument.Parse(new ZstdSharp.Decompressor().Unwrap(File.ReadAllBytes(
            Directory.GetFiles(Path.Combine(scratch, "dump-sv-SE"), "*.json.zst", SearchOption.AllDirectories)[0])).ToArray());
        var asset = dumped.RootElement.GetProperty("objects").EnumerateArray().First(o => o.TryGetProperty("side", out _) && o.GetProperty("id").GetString()[^1] is not '0' && o.GetProperty("id").GetString()[0] is not (>= '0' and <= '9'));
        var number = asset.GetProperty("id").GetString().TrimStart('-', '\u2212');
        var name = Path.GetFileName(Directory.GetFiles(Path.Combine(scratch, "dump-sv-SE"), "*.json.zst", SearchOption.AllDirectories)[0]).Replace(".json.zst", "");
        foreach (var (region, minus) in new[] { ("en-US", "-"), ("ar-EG", "-"), ("en-US", "\u2212") })
        {
            byte[] bytes = null;
            try { bytes = Under(region, () => new UnitySideReader(data).Read(UnitySideReader.Locator("bundle__mission", name, minus + number, asset.GetProperty("side").GetProperty("ref").GetString()))); }
            catch (FormatException) { }
            Check(bytes?.Length > 0, $"{region}: REROLL's file {minus}{number} opens");
        }
    }
}
