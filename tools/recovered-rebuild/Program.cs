// recovered-rebuild: console front end for csgame/Import/RecoveredBuild.cs.
//
//   recovered-rebuild --reroll <REROLL folder> --out <scratch data folder>
//       --sources csgame/recovered-sources.json --edits csgame/patches/recovered.editlist.json
//       --ref <KatamariReroll.dll> --ref <GodotSharp.dll> --ref <ZstdSharp.dll>
//       [--compare-raw <dir>] [--compare-patched <dir>] [--allow-unknown-hash]
//       [--metadata-only --runtime-dir <ref pack>]   (dev bootstrap: reference
//       assembly for the split host)
//
// --compare-raw checks the fresh decompile of the selected files against a
// previous decompile (the ilspycmd -p reference); --compare-patched checks
// the patched sources against a reference copy (pristine + git apply).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KatamariReroll.Import;

var options = new Dictionary<string, List<string>>();
for (int i = 0; i < args.Length; i++)
{
    if (!args[i].StartsWith("--")) { Console.Error.WriteLine($"unexpected {args[i]}"); return 2; }
    var key = args[i].Substring(2);
    if (!options.TryGetValue(key, out var list)) options[key] = list = new List<string>();
    if (key is "allow-unknown-hash" or "metadata-only") continue;
    list.Add(args[++i]);
}
string One(string key) => options.TryGetValue(key, out var v) ? v.Last() : null;

var rebuilder = new RecoveredBuild
{
    RerollDir = One("reroll"),
    OutputDir = One("out"),
    SourcesConfigJson = File.ReadAllText(One("sources")),
    EditListJson = File.ReadAllText(One("edits")),
    References = options.TryGetValue("ref", out var refs) ? refs : new List<string>(),
    AllowUnknownHash = options.ContainsKey("allow-unknown-hash"),
    MetadataOnly = options.ContainsKey("metadata-only"),
    // Dev bootstrap: compile against a reference pack instead of this
    // process's runtime, so the SDK-built host sees System.Runtime.
    RuntimeDirectory = One("runtime-dir"),
};
bool ok;
try { ok = rebuilder.Run(); }
catch (Exception e) { Console.Error.WriteLine(e); return 1; }

int Compare(string label, string reference, string candidate, IEnumerable<string> files)
{
    int same = 0, differ = 0, missing = 0;
    foreach (var relative in files)
    {
        var a = Path.Combine(reference, relative);
        var b = Path.Combine(candidate, relative);
        if (!File.Exists(a) || !File.Exists(b)) { missing++; Console.WriteLine($"[{label}] missing {relative}"); continue; }
        if (File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b))) same++;
        else { differ++; Console.WriteLine($"[{label}] differs {relative}"); }
    }
    Console.WriteLine($"[{label}] {same} identical, {differ} differ, {missing} missing");
    return differ + missing;
}

var selection = RecoveredBuild.SelectFiles(rebuilder.DecompiledDir, rebuilder.SourcesConfigJson);
if (One("compare-raw") is { } raw) Compare("raw", raw, rebuilder.DecompiledDir, selection);
if (One("compare-patched") is { } patched) Compare("patched", patched, rebuilder.PatchedDir, selection);
Console.WriteLine(ok ? $"wrote {rebuilder.DllPath}" : "rebuild failed");
return ok ? 0 : 1;
