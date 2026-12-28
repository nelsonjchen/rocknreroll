using System;
using System.Collections.Generic;
using Godot;
using KatamariReroll.Platform;
using Move = KatamariReroll.Platform.MoveToApplications;

namespace KatamariReroll.Tests;

/// MoveToApplications' decisions (headless, no files touched): which launch
/// places are offered a move, which disk image is ejected, which copies go to
/// the Trash, and the install sequence's rollback, against a fake file system.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/move_to_applications_contract.tscn
public partial class MoveToApplicationsContract : Node
{
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); }

    // `hdiutil info` text: a DMG stored on an external drive, mounted at
    // "/Volumes/Rock and Reroll"; the drive itself is not a disk image.
    const string Info =
        "framework       : 710\ndriver          : 710\nimages          : 1\n================================================\n" +
        "image-path      : /Volumes/SSD/Downloads/Rock and Reroll.dmg\nimage-alias     : /Volumes/SSD/Downloads/Rock and Reroll.dmg\n" +
        "image-type      : read-only disk image\n" +
        "/dev/disk9\tGUID_partition_scheme\t\n/dev/disk9s1\tC12A7328-F81F-11D2-BA4B-00A0C93EC93B\t\n" +
        "/dev/disk9s2\t48465300-0000-11AA-AA11-00306543ECAC\t/Volumes/Rock and Reroll\n" +
        "================================================\n";

    sealed class FakeSteps : Move.IFileSteps
    {
        public readonly HashSet<string> Paths = new();
        public readonly List<string> Log = new();
        public string FailCopy, FailRename, FailTrash;
        public bool Exists(string path) => Paths.Contains(path);
        public bool Copy(string from, string to)
        {
            Log.Add($"copy {to}");
            Paths.Add(to); // a failed ditto can leave a partial copy
            return to != FailCopy;
        }
        public bool Rename(string from, string to)
        {
            Log.Add($"rename {from} -> {to}");
            if (to == FailRename || from == FailRename || !Paths.Contains(from) || Paths.Contains(to)) return false;
            Paths.Remove(from); Paths.Add(to); return true;
        }
        public bool Remove(string path) { Log.Add($"remove {path}"); Paths.Remove(path); return true; }
        public bool Trash(string path)
        {
            Log.Add($"trash {path}");
            if (path == FailTrash) return false;
            Paths.Remove(path); return true;
        }
        public void ClearQuarantine(string path) => Log.Add($"xattr {path}");
    }

    public override void _Ready()
    {
        try
        {
            var mounts = Move.DiskImageMounts(Info);
            Check(mounts.Count == 1 && mounts[0] == "/Volumes/Rock and Reroll", "hdiutil mount points: only the /dev line's last field");
            Check(Move.DiskImageMounts("").Count == 0 && Move.DiskImageMounts(null).Count == 0, "no hdiutil output, no disk images");

            const string app = "Rock and Reroll.app";
            // 1. Disk image: offered, ejected.
            var dmg = Move.Classify($"/Volumes/Rock and Reroll/{app}", null, mounts);
            Check(dmg.Offer && dmg.EjectVolume == "/Volumes/Rock and Reroll", "app on the mounted disk image is offered and ejects it");
            // External drive or network share: not offered, nothing ejected.
            var ssd = Move.Classify($"/Volumes/SSD/Games/{app}", null, mounts);
            Check(!ssd.Offer && ssd.EjectVolume == null, "app on an external drive holding the DMG file is not offered");
            Check(!Move.Classify($"/Volumes/Share/{app}", null, []).Offer, "network share is not offered");
            Check(!Move.Classify($"/Volumes/Rock and Reroll/{app}", null, Move.DiskImageMounts("")).Offer, "hdiutil failure: plain /Volumes path not offered");
            // Mount points match on whole path components.
            Check(Move.MountContaining($"/Volumes/Rock and Reroll/{app}", ["/Volumes/Rock"]) == null, "/Volumes/Rock doesn't hold /Volumes/Rock and Reroll");
            Check(Move.MountContaining("/Volumes/Rock", ["/Volumes/Rock"]) == "/Volumes/Rock", "a mount point holds itself");
            Check(Move.MountContaining($"/Volumes/A/B/{app}", ["/Volumes/A", "/Volumes/A/B/"]) == "/Volumes/A/B", "nested mounts: the deepest wins");
            Check(Move.MountContaining($"/Custom/Mount/{app}", ["/Custom/Mount"]) == "/Custom/Mount", "custom mount point matched exactly");

            // 6. Translocated from the disk image: offered, ejects the original's image, original not trashed.
            var translocated = $"/private/var/folders/xy/T/AppTranslocation/0000-1111/d/{app}";
            var fromDmg = Move.Classify(translocated, $"/Volumes/Rock and Reroll/{app}", mounts);
            Check(fromDmg.Offer && fromDmg.EjectVolume == "/Volumes/Rock and Reroll", "translocated from a DMG ejects the original's image");
            Check(!Move.TrashOriginal($"/Volumes/Rock and Reroll/{app}", translocated, $"/Applications/{app}", fromDmg.EjectVolume),
                  "the original on a read-only DMG is not trashed");
            // Translocated download on an external drive: offered, no eject, original trashed.
            var fromSsd = Move.Classify(translocated, $"/Volumes/SSD/Downloads/{app}", mounts);
            Check(fromSsd.Offer && fromSsd.EjectVolume == null, "translocated download on an external drive: offered, no eject");
            Check(Move.TrashOriginal($"/Volumes/SSD/Downloads/{app}", translocated, $"/Applications/{app}", null), "its download is trashed");
            var unknown = Move.Classify(translocated, null, mounts);
            Check(unknown.Offer && unknown.EjectVolume == null, "translocated, original unknown: offered, no eject");
            Check(!Move.TrashOriginal(null, translocated, $"/Applications/{app}", null), "unknown original: nothing trashed");
            Check(!Move.TrashOriginal($"/Applications/{app}", translocated, $"/Applications/{app}", null), "the new copy is never trashed");
            Check(!Move.Classify($"/Applications/{app}", null, mounts).Offer, "Applications copy is not offered");

            // A second download beside the first gets a number from Finder, which isn't the app's name.
            foreach (var (from, to) in new[]
            {
                ("Rock and Reroll 2.app", app), ("Rock and Reroll 12.app", app), (app, app), ("Katamari.app", "Katamari.app"), ("Katamari2.app", "Katamari2.app"), ("2.app", "2.app"),
            })
                Check(Move.InstalledName($"/Home/Downloads/{from}") == to, $"{from} is installed as {to}: {Move.InstalledName($"/Home/Downloads/{from}")}");
            var numbered = new FakeSteps(); numbered.Paths.Add("/Apps/" + app);
            Check(Move.Install("/Home/Downloads/Rock and Reroll 2.app", "/Apps/" + Move.InstalledName("/Home/Downloads/Rock and Reroll 2.app"), numbered, ".old", out _) == null &&
                  numbered.Paths.SetEquals(["/Apps/" + app]), "and replaces the old one");

            // 3/4. Install sequence.
            const string bundle = "/Volumes/Rock and Reroll/" + app, dest = "/Apps/" + app, staging = dest + ".moving", aside = dest + ".old";
            var fresh = new FakeSteps();
            Check(Move.Install(bundle, dest, fresh, ".old", out _) == null && fresh.Paths.SetEquals([dest]), "fresh install leaves only the copy");
            Check(fresh.Log.Contains($"xattr {staging}"), "quarantine cleared on the copy");

            var replace = new FakeSteps(); replace.Paths.Add(dest);
            Check(Move.Install(bundle, dest, replace, ".old", out _) == null && replace.Paths.SetEquals([dest]), "replacing leaves only the new copy");
            Check(string.Join("|", replace.Log) == $"copy {staging}|xattr {staging}|rename {dest} -> {aside}|rename {staging} -> {dest}|trash {aside}",
                  "old copy renamed aside, new one renamed in, then the old one trashed: " + string.Join("|", replace.Log));

            var copyFails = new FakeSteps { FailCopy = staging }; copyFails.Paths.Add(dest);
            Check(Move.Install(bundle, dest, copyFails, ".old", out _) != null && copyFails.Paths.SetEquals([dest]) &&
                  !copyFails.Log.Exists(l => l.StartsWith("trash") || l.StartsWith("rename")),
                  "failed ditto: staging removed, old copy untouched");

            var leftover = new FakeSteps(); leftover.Paths.Add(staging);
            Check(Move.Install(bundle, dest, leftover, ".old", out _) == null && leftover.Log[0] == $"remove {staging}", "a leftover staging copy is cleared first");

            // Fail only the final rename (staging -> dest); the aside and the put-back work.
            var renameFails = new FailFinalRename(staging, dest); renameFails.Paths.Add(dest);
            Check(Move.Install(bundle, dest, renameFails, ".old", out _) != null && renameFails.Paths.SetEquals([dest]) &&
                  renameFails.Log.Contains($"rename {aside} -> {dest}") && !renameFails.Log.Exists(l => l.StartsWith("trash")),
                  "failed rename in: old copy put back, staging removed, nothing trashed");

            var asideFails = new FakeSteps { FailRename = aside }; asideFails.Paths.Add(dest);
            Check(Move.Install(bundle, dest, asideFails, ".old", out _) != null && asideFails.Paths.SetEquals([dest]), "old copy can't move aside: untouched, staging removed");

            var trashFails = new FakeSteps { FailTrash = aside }; trashFails.Paths.Add(dest);
            Check(Move.Install(bundle, dest, trashFails, ".old", out var left) == null && trashFails.Paths.Contains(dest), "old copy can't be trashed: still a success");
            Check(left == aside, $"and the player hears where it is ({left})");
            var trashed = new FakeSteps(); trashed.Paths.Add(dest);
            Check(Move.Install(bundle, dest, trashed, ".old", out left) == null && left == null, "nothing to say about one that went to the Trash");
            // Another account's copy, which stays in /Applications when this account can only write to its own folder.
            const string own = "/Home/Applications/" + app, all = "/Applications/" + app;
            Check(Move.OldCopy(own, null, path => path == all) == all, "an older copy in /Applications is named when the new one went to ~/Applications");
            Check(Move.OldCopy(own, null, _ => false) == null && Move.OldCopy(all, null, path => path == all, "/Home") == null, "nor is there one without it, or when the new one took its place");
            string mine = $"/Home/Applications/{app}", asks = Move.Question(true, "0.1.0", "0.2.0"), plain = Move.Question(true, null, null);
            var wrong = new List<string>();
            if (Move.OldCopy(all, null, path => path == mine, "/Home") != mine) wrong.Add("an older copy in the player's own Applications folder isn't named when the new one went to /Applications");
            if (Move.OldCopy(mine, null, path => path == mine, "/Home") != null) wrong.Add("the new copy itself is named as an older one");
            if (!asks.Contains("0.2.0") || !asks.Contains("0.1.0") || !asks.Contains("newer")) wrong.Add("the prompt doesn't say that a newer version is installed: " + asks);
            foreach (var installed in new[] { null, "0.1.0", "0.0.9", "0.1", "", "a build" })
                if (Move.Question(true, "0.1.0", installed) != plain) wrong.Add($"the prompt changed for an installed version '{installed}'");
            if (Move.Question(true, "0.9.0", "0.10.0") == plain) wrong.Add("0.10.0 isn't newer than 0.9.0");
            Check(wrong.Count == 0, string.Join("; ", wrong));
            Check(Move.OldCopy(all, aside, _ => true) == aside, "the copy set aside is named");

            // The copy in Applications is open: this one quits after the message, and doesn't promise to go on.
            Check(Move.FailureText("the copy is open", goesOn: true).EndsWith("the copy is open. It will keep running from where it is.") &&
                  Move.FailureText("the copy is open", goesOn: false).EndsWith("the copy is open."), "it says that it keeps running only when it does");

            GD.Print($"move-to-applications-contract: PASS {checks}");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PrintErr(e); GetTree().Quit(1); }
    }

    sealed class FailFinalRename : Move.IFileSteps
    {
        readonly FakeSteps inner = new();
        readonly string from, to;
        public FailFinalRename(string from, string to) { this.from = from; this.to = to; }
        public HashSet<string> Paths => inner.Paths;
        public List<string> Log => inner.Log;
        public bool Exists(string path) => inner.Exists(path);
        public bool Copy(string f, string t) => inner.Copy(f, t);
        public bool Rename(string f, string t) { if (f == from && t == to) { inner.Log.Add($"rename {f} -> {t}"); return false; } return inner.Rename(f, t); }
        public bool Remove(string path) => inner.Remove(path);
        public bool Trash(string path) => inner.Trash(path);
        public void ClearQuarantine(string path) => inner.ClearQuarantine(path);
    }
}
