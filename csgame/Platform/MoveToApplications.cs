using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host.Render;

namespace KatamariReroll.Platform;

/// On macOS, offers once per launch to move the app into Applications when it
/// runs from somewhere it can't stay: a mounted disk image, or a download
/// macOS translocated (opened in place from a zip, so it runs from a random
/// read-only copy). This is the usual LetsMove behaviour, done with Godot's
/// native alert instead of an Objective-C library:
///
/// 1. Ask. "Do Not Move" carries on from where it is (everything the app
///    writes lives in Application Support, so that works too). Only a disk
///    image (`hdiutil info` lists its exact mount point) or a translocated
///    path is offered a move; an app on an external drive or a network share
///    stays where it is without asking.
/// 2. If a copy in Applications is already running, say so and quit: it must
///    be quit before this one can replace it, and only one game runs per user
///    folder (Host/OneGame). When it doesn't have this player's folder
///    (another account of this Mac has it open), carry on from where it is.
/// 3. On a worker thread (a "Moving…" label shows meanwhile), copy the bundle
///    with ditto beside the destination in /Applications, or ~/Applications
///    when /Applications isn't writable. A copy already there is renamed
///    aside, the new one renamed into place, and only then the old one goes
///    to the Trash (put back if the rename fails). A translocated download's
///    original (found with Security's SecTranslocateCreateOriginalPathForURL)
///    goes to the Trash too, so it is a move, not a second copy, unless it is
///    on a disk image.
/// 4. Clear the quarantine flag on the copy (otherwise macOS would
///    translocate it again), then quit; a helper waits for this process to
///    exit, opens the copy and ejects the disk image (for a translocated app,
///    the image its original is on).
///
/// Not done (unlike LetsMove): asking for an admin password when
/// /Applications isn't writable (~/Applications is used instead), and a
/// "Do not ask again" box (the prompt only appears where the app can't stay).
///
/// KATAMARI_NO_MOVE_PROMPT=1 turns it off for harnesses. KATAMARI_MOVE_TEST=
/// FOLDER (tests only, works headless) answers "Move" without the alert,
/// copies into FOLDER instead of Applications, writes FOLDER/relaunched
/// instead of opening the copy, and logs the helper to FOLDER/helper.log.
/// The decisions are pure functions below (Tests/MoveToApplicationsContract).
public static class MoveToApplications
{
    static string TestFolder => System.Environment.GetEnvironmentVariable("KATAMARI_MOVE_TEST") is { Length: > 0 } folder ? folder : null;

    /// True when the prompt took over; `proceed` runs if the player declines
    /// or the move fails.
    public static bool Offer(Node owner, Action proceed)
    {
        var bundle = RunningBundle();
        if (bundle == null) return false;
        var original = IsTranslocated(bundle) || TestFolder != null ? OriginalPath(bundle) : null;
        if (TestFolder != null) GD.Print($"[move] original path: {original ?? "(none)"}");
        var placement = Classify(bundle, original, DiskImageMounts(HdiutilInfo()));
        if (!placement.Offer) return false;
        // Moving an old disk image's app would replace the update: say so.
        string own = ProjectSettings.GetSetting("application/config/version").AsString(), name = InstalledName(bundle);
        string installed = (TestFolder != null ? [TestFolder] : new[] { "/Applications", HomeApplications })
            .Select(folder => InstalledVersion(Path.Combine(folder, name))).FirstOrDefault(version => IsNewer(version, own));
        if (installed != null) GD.Print($"[move] a newer version, {installed}, is installed; this is {own}");
        if (TestFolder != null) { StartMove(bundle, original, placement.EjectVolume, owner, proceed); return true; }
        var error = DisplayServer.DialogShow("Move to Applications folder?",
            Question(placement.EjectVolume != null, own, installed),
            ["Move to Applications Folder", "Do Not Move"],
            Callable.From<int>(choice =>
            {
                if (choice == 0) StartMove(bundle, original, placement.EjectVolume, owner, proceed);
                else proceed();
            }));
        return error == Error.Ok;
    }

    /// The running .app when it might be offered a move, otherwise null.
    static string RunningBundle()
    {
        if (!OS.HasFeature("macos") || OS.HasFeature("editor")) return null;
        if (DisplayServer.GetName() == "headless" && TestFolder == null) return null;
        if (System.Environment.GetEnvironmentVariable("KATAMARI_NO_MOVE_PROMPT") == "1") return null;
        var bundle = Path.GetFullPath(Path.Combine(OS.GetExecutablePath(), "../../.."));
        if (!bundle.EndsWith(".app", StringComparison.Ordinal)) return null;
        // Disk images mount under /Volumes; only then is hdiutil asked.
        return bundle.StartsWith("/Volumes/", StringComparison.Ordinal) || IsTranslocated(bundle) ? bundle : null;
    }

    internal static string HdiutilInfo() =>
        EngineValues.Execute("/usr/bin/hdiutil", ["info"], out var printed) == 0 ? printed : "";

    // --- Decisions (pure) ------------------------------------------------------

    public static bool IsTranslocated(string bundle) => bundle.Contains("/AppTranslocation/", StringComparison.Ordinal);

    /// Mount points of attached disk images in `hdiutil info` output: the last
    /// tab-separated field of its /dev lines.
    public static List<string> DiskImageMounts(string hdiutilInfo)
    {
        var mounts = new List<string>();
        foreach (var line in (hdiutilInfo ?? "").Split('\n'))
        {
            if (!line.StartsWith("/dev/", StringComparison.Ordinal)) continue;
            var fields = line.TrimEnd('\r').Split('\t');
            if (fields.Length >= 3 && fields[^1].StartsWith('/')) mounts.Add(fields[^1]);
        }
        return mounts;
    }

    /// The mount point in `mounts` that holds `path` (the longest, matched on
    /// a whole path component), or null.
    public static string MountContaining(string path, IEnumerable<string> mounts)
    {
        if (path == null) return null;
        string best = null;
        foreach (var mount in mounts)
        {
            var root = mount.TrimEnd('/');
            if (root.Length == 0) continue;
            if ((path == root || path.StartsWith(root + "/", StringComparison.Ordinal)) && (best == null || root.Length > best.Length))
                best = root;
        }
        return best;
    }

    public readonly record struct Placement(bool Offer, string EjectVolume);

    /// Whether to offer a move for `bundle`, and the disk image to eject after
    /// it: the one the bundle is on, or for a translocated bundle the one its
    /// `original` is on.
    public static Placement Classify(string bundle, string original, IReadOnlyList<string> diskImageMounts)
    {
        bool translocated = IsTranslocated(bundle);
        var volume = MountContaining(translocated ? original : bundle, diskImageMounts);
        return new(translocated || volume != null, volume);
    }

    /// Whether the translocated download's original goes to the Trash once
    /// the copy is in place: not when it is on a disk image (read-only, and
    /// ejected instead), the running bundle itself or the new copy.
    public static bool TrashOriginal(string original, string bundle, string destination, string ejectVolume) =>
        original != null && original != bundle && original != destination &&
        (ejectVolume == null || MountContaining(original, [ejectVolume]) == null);

    /// The app's name in Applications: without the number that Finder adds when the name is taken in Downloads
    /// ("Rock and Reroll 2.app"), so that an update takes the old copy's place.
    public static string InstalledName(string bundle) => Regex.Replace(Path.GetFileName(bundle), @"(?<=.) \d+\.app$", ".app");

    /// What the prompt asks. `installed`: the version of the copy that is in Applications already, or null.
    public static string Question(bool diskImage, string own, string installed) =>
        "Rock and Reroll is running from " + (diskImage ? "its disk image" : "a temporary location") +
        (IsNewer(installed, own) ? $". It is version {own}. A newer one, {installed}, is already in your Applications folder. Move this older one there all the same?"
            : ". Move it to your Applications folder? It will open again from there.");

    static bool IsNewer(string installed, string own) => Version.TryParse(installed, out var there) && Version.TryParse(own, out var here) && there > here;

    /// The file steps of a move, so the sequence runs against fakes in tests.
    public interface IFileSteps
    {
        bool Exists(string path);
        bool Copy(string from, string to);     // ditto
        bool Rename(string from, string to);   // same-folder rename; fails if `to` exists
        bool Remove(string path);              // rm -rf
        bool Trash(string path);
        void ClearQuarantine(string path);
    }

    /// Puts a copy of `bundle` at `destination`: ditto to a staging folder
    /// beside it, rename any old copy aside, rename the staging copy in, then
    /// trash the old copy. Every failure leaves `destination` as it was and
    /// removes the staging copy. Null on success, otherwise why it failed.
    /// `left`: the old copy, when it couldn't go to the Trash.
    public static string Install(string bundle, string destination, IFileSteps steps, string asideSuffix, out string left)
    {
        left = null;
        var name = Path.GetFileName(destination);
        var staging = destination + ".moving";
        if (steps.Exists(staging) && !steps.Remove(staging)) return $"couldn't clear {staging}";
        if (!steps.Copy(bundle, staging))
        {
            steps.Remove(staging);
            return $"couldn't copy the app to {Path.GetDirectoryName(destination)}";
        }
        steps.ClearQuarantine(staging);
        string aside = null;
        if (steps.Exists(destination))
        {
            aside = destination + asideSuffix;
            if (!steps.Rename(destination, aside))
            {
                steps.Remove(staging);
                return $"couldn't move the old {name} aside";
            }
        }
        if (!steps.Rename(staging, destination))
        {
            steps.Remove(staging);
            if (aside != null && !steps.Rename(aside, destination)) return $"couldn't finish moving to {destination}; the old copy is at {aside}";
            return $"couldn't finish moving to {destination}";
        }
        if (aside != null && !steps.Trash(aside))
        {
            left = aside;
            GD.PushWarning($"[move] couldn't move the old copy {aside} to the Trash");
        }
        return null;
    }

    /// An older copy that is still there after the move, or null: the one that couldn't go to the Trash (`left`),
    /// or one in the other Applications folder: /Applications when this account can only write to its own, or that one
    /// (`home`: the player's folder) when the new copy went to /Applications.
    public static string OldCopy(string destination, string left, Func<string, bool> exists, string home = null)
    {
        var shared = Path.Combine("/Applications", Path.GetFileName(destination));
        var other = destination != shared ? shared : home == null ? null : Path.Combine(home, "Applications", Path.GetFileName(destination));
        return left ?? (other != null && exists(other) ? other : null);
    }

    // --- Moving ----------------------------------------------------------------

    static void StartMove(string bundle, string original, string volume, Node owner, Action proceed)
    {
        Label label = null;
        if (owner is Control control)
        {
            label = new Label
            {
                Text = "Moving Rock and Reroll to your Applications folder…",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            control.AddChild(label);
            var screen = control.GetViewport().GetVisibleRect();
            label.GlobalPosition = screen.Position;
            label.Size = screen.Size;
        }
        Task.Run(() =>
        {
            string failure, destination = null, old = null;
            try { failure = Move(bundle, original, volume, out destination, out old); }
            catch (Exception e) { failure = e.Message; }
            bool busy = failure != null && destination != null && Running(destination);
            Callable.From(() =>
            {
                label?.QueueFree();
                if (failure != null)
                {
                    bool open = busy && Host.OneGame.OpenElsewhere(0);
                    Failed(failure, goesOn: !open);
                    if (open) owner.GetTree().Quit(1); else proceed();
                    return;
                }
                if (old != null && TestFolder == null)
                    OS.Alert($"The new version is in {Path.GetDirectoryName(destination)}. An older copy is still at {old}. {(old.StartsWith("/Applications/", StringComparison.Ordinal) ? "An administrator of this Mac" : "You")} can move it to the Trash.", "Move to Applications");
                if (!Relaunch(destination, volume, owner)) proceed();
            }).CallDeferred();
        });
    }

    /// Runs on a worker: no alerts or scene changes. Null on success.
    static string Move(string bundle, string original, string volume, out string destination, out string old)
    {
        destination = old = null;
        var name = InstalledName(bundle);
        try { destination = Destination(name); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
        if (Running(destination))
            return $"the copy in {Path.GetDirectoryName(destination)} is open. Quit it, then open this one again to replace it";
        var failure = Install(bundle, destination, new ShellSteps(), $".replaced-{Guid.NewGuid():N}", out var left);
        if (failure != null) return failure;
        GD.Print($"[move] copied {bundle} to {destination}");
        // The download it came from: now a duplicate, so it goes to the Trash.
        if (TrashOriginal(original, bundle, destination, volume) && Directory.Exists(original) && Trash(original))
            GD.Print($"[move] moved the download {original} to the Trash");
        // Asked last: the download can be the copy in the other Applications folder.
        old = OldCopy(destination, left, Directory.Exists, Path.GetDirectoryName(HomeApplications));
        if (old != null) GD.Print($"[move] an older copy is still at {old}");
        return null;
    }

    static string Destination(string name)
    {
        if (TestFolder != null) return Path.Combine(TestFolder, name);
        if (Writable("/Applications")) return Path.Combine("/Applications", name);
        Directory.CreateDirectory(HomeApplications);
        return Path.Combine(HomeApplications, name);
    }

    static string HomeApplications => Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), "Applications");

    /// The version of an installed copy, or null.
    static string InstalledVersion(string app) =>
        EngineValues.Execute("/usr/bin/plutil", ["-extract", "CFBundleShortVersionString", "raw", "-o", "-", Path.Combine(app, "Contents/Info.plist")], out var printed) == 0 ? printed.Trim() : null;

    static bool Writable(string folder)
    {
        var probe = Path.Combine(folder, $".rocknreroll-{Guid.NewGuid():N}");
        try { Directory.CreateDirectory(probe); Directory.Delete(probe); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    sealed class ShellSteps : IFileSteps
    {
        public bool Exists(string path) => Directory.Exists(path) || File.Exists(path);
        public bool Copy(string from, string to) => Run("/usr/bin/ditto", from, to) == 0;
        public bool Rename(string from, string to)
        {
            // A rename, not mv: mv onto an existing folder would nest inside it.
            if (Exists(to)) return false;
            try { Directory.Move(from, to); return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { GD.PushWarning($"[move] {e.Message}"); return false; }
        }
        public bool Remove(string path) => !Exists(path) || Run("/bin/rm", "-rf", path) == 0;
        public bool Trash(string path) => MoveToApplications.Trash(path);
        public void ClearQuarantine(string path) => Run("/usr/bin/xattr", "-dr", "com.apple.quarantine", path);
    }

    /// Quit; a helper waits for this process to exit, opens `app` and ejects
    /// the disk image (only if `hdiutil info` still lists exactly that mount
    /// point). It works from / so its own working directory never keeps the
    /// image busy. False (and an alert) when the helper couldn't start.
    static bool Relaunch(string app, string volume, Node owner)
    {
        const string helper = "cd /; pid=$1; app=$2; vol=$3; marker=$4; " +
            "if [ -n \"$marker\" ]; then exec >>\"${marker%/*}/helper.log\" 2>&1; fi; " +
            "while kill -0 \"$pid\" 2>/dev/null; do sleep 0.2; done; " +
            "if [ -n \"$marker\" ]; then echo \"$app\" > \"$marker\"; else open \"$app\"; fi; " +
            "if [ -n \"$vol\" ] && hdiutil info | VOL=\"$vol\" awk -F '\\t' '/^\\/dev\\// && $NF == ENVIRON[\"VOL\"] { found = 1 } END { exit !found }'; then " +
            "for try in 1 2 3 4 5; do hdiutil detach \"$vol\" && break; sleep 1; done; fi";
        var pid = OS.CreateProcess("/bin/sh", ["-c", helper, "sh", OS.GetProcessId().ToString(), app, volume ?? "",
            TestFolder != null ? Path.Combine(TestFolder, "relaunched") : ""]);
        if (pid <= 0)
        {
            Failed($"couldn't open the copy in {Path.GetDirectoryName(app)}; open it from there yourself");
            return false;
        }
        owner.GetTree().Quit();
        return true;
    }

    /// Whether a process is running from inside `app`.
    static bool Running(string app) =>
        Directory.Exists(app) && Run("/usr/bin/pgrep", "-f", "--", Path.Combine(app, "Contents/MacOS/")) == 0;

    static bool Trash(string path)
    {
        // macOS 15+ has the Finder's own trash (NSFileManager trashItemAtURL)
        // as a command; ~/.Trash is privacy-protected, so prefer it.
        if (File.Exists("/usr/bin/trash")) return Run("/usr/bin/trash", path) == 0;
        var name = Path.GetFileName(path);
        var trash = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), ".Trash",
            $"{Path.GetFileNameWithoutExtension(name)} {DateTime.Now:yyyy-MM-dd HH.mm.ss}{Path.GetExtension(name)}");
        return Run("/bin/mv", path, trash) == 0;
    }

    // --- Translocation -------------------------------------------------------

    const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    const string Security = "/System/Library/Frameworks/Security.framework/Security";

    [DllImport(CoreFoundation)]
    static extern IntPtr CFURLCreateFromFileSystemRepresentation(IntPtr allocator, byte[] buffer, nint length, [MarshalAs(UnmanagedType.U1)] bool isDirectory);
    [DllImport(CoreFoundation)]
    [return: MarshalAs(UnmanagedType.U1)]
    static extern bool CFURLGetFileSystemRepresentation(IntPtr url, [MarshalAs(UnmanagedType.U1)] bool resolveAgainstBase, byte[] buffer, nint length);
    [DllImport(CoreFoundation)]
    static extern void CFRelease(IntPtr value);
    [DllImport(Security)]
    static extern IntPtr SecTranslocateCreateOriginalPathForURL(IntPtr translocatedPath, out IntPtr error);

    /// Where macOS translocated `bundle` from (for an untranslocated path, the
    /// path itself), or null when it can't tell.
    static string OriginalPath(string bundle)
    {
        try
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(bundle);
            var url = CFURLCreateFromFileSystemRepresentation(IntPtr.Zero, bytes, bytes.Length, true);
            if (url == IntPtr.Zero) return null;
            var original = SecTranslocateCreateOriginalPathForURL(url, out var error);
            CFRelease(url);
            if (error != IntPtr.Zero) CFRelease(error);
            if (original == IntPtr.Zero) return null;
            var buffer = new byte[4096];
            var ok = CFURLGetFileSystemRepresentation(original, true, buffer, buffer.Length);
            CFRelease(original);
            if (!ok) return null;
            return Path.TrimEndingDirectorySeparator(System.Text.Encoding.UTF8.GetString(buffer, 0, Array.IndexOf(buffer, (byte)0)));
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            GD.PushWarning($"[move] can't find where macOS translocated the app from: {e.Message}");
            return null;
        }
    }

    static void Failed(string why, bool goesOn = true)
    {
        var text = FailureText(why, goesOn);
        GD.PushWarning($"[move] {text}");
        if (TestFolder == null) OS.Alert(text, "Move to Applications");
    }

    internal static string FailureText(string why, bool goesOn) =>
        $"Rock and Reroll couldn't move itself to Applications: {why}." + (goesOn ? " It will keep running from where it is." : "");

    static int Run(string program, params string[] args) => EngineValues.Execute(program, args, out _);
}
