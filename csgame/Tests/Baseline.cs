using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Godot;

namespace KatamariReroll.Tests;

/// Results recorded once and compared in later runs, one per line in Tests/Expected/NAME.txt:
///   key TAB rule TAB value
/// The rule says how a later value may differ: "=" not at all; "~1e-6" each number by that much, relative to the larger
/// of 1 and the number; "<=" no higher; "report" by any amount (the largest difference is printed).
/// A run compares. Only KATAMARI_BASELINE_RECORD=1 writes the file: do that on code known to be right.
/// KATAMARI_BASELINE_OUT=folder also keeps this run's results and its Detail lines there.
public sealed class Baseline
{
    readonly string name;
    readonly List<(string Key, string Rule, string Value)> rows = new();
    readonly StringBuilder detail = new();
    int checks, failures;

    public Baseline(string name) { this.name = name; }

    static string Clean(string text) => text.Replace('\t', ' ').Replace('\n', ' ');
    public static string Number(float value) => value == 0 ? "0" : value.ToString("R", CultureInfo.InvariantCulture); // -0 is 0

    public void Exact(string key, string value) => rows.Add((Clean(key), "=", Clean(value)));
    public void Near(string key, string tolerance, params float[] values) => rows.Add((Clean(key), "~" + tolerance, string.Join(' ', values.Select(Number))));
    public void AtMost(string key, int value) => rows.Add((Clean(key), "<=", value.ToString(CultureInfo.InvariantCulture)));
    public void Report(string key, params float[] values) => rows.Add((Clean(key), "report", string.Join(' ', values.Select(Number))));
    /// Text behind a hashed row, for reading a difference. Kept only in KATAMARI_BASELINE_OUT.
    public void Detail(string line) => detail.Append(line).Append('\n');

    /// A rule that holds for old and new code alike, without a recorded value.
    public void Check(bool condition, string rule)
    {
        checks++;
        if (condition) return;
        if (failures++ < 20) GD.PrintErr($"  NOT {rule}");
    }
    public static bool Close(float a, float b, float tolerance) =>
        a == b || float.IsNaN(a) && float.IsNaN(b) || Math.Abs((double)a - b) <= tolerance * Math.Max(1.0, Math.Max(Math.Abs((double)a), Math.Abs((double)b)));

    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12].ToLowerInvariant();

    static float[] Numbers(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(part => float.Parse(part, CultureInfo.InvariantCulture)).ToArray();

    static bool Matches(string rule, string expected, string now, ref double largest)
    {
        if (rule == "=") return expected == now;
        if (rule == "<=") return int.Parse(now, CultureInfo.InvariantCulture) <= int.Parse(expected, CultureInfo.InvariantCulture);
        float[] a = Numbers(expected), b = Numbers(now);
        if (a.Length != b.Length) return false;
        float tolerance = rule == "report" ? float.PositiveInfinity : float.Parse(rule[1..], CultureInfo.InvariantCulture);
        bool same = true;
        for (int i = 0; i < a.Length; i++)
        {
            if (float.IsFinite(a[i]) && float.IsFinite(b[i]))
                largest = Math.Max(largest, Math.Abs((double)a[i] - b[i]) / Math.Max(1.0, Math.Max(Math.Abs((double)a[i]), Math.Abs((double)b[i]))));
            else if (rule != "report" && !a[i].Equals(b[i])) same = false;
            same &= rule == "report" || Close(a[i], b[i], tolerance);
        }
        return same;
    }

    /// Compares (or records) and prints the verdict. Returns the exit code.
    public int Finish()
    {
        string text = string.Concat(rows.Select(row => $"{row.Key}\t{row.Rule}\t{row.Value}\n"));
        if (System.Environment.GetEnvironmentVariable("KATAMARI_BASELINE_OUT") is { Length: > 0 } keep)
        {
            Directory.CreateDirectory(keep);
            File.WriteAllText(Path.Combine(keep, name + ".txt"), text);
            if (detail.Length > 0) File.WriteAllText(Path.Combine(keep, name + ".detail.txt"), detail.ToString());
        }
        var repeated = rows.GroupBy(row => row.Key).FirstOrDefault(group => group.Count() > 1);
        Check(repeated == null, $"each key is used once: {repeated?.Key}");
        Check(rows.Count > 0, "something was measured");
        string path = Path.Combine(ProjectSettings.GlobalizePath("res://"), "Tests", "Expected", name + ".txt");
        if (System.Environment.GetEnvironmentVariable("KATAMARI_BASELINE_RECORD") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (failures == 0) File.WriteAllText(path, text);
            GD.Print($"{name}: RECORDED {rows.Count} results, {failures} of {checks} rules broken");
            return failures == 0 ? 0 : 1;
        }
        if (!File.Exists(path)) { GD.PrintErr($"{name}: FAIL no recorded results at {path}"); return 1; }

        var expected = File.ReadAllLines(path).Select(line => line.Split('\t')).ToDictionary(part => part[0], part => (Rule: part[1], Value: part[2]));
        int wrong = 0;
        void Wrong(string message) { if (wrong++ < 20) GD.PrintErr("  DIFFERENT " + (message.Length > 700 ? message[..700] + "..." : message)); }
        double largestNear = 0, largestReport = 0;
        foreach (var (key, rule, value) in rows)
        {
            if (!expected.Remove(key, out var old)) { Wrong($"{key}: not recorded, now {value}"); continue; }
            if (old.Rule != rule) { Wrong($"{key}: recorded with rule {old.Rule}, now {rule}"); continue; }
            bool same = rule == "report" ? Matches(rule, old.Value, value, ref largestReport) : Matches(rule, old.Value, value, ref largestNear);
            if (!same) Wrong($"{key} ({rule}): {old.Value} -> {value}");
        }
        foreach (var key in expected.Keys) Wrong($"{key}: recorded, but not measured now");
        bool passed = wrong == 0 && failures == 0;
        string verdict = $"{name}: {(passed ? "PASS" : "FAIL")} {rows.Count} results, {wrong} different, {failures} of {checks} rules broken; largest differences: {largestNear:G3} compared, {largestReport:G3} reported";
        if (passed) GD.Print(verdict); else GD.PrintErr(verdict);
        return passed ? 0 : 1;
    }
}
