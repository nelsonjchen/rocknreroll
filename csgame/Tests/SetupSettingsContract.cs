using System;
using System.IO;
using System.Linq;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Setup;
using GS = KatamariReroll.Platform.GameSettings;

namespace KatamariReroll.Tests;

/// The in-game Settings overlay against a scratch settings.json (headless):
/// - Removing the US disc changes only the three US switches,
///   saves the disc choice, and the disc stays removed when Settings reopens
///   even though US extras were imported.
/// - The Saves tab's picker is the next launch's slot, and the
///   slot autosave writes this session is shown separately: "Off" while Autosave is.
/// - Windows setup: Steam's libraryfolders.vdf (both forms) gives each library;
///   a folder shows shortened only against a set home, and with HOME unset
///   (Windows) the "Found your copy" page still renders with its buttons.
public partial class SetupSettingsContract : Node
{
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); GD.Print("  ok " + label); }

    static T Find<T>(Node root, Func<T, bool> match) where T : Node
    {
        foreach (var child in root.GetChildren())
        {
            if (child is T t && match(t)) return t;
            if (Find(child, match) is { } found) return found;
        }
        return null;
    }

    public override async void _Ready()
    {
        var previousImport = System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT");
        try
        {
            var user = Path.Combine(Path.GetTempPath(), "rocknreroll-settings-contract-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(user);
            UnityEngine.Application.UserRoot = user;
            var imports = Path.Combine(user, "imports");
            var movies = Path.Combine(imports, "us", "movies");
            Directory.CreateDirectory(movies);
            File.WriteAllText(Path.Combine(movies, "02.ogv"), "cache fixture");
            System.Environment.SetEnvironmentVariable("KATAMARI_IMPORT", Path.Combine(imports, "cs"));
            float Wide(string text) => SetupScreen.Monospace.GetStringSize(text, fontSize: 40).X;
            Check(Wide("iiii") == Wide("WWWW"), $"the license notices' font has letters of one width on this system ({Wide("iiii")}, {Wide("WWWW")})");
            // A profile with the US disc and extras on, and two unrelated switches off.
            GS.Set("preset", "chef");
            GS.Set("autosave", false);
            GS.Set("smoothMotion", false);
            GS.Set("usDisc", true);
            foreach (var key in new[] { "usDub", "usVoices", "usSigns" }) GS.Set(key, true);
            var tree = GetTree();
            // The root is still adding this scene during _Ready.
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);

            SettingsOverlay.Open("US disc extras");
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            var remove = Find<Button>(tree.Root, b => b.Text == "Remove");
            Check(remove != null, "the saved disc shows with a Remove button");
            remove.EmitSignal(BaseButton.SignalName.Pressed);
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            Check(!GS.Get("usDisc", true), "removing saves the disc as removed");
            Check(!GS.Get("usDub", true) && !GS.Get("usVoices", true) && !GS.Get("usSigns", true), "the three US switches turn off");
            Check(!GS.Get("autosave", true), "Autosave keeps its saved value (off)");
            Check(!GS.Get("smoothMotion", true), "Smooth motion keeps its saved value (off)");
            Check(GS.Preset == "chef", "the preset is unchanged");
            SettingsOverlay.Close();
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);

            SettingsOverlay.Open("US disc extras");
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            Check(Find<Button>(tree.Root, b => b.Text == "Remove") == null, "reopened: the disc stays removed");
            Check(Find<RichTextLabel>(tree.Root, l => l.Text == "No US PS2 disc") != null, "reopened: 'No US PS2 disc' shows");
            SettingsOverlay.Close();
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);

            SettingsOverlay.Open("Saves");
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            Check(Find<RichTextLabel>(tree.Root, l => l.Text == "Slot to continue on next launch") != null, "the picker is labelled as the next launch's slot");
            Check(Find<RichTextLabel>(tree.Root, l => l.Text == "Active save slot") == null, "no 'Active save slot' label");
            Check(Find<RichTextLabel>(tree.Root, l => l.Text == "Autosaving to") != null, "the session's autosave slot is shown");
            await AutosavingTo(tree);

            foreach (var tab in new[] { "Play", "Controls", "Presentation", "US disc extras", "Saves", "Advanced", "About" }) await OpensAtTheTop(tree, tab);
            foreach (var tab in new[] { "Play", "Presentation" }) await NotesInView(tree, tab);
            await HdRumble(tree);
            await ClicksAtTheEdge(tree);
            await ReadsWithoutMouse(tree, "Play");
            await HeldReturn(tree);
            await LicensesInView(tree);
            await LicensesOnAPad(tree);
            await WheelOverSlider(tree);
            await SlotToContinue(tree);
            await FollowsWindow(tree);
            await FollowsDevice(tree);
            await FileChooser(tree);

            LibraryFolders();
            Shortening();
            await FoundWithoutHome(tree, user);

            Directory.Delete(user, true);
            GD.Print($"setup-settings-contract: PASS {checks}");
            tree.Quit();
        }
        catch (Exception e) { GD.PrintErr(e); GetTree().Quit(1); }
        finally { System.Environment.SetEnvironmentVariable("KATAMARI_IMPORT", previousImport); }
    }

    /// "Autosaving to" says Off while Autosave is, and follows its switch on the open page.
    async System.Threading.Tasks.Task AutosavingTo(SceneTree tree)
    {
        string Shown() => ((Label)Find<RichTextLabel>(tree.Root, l => l.Text == "Autosaving to").GetParent().GetChildren().Last()).Text;
        var autosave = Find<CheckButton>(tree.Root, _ => true);
        Check(!autosave.ButtonPressed && Shown() == "Off", $"with Autosave off, nothing is autosaved ({Shown()})");
        autosave.ButtonPressed = true;
        Check(Shown() == "No slot yet", $"switched on, a fresh session has no autosave slot yet ({Shown()})");
        autosave.ButtonPressed = false;
        SettingsOverlay.Close();
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);

        // Slot 1 was continued.
        var played = typeof(SaveFlow).GetField("playedSlot", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        played.SetValue(null, 0);
        SettingsOverlay.Open("Saves");
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        autosave = Find<CheckButton>(tree.Root, _ => true);
        Check(Shown() == "Off", $"nor is a game that was continued ({Shown()})");
        autosave.ButtonPressed = true;
        Check(Shown() == "Slot 1", $"switched on, it goes to that game's slot ({Shown()})");
        autosave.ButtonPressed = false;
        Check(Shown() == "Off", $"and off again, nowhere ({Shown()})");
        played.SetValue(null, -1);
        SettingsOverlay.Close();
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }

    /// DualSense HD rumble has no switch (it goes with REROLL's Vibration), and one a test build saved is nothing.
    async System.Threading.Tasks.Task HdRumble(SceneTree tree)
    {
        async System.Threading.Tasks.Task Open(string tab)
        {
            SettingsOverlay.Close();
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            SettingsOverlay.Open(tab);
            for (int i = 0; i < 3; i++) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }
        string Picked() => Find<Button>(tree.Root, b => Text(b).Contains("›")) is { } b ? Text(b) : "";
        static string Text(Node node) => (node is Button b ? b.Text : node is Label l ? l.Text : "") + string.Concat(node.GetChildren().Select(Text));
        await Open("Controls");
        Check(Find<RichTextLabel>(tree.Root, l => l.GetParsedText().Contains("HD rumble", StringComparison.OrdinalIgnoreCase)) == null, "no row for DualSense HD rumble");
        foreach (var key in new[] { "autosave", "smoothMotion", "usDub", "usVoices", "usSigns" }) GS.Set(key, true);
        foreach (bool left in new[] { false, true })
        {
            GS.Set("hdRumble", left); await Open("Play");
            Check(Picked().Contains("Chef's choice"), $"hdRumble {left} left in settings.json is still Chef's choice ({Picked()})");
        }
        Find<Button>(tree.Root, b => Text(b).Contains("›")).GrabFocus();
        foreach (bool down in new[] { true, false }) Input.ParseInputEvent(new InputEventAction { Action = "ui_right", Pressed = down });
        for (int i = 0; i < 3; i++) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        Check(GS.Preset == "original" && Picked().Contains("Original REROLL"), $"and Original REROLL with that one picked ({Picked()})");
        SettingsOverlay.Close();
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }

    /// The arrow keys (or a pad) reach both ends of a page longer than the panel, with text below the last control.
    async System.Threading.Tasks.Task OpensAtTheTop(SceneTree tree, string tab)
    {
        SettingsOverlay.Open(tab);
        for (int i = 0; i < 4; i++) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        var scroll = Find<ScrollContainer>(tree.Root, _ => true);
        var focus = tree.Root.GuiGetFocusOwner();
        Check(scroll.ScrollVertical == 0 && (focus == null || !scroll.IsAncestorOf(focus) || scroll.GetGlobalRect().Encloses(focus.GetGlobalRect())),
            $"{tab} opens at its top with the focus in view (scrolled {scroll.ScrollVertical}, focus {focus?.GetGlobalRect()} in {scroll.GetGlobalRect()})");
        SettingsOverlay.Close();
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }

    async System.Threading.Tasks.Task ReadsWithoutMouse(SceneTree tree, string tab)
    {
        SettingsOverlay.Open(tab);
        for (int i = 0; i < 4; i++) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        var scroll = Find<ScrollContainer>(tree.Root, _ => true);
        var bar = scroll.GetVScrollBar();
        double end = bar.MaxValue - bar.Page;
        async System.Threading.Tasks.Task Press(Key key, int times)
        {
            for (int i = 0; i < times; i++)
            {
                Input.ParseInputEvent(new InputEventKey { Keycode = key, Pressed = true });
                Input.ParseInputEvent(new InputEventKey { Keycode = key, Pressed = false });
                await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            }
        }
        Find<Button>(scroll, b => b.FocusMode == Control.FocusModeEnum.All && !b.Disabled).GrabFocus();
        await Press(Key.Down, 40);
        Check(end > 0 && bar.Value >= end - 1, $"{tab}: Down reaches the end of the page ({bar.Value} of {end})");
        await Press(Key.Up, 40);
        Check(bar.Value <= 1, $"{tab}: Up reaches the top again ({bar.Value})");
        SettingsOverlay.Close();
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }

    /// Going down a page, and back up, the selected row and all of the note under it are on screen.
    async System.Threading.Tasks.Task NotesInView(SceneTree tree, string tab)
    {
        SettingsOverlay.Open(tab);
        for (int i = 0; i < 4; i++) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        var scroll = Find<ScrollContainer>(tree.Root, _ => true);
        var content = scroll.GetChild<Control>(0);
        Find<Control>(scroll, c => c.FocusMode == Control.FocusModeEnum.All).GrabFocus();
        int notes = 0;
        var cut = new System.Collections.Generic.List<string>();
        foreach (var key in new[] { Key.Down, Key.Up })
        {
            Control before = null;
            while (tree.Root.GuiGetFocusOwner() is { } owner && owner != before && content.IsAncestorOf(owner))
            {
                Node row = owner;
                while (row.GetParent() != content) row = row.GetParent();
                var page = scroll.GetGlobalRect().Grow(0.5f);
                var shown = new System.Collections.Generic.List<Control> { (Control)row };
                if (row.GetIndex() + 1 < content.GetChildCount() && content.GetChild(row.GetIndex() + 1) is Label note) { shown.Add(note); notes++; }
                foreach (var part in shown)
                    if (!page.Encloses(part.GetGlobalRect())) cut.Add($"{key} {(part as Label ?? (Node)Find<RichTextLabel>(part, _ => true))?.Get("text")} {part.GetGlobalRect()} in {page}");
                before = owner;
                Input.ParseInputEvent(new InputEventKey { Keycode = key, Pressed = true });
                Input.ParseInputEvent(new InputEventKey { Keycode = key, Pressed = false });
                for (int i = 0; i < 3; i++) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            }
        }
        Check(notes > 0 && cut.Count == 0, $"{tab}: the selected row and its note are all in view ({notes} notes; cut off: {string.Join("; ", cut)})");
        SettingsOverlay.Close();
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }

    /// A click on a switch at the foot of the page, its note out of view, still changes it: the page stays still under the pointer.
    async System.Threading.Tasks.Task ClicksAtTheEdge(SceneTree tree)
    {
        SettingsOverlay.Open("Play");
        for (int i = 0; i < 4; i++) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        var scroll = Find<ScrollContainer>(tree.Root, _ => true);
        var content = scroll.GetChild<Control>(0);
        Control row = null;
        foreach (var child in content.GetChildren())
            if (child is Control c && Find<RichTextLabel>(c, l => l.Text == "Sound") != null) row = c;
        scroll.ScrollVertical = (int)Math.Ceiling(row.Position.Y + row.Size.Y - scroll.Size.Y);
        for (int i = 0; i < 3; i++) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        var toggle = Find<Control>(row, c => c.FocusMode == Control.FocusModeEnum.All);
        var at = tree.Root.GetFinalTransform() * toggle.GetGlobalTransformWithCanvas() * (toggle.Size / 2);
        bool was = AudioOutput.Enabled;
        int before = scroll.ScrollVertical;
        async System.Threading.Tasks.Task Send(InputEvent input)
        {
            Input.ParseInputEvent(input);
            for (int i = 0; i < 3; i++) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }
        await Send(new InputEventMouseMotion { Position = at, GlobalPosition = at });
        await Send(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, ButtonMask = MouseButtonMask.Left, Position = at, GlobalPosition = at });
        int held = scroll.ScrollVertical;
        await Send(new InputEventMouseMotion { Position = at + Vector2.Right, GlobalPosition = at + Vector2.Right, Relative = Vector2.Right, ButtonMask = MouseButtonMask.Left });
        await Send(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = at + Vector2.Right, GlobalPosition = at + Vector2.Right });
        Check(AudioOutput.Enabled != was && held == before, $"a click at the foot of the page changes the switch under it ({was} to {AudioOutput.Enabled}, page at {before}, {held} while held, pointer {at}, focus {toggle.HasFocus()})");
        SettingsOverlay.Close();
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }

    /// The wheel scrolls the page, also with a volume under the pointer. The volumes come from the game: stand-ins here.
    async System.Threading.Tasks.Task WheelOverSlider(SceneTree tree)
    {
        float[] volumes = { 0.5f, 0.5f };
        var panel = new Control { Size = new Vector2(680, 470), ClipContents = true };
        tree.Root.AddChild(panel);
        var page = new SetupScreen(panel) { OverGame = true };
        page.Start(Array.Empty<string>(), standalone: false);
        page.GameVolumes = () => new[] { 0, 1 }.Select(i => new SetupScreen.GameLevel { Label = $"Volume {i}", Step = 1 / 33f, Get = () => volumes[i], Set = value => volumes[i] = value }).ToArray();
        page.ShowSettings("Play");
        for (int i = 0; i < 4; i++) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        var scroll = Find<ScrollContainer>(panel, _ => true);
        var slider = Find<HSlider>(panel, _ => true);
        // Not at the foot of the page, so that a notch can still scroll it.
        scroll.ScrollVertical = Math.Max(0, (int)(slider.GetGlobalRect().End.Y - scroll.GetGlobalRect().End.Y) + 4);
        for (int i = 0; i < 3; i++) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        async System.Threading.Tasks.Task Click(MouseButton button, Vector2 at)
        {
            foreach (bool down in new[] { true, false })
                Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = button, Pressed = down, Factor = 1, Position = at, GlobalPosition = at });
            for (int i = 0; i < 3; i++) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }
        Vector2 At(float share) => tree.Root.GetFinalTransform() * slider.GetGlobalTransformWithCanvas() * (slider.Size * new Vector2(share, 0.5f));
        foreach (var (wheel, way) in new[] { (MouseButton.WheelDown, "down"), (MouseButton.WheelUp, "up") })
        {
            var at = At(0.5f);
            Check(scroll.GetGlobalRect().HasPoint(slider.GetGlobalRect().GetCenter()), $"the volume is in view, under the pointer ({at})");
            int before = scroll.ScrollVertical;
            await Click(wheel, at);
            Check(volumes[0] == 0.5f && volumes[1] == 0.5f, $"the wheel {way} over a volume leaves it ({volumes[0]})");
            Check(way == "down" ? scroll.ScrollVertical > before : scroll.ScrollVertical < before, $"and scrolls the page ({before} to {scroll.ScrollVertical})");
        }
        await Click(MouseButton.Left, At(0.9f));
        Check(volumes[0] > 0.8f, $"a click still sets it ({volumes[0]})");
        panel.QueueFree();
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }

    /// The Saves page names what the title will do. With no slot used yet that is the newest save, without a countdown (SaveFlow.TitleSlot).
    async System.Threading.Tasks.Task SlotToContinue(SceneTree tree)
    {
        static string Text(Node node) => (node is Label l ? l.Text : "") + string.Concat(node.GetChildren().Select(Text));
        Button Picker() => Find<Button>(tree.Root, b => Text(b).Contains('\u203a'));
        async System.Threading.Tasks.Task<string> Shown(int? slot)
        {
            if (slot is { } set) GS.Set("lastSlot", set);
            SettingsOverlay.Open("Saves");
            for (int i = 0; i < 3; i++) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            return Text(Picker()).Trim('\u2039', '\u203a');
        }
        async System.Threading.Tasks.Task Step(Key key)
        {
            Picker().GrabFocus();
            foreach (bool down in new[] { true, false }) Input.ParseInputEvent(new InputEventKey { Keycode = key, Pressed = down });
            for (int i = 0; i < 3; i++) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }
        int Saved() => GS.GetInt("lastSlot", -1);
        async System.Threading.Tasks.Task Close() { SettingsOverlay.Close(); await ToSignal(tree, SceneTree.SignalName.ProcessFrame); }

        Check(!GS.Has("lastSlot"), "no slot was used yet");
        var shown = await Shown(null);
        Check(shown == "Newest save", $"the picker says so ({shown})");
        await Close();
        Check(!GS.Has("lastSlot"), "looking changes nothing");
        await Shown(null);
        await Step(Key.Right);
        Check(Saved() == 0, $"slot 1 is one step away ({Saved()})");
        await Step(Key.Left);
        Check(Saved() == -1, $"and so is the way back ({Saved()})");
        await Step(Key.Left);
        Check(Saved() == 2, $"slot 3 is the other way round ({Saved()})");
        await Close();
        for (int slot = 0; slot < 3; slot++)
        {
            shown = await Shown(slot);
            Check(shown == $"Slot {slot + 1}", $"slot {slot + 1}, played last, shows as itself ({shown})");
            await Close();
        }

        // The player's pick is for the next launch: loading another slot in this one, or saving to it, doesn't change it.
        var (work, game) = (SingletonMonoBehaviour<GlobalWork>.Instance, new SaveManager2.SaveData());
        game.Init();
        (work.siMission, work.siGame, work.isVibration, work.moveType, work.saveYMD, work.saveTime) = (game.siMission, game.siGame, game.isVibration, game.s32MoveType, game.saveYMD, game.saveTime);
        foreach (var (key, start, picked) in new[] { (Key.Left, 0, -1), (Key.Right, 1, 2) })
        {
            await Shown(start);
            await Step(key);
            await Close();
            SaveFlow.Saved(SaveManager2.Slot.ONE);
            Check(SaveFlow.CurrentSlot == 0 && Saved() == picked, $"slot {picked + 1} picked, then slot 1 is played: the next launch goes by the pick ({Saved()})");
        }

        // Without Autoload no slot is continued: "Off", as "Autosaving to" says, and nothing to change.
        bool autoload = GS.Autoload;
        CheckButton Switch() => (CheckButton)Find<RichTextLabel>(tree.Root, l => l.Text == "Autoload your last game at start").GetParent().GetChildren().Last();
        GS.Set("autoload", false);
        shown = await Shown(1);
        Check(shown == "Off" && Picker().Disabled, $"with Autoload off, no slot is continued ({shown})");
        await Step(Key.Right);
        Check(Saved() == 1, $"and a press there changes nothing ({Saved()})");
        Switch().ButtonPressed = true;
        shown = Text(Picker()).Trim('\u2039', '\u203a');
        Check(shown == "Slot 2" && !Picker().Disabled, $"switched on, the slot shows again ({shown})");
        await Step(Key.Right);
        Check(Saved() == 2, $"and can be changed ({Saved()})");
        Switch().ButtonPressed = false;
        shown = Text(Picker()).Trim('\u2039', '\u203a');
        Check(shown == "Off" && Picker().Disabled && Saved() == 2, $"and off again, with the choice kept ({shown})");
        await Close();
        GS.Set("autoload", autoload);
    }

    /// The panel opens with a choice focused, so the Return press that opened it, still held, must not change it.
    async System.Threading.Tasks.Task HeldReturn(SceneTree tree)
    {
        SettingsOverlay.Open("Play");
        for (int i = 0; i < 4; i++) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        // The first choice is the whole-game preset; a step rebuilds the page around it.
        string Shown() => string.Join(" ", tree.Root.GuiGetFocusOwner()?.FindChildren("*", "Label", true, false).Select(l => ((Label)l).Text) ?? Array.Empty<string>());
        Find<Button>(Find<ScrollContainer>(tree.Root, _ => true), b => b.FocusMode == Control.FocusModeEnum.All && !b.Disabled && Find<Label>(b, l => l.Text == "\u203a") != null).GrabFocus();
        async System.Threading.Tasks.Task<string> Send(Key key, bool echo)
        {
            Input.ParseInputEvent(new InputEventKey { Keycode = key, Pressed = true, Echo = echo });
            for (int i = 0; i < 4; i++) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            return Shown();
        }
        var opened = Shown();
        Check(await Send(Key.Enter, echo: true) == opened, "a held Return leaves the choice alone");
        var pressed = await Send(Key.Enter, echo: false);
        Check(pressed != opened, "a fresh Return steps it");
        var right = await Send(Key.Right, echo: false);
        Check(right != pressed && await Send(Key.Right, echo: true) != right, "a held Right keeps stepping");
        foreach (var key in new[] { Key.Enter, Key.Right }) Input.ParseInputEvent(new InputEventKey { Keycode = key, Pressed = false });
        SettingsOverlay.Close();
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }

    /// Each "Licenses…" opens its text where the player can read it, by its own button.
    async System.Threading.Tasks.Task LicensesInView(SceneTree tree)
    {
        async System.Threading.Tasks.Task<Button> Press(int which, string text)
        {
            var row = Find<RichTextLabel>(tree.Root, l => l.Text.StartsWith(which == 0 ? "Made with Godot" : ".NET, Cleanroll")).GetParent();
            var button = Find<Button>(row, b => b.Text == text);
            button.GrabFocus();
            button.EmitSignal(BaseButton.SignalName.Pressed);
            for (int i = 0; i < 4; i++) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            return tree.Root.GuiGetFocusOwner() as Button;
        }
        SettingsOverlay.Open("About");
        for (int i = 0; i < 2; i++) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        foreach (int which in new[] { 0, 1, 0 })
        {
            var focused = await Press(which, "Licenses…");
            var box = Find<TextEdit>(tree.Root, _ => true);
            Node page = box;
            while (page is not ScrollContainer) page = page.GetParent();
            var (view, text) = (((Control)page).GetGlobalRect(), box.GetGlobalRect());
            Check(view.Encloses(text) && text.Size.Y > view.Size.Y / 2, $"licenses {which}: the text opens in view, tall enough to read ({text} in {view})");
            Check(focused?.Text == "Hide" && view.Encloses(focused.GetGlobalRect()), $"licenses {which}: its button, now Hide, keeps the focus in view ({focused?.Text})");
        }
        var closed = await Press(0, "Hide");
        Check(closed?.Text == "Licenses…" && Find<TextEdit>(tree.Root, _ => true) == null, "and Hide closes it");
        SettingsOverlay.Close();
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }

    /// The license box scrolls with the d-pad, then lets the focus go on.
    async System.Threading.Tasks.Task LicensesOnAPad(SceneTree tree)
    {
        SettingsOverlay.Open("About");
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        Find<Button>(tree.Root, b => b.Text == "Licenses…").EmitSignal(BaseButton.SignalName.Pressed);
        for (int i = 0; i < 4; i++) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        var box = Find<TextEdit>(tree.Root, _ => true);
        async System.Threading.Tasks.Task Press(JoyButton button)
        {
            foreach (bool down in new[] { true, false }) Input.ParseInputEvent(new InputEventJoypadButton { ButtonIndex = button, Pressed = down });
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }
        box.GrabFocus();
        for (int i = 0; i < 5; i++) await Press(JoyButton.DpadDown);
        Check(box.HasFocus() && box.ScrollVertical >= 19, $"a pad scrolls the licenses (line {box.ScrollVertical} after five presses)");
        double low = box.ScrollVertical;
        await Press(JoyButton.DpadUp);
        Check(box.HasFocus() && box.ScrollVertical < low && box.ScrollVertical > 0, $"and back up (line {box.ScrollVertical})");
        for (int i = 0; i < 6; i++) await Press(JoyButton.DpadUp);
        Check(!box.HasFocus(), "and leaves them at the top");
        foreach (int which in new[] { 0, 1 })
        {
            if (which == 1)
            {
                Find<Button>(tree.Root, b => b.Text == "Licenses…").EmitSignal(BaseButton.SignalName.Pressed);
                for (int i = 0; i < 4; i++) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                box = Find<TextEdit>(tree.Root, _ => true);
            }
            Node page = box;
            while (page is not ScrollContainer) page = page.GetParent();
            var scroll = (ScrollContainer)page;
            box.GrabFocus();
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            box.ScrollVertical = box.GetLineCount();
            box.ScrollVertical -= 6;
            double line = box.ScrollVertical;
            int at = scroll.ScrollVertical;
            for (int i = 0; i < 4; i++) await Press(JoyButton.DpadDown);
            Check(box.ScrollVertical > line && (!box.HasFocus() || scroll.ScrollVertical > at), $"licenses {which}: a pad goes past their end (line {line} to {box.ScrollVertical}, page {at} to {scroll.ScrollVertical}, in the box: {box.HasFocus()})");

            // A keyboard's arrows move the caret; at the first line Up leads out again.
            box.SetCaretLine(1);
            box.GrabFocus();
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            async System.Threading.Tasks.Task Key(Godot.Key key)
            {
                foreach (bool down in new[] { true, false }) Input.ParseInputEvent(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = down });
                await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            }
            await Key(Godot.Key.Up);
            Check(box.HasFocus() && box.GetCaretLine() == 0, $"licenses {which}: the Up key moves the caret (line {box.GetCaretLine()})");
            await Key(Godot.Key.Up);
            Check((tree.Root.GuiGetFocusOwner() as Button)?.Text == "Hide", $"licenses {which}: and from the first line it goes back to the button ({tree.Root.GuiGetFocusOwner()})");
            if (which == 1) continue; // nothing to go to below it
            box.SetCaretLine(box.GetLineCount() - 1);
            box.GrabFocus();
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            await Key(Godot.Key.Down);
            Check((tree.Root.GuiGetFocusOwner() as Button)?.Text == "Licenses…", $"and from the last line Down goes on to the next row ({tree.Root.GuiGetFocusOwner()})");
        }
        // Pressed twice, another tab, and closed before the page has scrolled to the text.
        Find<Button>(tree.Root, b => b.Text == "Hide").EmitSignal(BaseButton.SignalName.Pressed);
        Find<Button>(tree.Root, b => b.Text == "Licenses…" && !b.IsQueuedForDeletion()).EmitSignal(BaseButton.SignalName.Pressed);
        var screen = (SetupScreen)typeof(SettingsOverlay).GetField("screen", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).GetValue(null);
        screen.CycleTab(1);
        screen.CycleTab(-1);
        Find<Button>(tree.Root, b => b.Text == "Licenses…" && !b.IsQueuedForDeletion()).EmitSignal(BaseButton.SignalName.Pressed);
        SettingsOverlay.Close();
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }

    /// The keyboard and a pad that stays connected trade places under the open panel, where REROLL's own
    /// input is paused: the pictures follow the last one pressed, and Circle confirms from its first press.
    async System.Threading.Tasks.Task FollowsDevice(SceneTree tree)
    {
        const System.Reflection.BindingFlags inside = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var touch = new Rewired.TouchGamepad();
        var joystick = Rewired.ReInput.ConnectTestJoystick(touch, "PS4 Controller", "030000004c050000cc09000000000000");
        var input = SingletonMonoBehaviour<MyGame.InputController>.Instance;
        var pads = (MyGame.InputPadBase[])typeof(MyGame.InputController).GetField("gamePad", inside).GetValue(input);
        var (padBefore, pad) = (pads[0], new UnityEngine.GameObject("pad").AddComponent<MyGame.InputPadRewired>());
        void Set(string field, object value) => typeof(MyGame.InputPadRewired).GetField(field, inside).SetValue(pad, value);
        var player = Rewired.ReInput.players.GetPlayer("Player0");
        async System.Threading.Tasks.Task<MyGame.InputStatus.IconType> Key(Key key, bool command = false)
        {
            foreach (bool down in new[] { true, false }) Input.ParseInputEvent(new InputEventKey { Keycode = key, Pressed = down, MetaPressed = command });
            for (int i = 0; i < 2; i++) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            return pad.IconType;
        }
        async System.Threading.Tasks.Task<MyGame.InputStatus.IconType> Pad(Action push)
        {
            push();
            for (int i = 0; i < 2; i++) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            touch.ReleaseAll();
            return pad.IconType;
        }
        try
        {
            Set("player", player);
            Set("isKeyboardActive", true);
            player.controllers.AddController(joystick, true);
            GS.Set("psConfirm", "circle");
            SettingsOverlay.InstallShortcut(tree.Root);
            pads[0] = null;
            SettingsOverlay.Open("Play");
            // No game data here, so no pictures: the footer keeps its keycaps.
            ((SetupScreen)typeof(SettingsOverlay).GetField("screen", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).GetValue(null)).PromptIcon = null;
            pads[0] = pad;
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            Check(pad.IconType == MyGame.InputStatus.IconType.Keybord, "opened with the keyboard in use, the pictures are keys");
            Check(InputMap.ActionGetEvents("ui_accept").OfType<InputEventJoypadButton>().Single().ButtonIndex == JoyButton.B, "a PlayStation pad's Circle confirms from its first press");
            int state = SettingsControls.PromptState();
            Check(await Pad(() => touch.SetButton(JoyButton.DpadDown, true)) == MyGame.InputStatus.IconType.PS4, "a pad button shows the pad's");
            Check(SettingsControls.PromptState() != state, "and the footer learns of it");
            Check(await Key(Godot.Key.Down, command: true) == MyGame.InputStatus.IconType.PS4 && await Key(Godot.Key.F5) == MyGame.InputStatus.IconType.PS4, "a shortcut or a key the panel doesn't use leaves them");
            Check(await Key(Godot.Key.Down) == MyGame.InputStatus.IconType.Keybord, "an arrow key shows keys again");
            Check(await Pad(() => touch.SetAxis(JoyAxis.LeftY, .2f)) == MyGame.InputStatus.IconType.Keybord, "a stick at rest leaves them");
            Check(await Pad(() => touch.SetAxis(JoyAxis.LeftY, 1)) == MyGame.InputStatus.IconType.PS4, "a pushed stick shows the pad's");
            SettingsOverlay.Close();
        }
        finally
        {
            pads[0] = padBefore;
            GS.Set("psConfirm", "auto");
            Rewired.ReInput.DisconnectTestJoystick(joystick);
            UnityEngine.Object.Destroy(pad.gameObject);
        }
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }

    /// The panel stays whole and centred when the window changes shape while it is open.
    async System.Threading.Tasks.Task FollowsWindow(SceneTree tree)
    {
        var (size, scale, mode, aspect) = (tree.Root.Size, tree.Root.ContentScaleSize, tree.Root.ContentScaleMode, tree.Root.ContentScaleAspect);
        tree.Root.ContentScaleMode = Window.ContentScaleModeEnum.CanvasItems;
        tree.Root.ContentScaleAspect = Window.ContentScaleAspectEnum.Expand;
        tree.Root.ContentScaleSize = new Vector2I(1280, 720);
        tree.Root.Size = new Vector2I(2520, 1080);
        SettingsOverlay.Open("Play");
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        tree.Root.Size = new Vector2I(1440, 1080);
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        var visible = tree.Root.GetVisibleRect();
        var panel = tree.Root.GetNode<CanvasLayer>("RockAndRerollSettings").GetChild<Control>(1).GetGlobalRect();
        Check(visible.Encloses(panel) && panel.GetCenter().DistanceTo(visible.GetCenter()) < 1, $"the panel follows the window's shape ({panel} in {visible.Size})");
        SettingsOverlay.Close();
        (tree.Root.ContentScaleMode, tree.Root.ContentScaleAspect, tree.Root.ContentScaleSize, tree.Root.Size) = (mode, aspect, scale, size);
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }

    void LibraryFolders()
    {
        const string current = """
            "libraryfolders"
            {
            	"0"
            	{
            		"path"		"C:\\Program Files (x86)\\Steam"
            		"label"		""
            		"contentid"		"1234"
            		"apps"
            		{
            			"228980"		"171556522"
            		}
            	}
            	"1"
            	{
            		"path"		"D:\\SteamLibrary"
            		"apps"
            		{
            			"848350"		"2386591580"
            		}
            	}
            }
            """;
        var libraries = RerollSearch.ParseLibraryFolders(current.Replace("\n", "\r\n"));
        Check(libraries.SequenceEqual(new[] { @"C:\Program Files (x86)\Steam", @"D:\SteamLibrary" }), "vdf: each library's path, unescaped (" + string.Join(" | ", libraries) + ")");
        const string old = """
            "LibraryFolders"
            {
            	"TimeNextStatsReport"		"1580000000"
            	"ContentStatsID"		"-123"
            	"1"		"E:\\Games\\Steam"
            }
            """;
        libraries = RerollSearch.ParseLibraryFolders(old);
        Check(libraries.SequenceEqual(new[] { @"E:\Games\Steam" }), "vdf (old form): numbered keys only (" + string.Join(" | ", libraries) + ")");
        Check(RerollSearch.ParseLibraryFolders("").Count == 0 && RerollSearch.ParseLibraryFolders("\"libraryfolders\" {").Count == 0, "vdf: empty or cut-off text gives no libraries");
        Check(RerollSearch.ParseInstallDir("\"AppState\" { \"installdir\" \"REROLL Copy\" }") == "REROLL Copy", "appmanifest: installdir is read");
        var manifests = new System.Collections.Generic.Dictionary<string, string> { ["library-a"] = null, ["library-b"] = "\"installdir\" \"REROLL Copy\"" };
        var candidates = RerollSearch.WindowsCandidates(new[] { "library-a", "library-b" }, library => manifests[library]);
        Check(candidates.Contains(Path.Combine("library-a", "steamapps", "common", RerollSearch.InstallFolder)) &&
              candidates.Contains(Path.Combine("library-b", "steamapps", "common", "REROLL Copy")),
              "Steam libraries: conventional fallback and appmanifest installdir are candidates");
        Check(KatamariReroll.Platform.AppFolder.WindowsParent(@"C:\Scratch\Zoë data", () => @"C:\Users\x\AppData\Roaming") == @"C:\Scratch\Zoë data"
              && KatamariReroll.Platform.AppFolder.WindowsParent(null, () => @"C:\Users\x\AppData\Roaming") == @"C:\Users\x\AppData\Roaming",
              "Windows user folder: %APPDATA% as Godot reads it, else the shell's Roaming folder");
    }

    void Shortening()
    {
        Check(RerollSearch.Shorten("/Users/p/REROLL", "/Users/p") == "~/REROLL", "a folder in home shows as ~/...");
        Check(RerollSearch.Shorten("/Users/p", "/Users/p/") == "~", "home itself shows as ~");
        Check(RerollSearch.Shorten("/Users/pat/REROLL", "/Users/p") == "/Users/pat/REROLL", "only a whole-folder prefix is shortened");
        Check(RerollSearch.Shorten(@"C:\Games\REROLL", "") == @"C:\Games\REROLL" && RerollSearch.Shorten(@"C:\Games\REROLL", null) == @"C:\Games\REROLL", "no home (Windows): the path is unchanged, no exception");
    }

    /// The Mac's file chooser over the panel: B, Esc and the Settings shortcut leave the panel, which waits for the file.
    async System.Threading.Tasks.Task FileChooser(SceneTree tree)
    {
        async System.Threading.Tasks.Task Frames(int count = 2) { while (count-- > 0) await ToSignal(tree, SceneTree.SignalName.ProcessFrame); }
        async System.Threading.Tasks.Task Cancel()
        {
            foreach (bool down in new[] { true, false }) { Input.ParseInputEvent(new InputEventJoypadButton { ButtonIndex = JoyButton.B, Pressed = down }); await Frames(); }
        }
        SettingsOverlay.InstallShortcut(tree.Root);
        foreach (var (name, press) in new (string, Func<System.Threading.Tasks.Task>)[] { ("B", Cancel), ("the Settings shortcut", async () => { SettingsOverlay.Toggle(); await Frames(); }) })
        {
            SettingsOverlay.Open("US disc extras");
            await Frames();
            Find<Button>(tree.Root, b => b.Text.StartsWith("Add US PS2 disc")).EmitSignal(BaseButton.SignalName.Pressed);
            await Frames();
            var chooser = tree.Root.FindChildren("*", nameof(FileDialog), true, false).OfType<FileDialog>().Single();
            // Headless has only Godot's own dialog, a window inside the game's. The Mac's is none of those.
            chooser.Hide();
            await Frames();
            await press();
            Check(SettingsOverlay.IsOpen && tree.Paused && GodotObject.IsInstanceValid(chooser), $"{name} under the file chooser: the panel stays, and the game stopped");
            chooser.EmitSignal(AcceptDialog.SignalName.Canceled);
            await Frames();
            await press();
            Check(!SettingsOverlay.IsOpen && !tree.Paused, $"{name} closes the panel once the chooser is gone");
        }
    }

    /// Finding 1's crash: with HOME unset, choosing a REROLL folder must still
    /// show "Found your copy" with its buttons.
    async System.Threading.Tasks.Task FoundWithoutHome(SceneTree tree, string user)
    {
        var reroll = Path.Combine(user, "Katamari Damacy REROLL");
        Directory.CreateDirectory(Path.Combine(reroll, "katamari_Data", "Managed"));
        File.WriteAllText(Path.Combine(reroll, "katamari.exe"), "fixture");
        File.WriteAllText(Path.Combine(reroll, "katamari_Data", "Managed", "Assembly-CSharp.dll"), "fixture");
        var home = System.Environment.GetEnvironmentVariable("HOME");
        var host = new Control();
        try
        {
            System.Environment.SetEnvironmentVariable("HOME", null);
            Check(RerollSearch.Home == null && RerollSearch.Display(reroll) == reroll, "HOME unset: the folder shows in full");
            tree.Root.AddChild(host);
            var screen = new SetupScreen(host) { Close = () => { } };
            screen.Start(new[] { "--reroll-dir", reroll }, standalone: false);
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            Find<Button>(host, b => b.Text == "Start").EmitSignal(BaseButton.SignalName.Pressed);
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            Check(Find<Label>(host, l => l.Text == "Found your copy") != null, "HOME unset: the Found your copy page renders");
            Check(Find<RichTextLabel>(host, l => l.Text == reroll) != null, "HOME unset: the chosen folder is listed");
            Check(Find<Button>(host, b => b.Text == "Choose another…") != null && Find<Button>(host, b => b.Text == "Continue") != null, "HOME unset: the page keeps its buttons");

            int Choosers() => host.FindChildren("*", nameof(FileDialog), true, false).Count(dialog => !dialog.IsQueuedForDeletion());
            async System.Threading.Tasks.Task Press(string text)
            {
                Find<Button>(host, b => b.Text == text && !b.IsQueuedForDeletion()).EmitSignal(BaseButton.SignalName.Pressed);
                await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            }
            await Press("Choose another…"); await Press("Choose another…");
            Check(Choosers() == 1, "a second press opens no second folder chooser");
            Find<FileDialog>(host, _ => true).EmitSignal(AcceptDialog.SignalName.Canceled);
            await Press("Choose another…");
            Check(Choosers() == 1, "after Cancel it opens again");
            Find<FileDialog>(host, dialog => !dialog.IsQueuedForDeletion()).EmitSignal(AcceptDialog.SignalName.Canceled);
            await Press("Continue"); await Press("Skip for now");
            var cards = host.FindChildren("*", nameof(Button), true, false).OfType<Button>().Where(b => b.ToggleMode && !b.IsQueuedForDeletion()).ToArray();
            Check(cards.Length == 2 && cards.All(card => card.GetThemeStylebox("focus") is StyleBoxFlat { BorderWidthTop: > 0 } outline
                && outline.BorderColor != ((StyleBoxFlat)card.GetThemeStylebox("normal")).BorderColor), "the preset cards show which one has the focus");
        }
        finally
        {
            System.Environment.SetEnvironmentVariable("HOME", home);
            host.QueueFree();
        }
    }
}
