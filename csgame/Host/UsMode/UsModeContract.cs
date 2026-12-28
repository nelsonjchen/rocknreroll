using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Godot;
using KatamariReroll.Platform;
using Environment = System.Environment;

namespace KatamariReroll.Host.UsMode;

/// Synthetic opt-in contract; run with headless Dummy rendering/audio.
public partial class UsModeContract : Node
{
    int checks;
    void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        checks++;
    }

    public override void _Ready()
    {
        string root = Path.Combine(Path.GetTempPath(), "katamari-us-contract-" + Guid.NewGuid());
        string oldUs = Environment.GetEnvironmentVariable("KATAMARI_US_MODE");
        string oldFaithful = Environment.GetEnvironmentVariable("KATAMARI_FAITHFUL_MODE");
        try
        {
            Directory.CreateDirectory(root);
            var settings = Path.Combine(root, "settings.json");
            Check(!LocalizationSettings.ReadFlag(settings, "usLocalization", null), "absent defaults false");
            Check(LocalizationSettings.ReadFlag(settings, "usLocalization", "1"), "environment enables absent preference");
            File.WriteAllText(settings, """{"language":"french","usLocalization":true,"faithfulGameplay":false}""");
            Check(LocalizationSettings.ReadFlag(settings, "usLocalization", null), "persisted US preference");
            Check(!LocalizationSettings.ReadFlag(settings, "faithfulGameplay", null), "persisted faithful false");
            Check(LocalizationSettings.ReadFlag(settings, "faithfulGameplay", "1"), "environment overrides false");
            Check(LocalizationSettings.ReadFlag(settings, "usLocalization", "0"), "only one is an override");
            foreach (var invalid in new[] { "{", "null", "[]", """{"usLocalization":"true"}""", """{"usLocalization":1}""" })
            {
                File.WriteAllText(settings, invalid);
                Check(!LocalizationSettings.ReadFlag(settings, "usLocalization", null), "invalid preference defaults false: " + invalid);
            }
            Environment.SetEnvironmentVariable("KATAMARI_US_MODE", "1");
            Environment.SetEnvironmentVariable("KATAMARI_FAITHFUL_MODE", "1");
            Check(StandaloneSettings.UsLocalization && StandaloneSettings.FaithfulGameplay, "public settings use environment flags");

            var normalRoot = Path.Combine(root, "reroll", "movies");
            var usRoot = Path.Combine(root, "us", "movies");
            Directory.CreateDirectory(normalRoot); Directory.CreateDirectory(usRoot);
            var original = Path.Combine(normalRoot, "03.ogv"); var variant = Path.Combine(usRoot, "03.ogv");
            var manifest = Path.Combine(usRoot, "movies.json");
            File.WriteAllText(original, "synthetic original"); File.WriteAllText(variant, "synthetic US");
            string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
            void Manifest(bool accepted = true, int version = 2, string file = "03.ogv") => File.WriteAllText(manifest,
                JsonSerializer.Serialize(new { format_version = 1, movies = new { @__unused = 0 } }).Replace("\"__unused\":0",
                "\"03\":" + JsonSerializer.Serialize(new { file, output_sha256 = Hash(variant), reroll_sha256 = Hash(original),
                    validation = new { version }, sync = new { accepted } })));
            Check(MovieSelection.Select(normalRoot, "03.ogv", true) == original, "missing manifest falls back");
            Manifest();
            Check(MovieSelection.Select(normalRoot, "03.ogv", false) == original, "mode off preserves original");
            Check(MovieSelection.Select(normalRoot, "03.ogv", true) == variant, "validated variant selected");
            Manifest(version: 3); Check(MovieSelection.Select(normalRoot, "03.ogv", true) == variant, "sample-validated version 3 selected");
            Manifest(version: 4); Check(MovieSelection.Select(normalRoot, "03.ogv", true) == original, "unreviewed future validation refused");
            Manifest();
            Check(MovieSelection.Select(normalRoot, "47.ogv", true) == Path.Combine(normalRoot, "47.ogv"), "missing stem falls back");
            Manifest(false); Check(MovieSelection.Select(normalRoot, "03.ogv", true) == original, "unaccepted sync falls back");
            Manifest(version: 1); Check(MovieSelection.Select(normalRoot, "03.ogv", true) == original, "obsolete validation falls back");
            Manifest(file: "../03.ogv"); Check(MovieSelection.Select(normalRoot, "03.ogv", true) == original, "foreign entry refused");
            Manifest(); File.AppendAllText(variant, "corruption");
            Check(MovieSelection.Select(normalRoot, "03.ogv", true) == original, "US hash mismatch falls back");
            Manifest(); File.AppendAllText(original, "changed");
            Check(MovieSelection.Select(normalRoot, "03.ogv", true) == original, "different baseline falls back");
            Manifest(); File.Delete(variant);
            Check(MovieSelection.Select(normalRoot, "03.ogv", true) == original, "missing variant falls back");
            foreach (var invalid in new[] { "{", "null", "[]", "{}", """{"format_version":"1"}""" })
            {
                File.WriteAllText(manifest, invalid);
                Check(MovieSelection.Select(normalRoot, "03.ogv", true) == original, "invalid manifest falls back: " + invalid);
            }
            var voices = Path.Combine(root, "voices"); Directory.CreateDirectory(voices);
            Check(VoiceReplacementTable.Load(voices, true).Count == 0, "absent voice manifest is empty");
            var clip = Path.Combine(voices, "voice.wav"); File.WriteAllText(clip, "synthetic clip");
            var voiceManifest = Path.Combine(voices, "manifest.json");
            void VoiceManifest(string file = "voice.wav", int slot = 188) => File.WriteAllText(voiceManifest,
                JsonSerializer.Serialize(new { format_version = 1, voices = new System.Collections.Generic.Dictionary<string, object>
                { ["188"] = new { file, gamebank_slot = slot, validation_version = 1,
                    classification = "different_english_take", output_sha256 = Hash(clip) } } }));
            VoiceManifest();
            Check(VoiceReplacementTable.Load(voices, false).Count == 0, "disabled voice mode is empty");
            Check(VoiceReplacementTable.Load(voices, true)[188] == clip, "validated GameBank clip path");
            VoiceManifest(slot: 189); Check(VoiceReplacementTable.Load(voices, true).Count == 0, "voice slot mismatch refused");
            VoiceManifest(file: "../voice.wav"); Check(VoiceReplacementTable.Load(voices, true).Count == 0, "foreign voice path refused");
            VoiceManifest(file: "\0.wav"); Check(VoiceReplacementTable.Load(voices, true).Count == 0, "invalid voice filename refused");
            VoiceManifest(); File.AppendAllText(clip, "changed");
            Check(VoiceReplacementTable.Load(voices, true).Count == 0, "voice hash mismatch refused");
            File.WriteAllText(voiceManifest, "null");
            Check(VoiceReplacementTable.Load(voices, true).Count == 0, "malformed voice manifest empty");
            void BankManifest(int bank = 19, int slot = 188, bool accepted = true, string classification = "different_english_take") => File.WriteAllText(voiceManifest,
                JsonSerializer.Serialize(new { format_version = 2, banks = new System.Collections.Generic.Dictionary<string, object>
                { [bank.ToString()] = new System.Collections.Generic.Dictionary<string, object>
                  { [slot.ToString()] = new { file = "voice.wav", bank_index = bank, gamebank_slot = slot,
                      scream_kind = 35, @event = "collect", classification,
                      validation_version = 2, channels = 1, sample_rate = 48000, samples = 4800,
                      canonical_take_match = new { accepted }, output_sha256 = Hash(clip) } } } }));
            BankManifest();
            Check(VoiceReplacementTable.LoadBanks(voices, false).Count == 0, "disabled bank table empty");
            var bankTable = VoiceReplacementTable.LoadBanks(voices, true);
            Check(bankTable.Count == 1 && bankTable[(19, 188)].Path == clip, "validated bank-specific path");
            var cache = new System.Collections.Generic.Dictionary<(int Bank, int Slot), UnityEngine.AudioClip>();
            var originalClip = new UnityEngine.AudioClip { name = "original" };
            var replacement = VoiceReplacements.Select(bankTable, cache, 14, 188, originalClip);
            Check(replacement != originalClip && replacement.importedPath == clip && replacement.samples == 4800 &&
                  replacement.frequency == 48000 && replacement.channels == 1, "selected clip has imported PCM metadata");
            Check(VoiceReplacements.Select(bankTable, cache, 14, 188, originalClip) == replacement, "bank clip cached");
            Check(VoiceReplacements.Select(bankTable, cache, 13, 188, originalClip) == originalClip, "different bank falls back");
            Check(VoiceReplacements.Select(bankTable, cache, 14, 189, originalClip) == originalClip, "unclassified hit falls back");
            Check(VoiceReplacements.Select(bankTable, cache, 14, 188, null) == null, "original null slot remains null");
            Check(VoiceReplacementTable.MissionBank(25) == 4 && VoiceReplacementTable.MissionBank(31) == -1,
                  "shopdemo and unsupported mission mapping");
            BankManifest(bank: 5); Check(VoiceReplacementTable.LoadBanks(voices, true).Count == 0, "unsupported bank refused");
            BankManifest(slot: 189); Check(VoiceReplacementTable.LoadBanks(voices, true).Count == 0, "bank kind/variant mismatch refused");
            BankManifest(accepted: false); Check(VoiceReplacementTable.LoadBanks(voices, true).Count == 0, "uncorroborated bank take refused");
            BankManifest(classification: "different_usa_take");
            Check(VoiceReplacementTable.LoadBanks(voices, true).Count == 1, "region-proven USA take accepted");
            BankManifest(classification: "unresolved"); Check(VoiceReplacementTable.LoadBanks(voices, true).Count == 0, "unclassified take refused");
            BankManifest(); File.AppendAllText(clip, "changed again");
            Check(VoiceReplacementTable.LoadBanks(voices, true).Count == 0, "bank WAV hash mismatch refused");
            // Two entries, one with a damaged WAV: the good one stays.
            var clip2 = Path.Combine(voices, "voice2.wav"); File.WriteAllText(clip2, "second clip");
            object BankEntry(string file, int slot, int kind, string hash) => new { file, bank_index = 19, gamebank_slot = slot,
                scream_kind = kind, @event = "collect", classification = "different_english_take", validation_version = 2,
                channels = 1, sample_rate = 48000, samples = 4800, canonical_take_match = new { accepted = true }, output_sha256 = hash };
            File.WriteAllText(voiceManifest, JsonSerializer.Serialize(new { format_version = 2, banks = new System.Collections.Generic.Dictionary<string, object>
                { ["19"] = new System.Collections.Generic.Dictionary<string, object>
                  { ["188"] = BankEntry("voice.wav", 188, 35, new string('0', 64)), ["190"] = BankEntry("voice2.wav", 190, 36, Hash(clip2)) } } }));
            var partial = VoiceReplacementTable.LoadBanks(voices, true);
            Check(partial.Count == 1 && partial[(19, 190)].Path == clip2, "one bad bank WAV keeps the good entries");

            // A level whose own copy of a line the import kept back plays the same line as another level has it:
            // the reference copy, not merely the first. A line with no copy at all, or no reason given, stays REROLL's.
            object Copy(string file, int bank, double ncc) => new { file, bank_index = bank, gamebank_slot = 188, scream_kind = 35, @event = "collect",
                classification = "different_english_take", validation_version = 2, channels = 1, sample_rate = 48000, samples = 4800,
                canonical_take_match = new { accepted = true, ncc }, output_sha256 = Hash(Path.Combine(voices, file)) };
            var clip3 = Path.Combine(voices, "voice3.wav"); File.WriteAllText(clip3, "third clip");
            File.WriteAllText(voiceManifest, JsonSerializer.Serialize(new { format_version = 2,
                banks = new System.Collections.Generic.Dictionary<string, object> {
                    ["13"] = new System.Collections.Generic.Dictionary<string, object> { ["188"] = Copy("voice2.wav", 13, .97) },
                    ["28"] = new System.Collections.Generic.Dictionary<string, object> { ["188"] = Copy("voice3.wav", 28, 1) } },
                withheld = new System.Collections.Generic.Dictionary<string, string> { ["14:188"] = "", ["15:188"] = "", ["15:190"] = "", ["5:188"] = "", ["13:188"] = "", ["x"] = "" } }));
            var shared = VoiceReplacementTable.LoadBanks(voices, true); cache.Clear();
            string Line(int mission, int slot = 188) => VoiceReplacements.Select(shared, cache, mission, slot, originalClip).importedPath;
            Check(Line(9) == clip3 && Line(10) == clip3, "a level without its own copy plays the reference copy of the same line");
            Check(Line(8) == clip2 && Line(23) == clip3, "a level with its own copy keeps it");
            Check(Line(7) == null && Line(10, 190) == null, "a line nobody has, and a level the import does not name, stay REROLL's");
            Check(shared.Count == 4, "no other level gets it");

            // US film dub (MovieSelection.SelectFilm): only an intact track is chosen.
            var films = Path.Combine(root, "us", "films"); Directory.CreateDirectory(films);
            var usm = Path.Combine(root, "03.usm"); File.WriteAllText(usm, "synthetic usm");
            var sshd = Path.Combine(films, "03.sshd");
            var track = new byte[40 + 8192];
            "SShd"u8.CopyTo(track); "SSbd"u8.CopyTo(track.AsSpan(32));
            foreach (var (at, value) in new[] { (4, 8192 + 32), (8, 16), (12, 48000), (16, 2), (20, 4096), (36, 8192) })
                BitConverter.TryWriteBytes(track.AsSpan(at), value);
            File.WriteAllBytes(sshd, track);
            Check(KatamariReroll.Import.UsFilms.DecodeSshd(track).Length == 8192 / 16 * 28, "synthetic dub track decodes");
            var filmsManifest = Path.Combine(films, KatamariReroll.Import.UsFilms.ManifestName);
            void FilmManifest(string file = "03.sshd", bool offset = true, string hash = null)
            {
                var entry = new System.Text.Json.Nodes.JsonObject
                {
                    ["file"] = file, ["sshd_sha256"] = hash ?? Hash(sshd), ["output_samples"] = 100,
                    ["reroll_usm_bytes"] = new FileInfo(usm).Length,
                };
                if (offset) entry["offset_samples"] = 0;
                File.WriteAllText(filmsManifest, new System.Text.Json.Nodes.JsonObject
                    { ["format_version"] = KatamariReroll.Import.UsFilms.FormatVersion, ["films"] = new System.Text.Json.Nodes.JsonObject { ["03"] = entry } }
                    .ToJsonString());
            }
            FilmManifest();
            Check(MovieSelection.SelectFilm(normalRoot, usm, "03", true, out var dubPath) != null && dubPath == sshd, "intact dub selected");
            Check(MovieSelection.SelectFilm(normalRoot, usm, "03", false, out dubPath) == null && dubPath == null, "dub off keeps REROLL audio");
            FilmManifest(offset: false);
            Check(MovieSelection.SelectFilm(normalRoot, usm, "03", true, out dubPath) == null && dubPath == null, "missing offset_samples falls back");
            bool parseRefused = false;
            try { KatamariReroll.Import.UsFilms.Parse("03", new System.Text.Json.Nodes.JsonObject { ["output_samples"] = 1 }); }
            catch (FormatException) { parseRefused = true; }
            Check(parseRefused, "Parse names a missing field as a FormatException");
            FilmManifest(file: null);
            Check(MovieSelection.SelectFilm(normalRoot, usm, "03", true, out dubPath) == null && dubPath == null, "null dub file falls back");
            FilmManifest(file: "../03.sshd");
            Check(MovieSelection.SelectFilm(normalRoot, usm, "03", true, out dubPath) == null, "foreign dub path refused");
            FilmManifest(hash: Hash(sshd));
            File.WriteAllBytes(sshd, track.AsSpan(0, 4096).ToArray());
            bool truncatedThrows = false;
            try { KatamariReroll.Import.UsFilms.DecodeSshd(File.ReadAllBytes(sshd)); } catch (InvalidDataException) { truncatedThrows = true; }
            Check(truncatedThrows, "truncated dub track doesn't decode");
            Check(MovieSelection.SelectFilm(normalRoot, usm, "03", true, out dubPath) == null && dubPath == null, "truncated dub falls back to REROLL audio");
            File.Delete(sshd);
            Check(MovieSelection.SelectFilm(normalRoot, usm, "03", true, out dubPath) == null, "missing dub falls back");
            GD.Print($"us-mode-contract: PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PrintErr(e); GetTree().Quit(1); }
        finally
        {
            Environment.SetEnvironmentVariable("KATAMARI_US_MODE", oldUs);
            Environment.SetEnvironmentVariable("KATAMARI_FAITHFUL_MODE", oldFaithful);
            Directory.Delete(root, true);
        }
    }
}
