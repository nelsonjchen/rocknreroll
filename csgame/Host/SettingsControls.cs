using System;
using System.Collections.Generic;
using MyGame;
using KatamariReroll.Setup;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Settings → Controls (Chef's choice and Original REROLL alike: these are
/// REROLL's own options): Player 1's Control Type (Usual/Simple) and
/// Vibration, the rows of REROLL's options screen (the bird on the Prince's
/// planet), so they can change during a mission. They write the same fields
/// that screen writes (GlobalWork.moveType and isVibration, saved with the
/// game: by autosave when the panel closes on the planet, else at REROLL's next save), so the options screen stays the authority and
/// shows the change. Labels are REROLL's own text in the game's language.
///
/// REROLL's Player reads the control type once, when a mission starts (its
/// per-frame update is a dead store). A change here is applied to the live
/// Player too, so it takes effect when the game resumes.
public static class SettingsControls
{
    /// Player 1's pad, or null until it has started: Settings can open in the launch's first frames.
    internal static InputPadBase Pad(InputController input) =>
        input != null && input.Pad(0) is InputPadRewired { PortPlayer: not null } pad ? pad : null;

    /// The footer's button pictures: REROLL's own icon for Player 1's pad (or
    /// key) for L1, R1, confirm and cancel, with REROLL's confirm swap. Keys
    /// are REROLL's menu keys (its default map, as GameManager sets it while
    /// paused) after its layout swap (AZERTY's A for Q).
    public static (Godot.Texture2D, System.Action<Godot.TextureRect>) PromptIcon(string prompt)
    {
        var input = SingletonMonoBehaviour<InputController>.Instance;
        // No pad yet: the footer draws keycaps.
        if (Pad(input) == null) return default;
        MyGame.InputStatus.KeyMap? key = prompt switch
        {
            "L1" => MyGame.InputStatus.KeyMap.L1,
            "R1" => MyGame.InputStatus.KeyMap.R1,
            "Enter" => MyGame.InputStatus.KeyMap.Enter,
            "Cancel" => MyGame.InputStatus.KeyMap.Cancel,
            _ => null,
        };
        var icon = key == null ? null : input.GetIconTexture(0, key.Value);
        var texture = icon?.godotTexture;
        return (texture, icon?.Reduced is { } reduced ? rect => reduced.Follow(rect, texture) : null);
    }

    /// Changes when the footer's pictures do: another pad in use, button colors, or the confirm button.
    public static int PromptState() =>
        SingletonMonoBehaviour<InputController>.Instance is { } input && Pad(input) is { } pad ? HashCode.Combine(pad.IconType, PadPrompts.StateThisFrame(0, input.Language)) : 0;

    /// The device in Player 1's hands, which REROLL tells by the last one pressed, a key before a
    /// pad (InputPadRewired.UpdateController). The Settings panel pauses that, so it goes on here:
    /// `key` is a key pressed in the panel. The game's own prompts show the same device afterwards.
    public static void FollowDevice(bool key)
    {
        if (SingletonMonoBehaviour<InputController>.Instance is not { } input || input.Pad(0) is not InputPadRewired pad) return;
        if (pad.PortKeyboardActive == key || !key && !PadPushed()) return;
        keyboardActive.SetValue(pad, key);
        refresh.SetValue(pad, true);
    }
    static readonly System.Reflection.FieldInfo keyboardActive = typeof(InputPadRewired).GetField("isKeyboardActive", Private);
    // What its Refresh() sets.
    static readonly System.Reflection.FieldInfo refresh = typeof(InputPadRewired).GetField("isRefresh", Private);

    static readonly string[] padButtons = { "A", "B", "X", "Y", "LB", "RB", "Back", "Start", "L3", "R3", "Dpad Left", "Dpad Right", "Dpad Up", "Dpad Down", "LT", "RT" };
    static bool PadPushed()
    {
        if (Rewired.ReInput.players.GetPlayer("Player0") is not { } player) return false;
        foreach (var button in padButtons) if (player.GetButton(button)) return true;
        // REROLL counts a stick from 0.4.
        return Pushed(player.GetStick(true)) || Pushed(player.GetStick(false));
        static bool Pushed(Godot.Vector2 stick) => Math.Abs(stick.X) > .4f || Math.Abs(stick.Y) > .4f;
    }

    /// Quiet every pad: a paused game no longer runs the coroutine that ends a rumble.
    public static void StopRumble()
    {
        if (SingletonMonoBehaviour<InputController>.IsGenerated()) SingletonMonoBehaviour<InputController>.Instance.VibrationStopAll();
    }

    /// Whether a key press is REROLL's menu key for L1 or R1, the key its
    /// footer picture shows: the default map (as GameManager sets it while
    /// paused) after its layout swap (ChangeKeyCode_KeyboardType: L1 is A on
    /// AZERTY, not Q).
    public static bool IsPromptKey(string prompt, Godot.InputEventKey key) =>
        IsPromptKey(SingletonMonoBehaviour<InputController>.Instance, prompt, key);

    internal static bool IsPromptKey(InputController input, string prompt, Godot.InputEventKey key)
    {
        if (input == null) return false;
        MyGame.InputStatus.KeyMap? map = prompt switch
        {
            "L1" => MyGame.InputStatus.KeyMap.L1,
            "R1" => MyGame.InputStatus.KeyMap.R1,
            _ => null,
        };
        if (map == null) return false;
        var keys = (U.KeyCode[])defaultMapField?.GetValue(input);
        if (keys == null || (int)map.Value >= keys.Length) return false;
        var code = (U.KeyCode)layoutSwap.Invoke(input, new object[] { keys[(int)map.Value] });
        return code != U.KeyCode.None && NativeInputBackend.Code(key) == code;
    }

    const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
    static readonly System.Reflection.FieldInfo defaultMapField = typeof(InputController).GetField("KeyMapKeybordDefault", Private);
    static readonly System.Reflection.MethodInfo layoutSwap = typeof(InputController).GetMethod("ChangeKeyCode_KeyboardType", Private);

    // What was chosen before a game was continued or started. The title resets all of it while it
    // opens, and a new game turns Vibration on, so a new game gets the choices again.
    static readonly Dictionary<string, Action> forNewGame = new();
    static void Choose(string row, Action apply)
    {
        apply();
        if (!SaveFlow.Playing) forNewGame[row] = apply;
    }
    /// The title has reset the options, or a new game starts.
    internal static void ApplyForNewGame() { foreach (var apply in forNewGame.Values) apply(); }
    /// A new game has them now, or a save was continued instead.
    internal static void ForgetForNewGame() => forNewGame.Clear();

    // Vibration as chosen in the row before the first tutorial or on its title. That title starts over every 30
    // seconds, and TutorialOpening switches Vibration on each time.
    static bool? tutorialVibration;
    static bool watching;
    static void KeepForTutorial(bool on)
    {
        tutorialVibration = on;
        if (watching) return;
        watching = true;
        U.SceneManagement.SceneManager.sceneLoaded += (scene, _) => { if (scene.name is "Title2" or "Title3" or "UI_MainMenu") ForgetForTutorial(); };
    }
    internal static void ForgetForTutorial() => tutorialVibration = null;
    /// TutorialOpening has set Vibration for a new game or a replay: the player's choice since goes over it.
    internal static void ApplyForTutorial(GlobalWork work) { if (tutorialVibration is { } on) work.isVibration[0] = on; }

    public static IReadOnlyList<SetupScreen.GameChoice> Rows()
    {
        var work = SingletonMonoBehaviour<GlobalWork>.Instance;
        var input = SingletonMonoBehaviour<InputController>.Instance;
        if (work == null || input == null || work.localKingText == null) return null;
        string Text(string id) => work.localKingText.GetLocaliseText(id, (int)work.language);
        return new[]
        {
            new SetupScreen.GameChoice
            {
                Label = Text("UI_PRN_022"),
                Options = new[] { Text("UI_PRN_023"), Text("UI_PRN_024") },
                Get = () => work.moveType[0] is 1 ? 1 : 0,
                Set = value =>
                {
                    Choose("move", () => work.moveType[0] = value);
                    foreach (var player in U.Object.FindObjectsOfType<Player>())
                        player.PortMoveType = (GlobalWork.eMoveType)work.moveType[player.playerNo];
                },
            },
            new SetupScreen.GameChoice
            {
                Label = Text("UI_PRN_030"),
                Options = new[] { Text("UI_PRN_031"), Text("UI_PRN_032") },
                // Before a new game: on, as REROLL starts one, whatever the title's reset says.
                Get = () => work.isVibration[0] || !SaveFlow.Playing && !forNewGame.ContainsKey("vibration") ? 0 : 1,
                Set = value =>
                {
                    // As REROLL's options screen: set the pad, and a short buzz when turned on.
                    bool on = value == 0;
                    Choose("vibration", () => { work.isVibration[0] = on; KeepForTutorial(on); });
                    // The bird moves while it is on, as after REROLL's own switch.
                    U.Object.FindObjectOfType<OujiStarCharacter>()?.UpdateBirdAnimator();
                    var pad = input.Pad(0);
                    if (pad == null) return;
                    pad.IsVibration = on;
                    if (on)
                    {
                        pad.MotorStrengthL = 96; pad.MotorStrengthS = 96; pad.Vibration(0.3f);
                        // The Settings panel pauses the game, and with it the coroutine that ends the buzz.
                        if (Godot.Engine.GetMainLoop() is Godot.SceneTree { Paused: true } tree)
                            tree.CreateTimer(0.3).Timeout += () => { if (tree.Paused) pad.StopVibration(); };
                    }
                    else pad.StopVibration();
                },
                // REROLL hides its Vibration switch without a pad.
                Enabled = () => input.Pad(0) is { ConnectCount: >= 1 },
                DisabledNote = "No controller connected",
            },
        };
    }

    /// REROLL's BGM and SE volumes, the sliders of its Sound screen on the
    /// Prince's planet (UIOujiStarSound), with its labels and its 1/33 step.
    /// They write GlobalWork.bgmVolume/seVolume, which that screen reads when
    /// it opens and REROLL saves with the game, and set the mixer as it does.
    /// The port's Sound switch still mutes everything.
    public static IReadOnlyList<SetupScreen.GameLevel> Volumes()
    {
        var work = SingletonMonoBehaviour<GlobalWork>.Instance;
        var sound = SingletonMonoBehaviour<SoundController>.Instance;
        if (work == null || sound == null || work.localKingText == null) return null;
        string Text(string id) => work.localKingText.GetLocaliseText(id, (int)work.language);
        return new[]
        {
            new SetupScreen.GameLevel
            {
                Label = Text("UI_PRN_013"), Step = 1f / 33f, Get = () => OnSoundScreen("_slider_bgm") ?? TitleLevels("bgm")?.Bgm ?? work.bgmVolume,
                Set = value => { Choose("bgm", () => { work.bgmVolume = value; sound.SetVolume(SoundController.eAudioMixerGroup.BGM, value); }); ToSoundScreen("_slider_bgm", value); ToFilm(value); Hear(sound, SoundController.eChannel.BGM); },
            },
            new SetupScreen.GameLevel
            {
                Label = Text("UI_PRN_014"), Step = 1f / 33f, Get = () => OnSoundScreen("_slider_se") ?? SeLevel,
                Set = value => { Choose("se", () => { work.seVolume = value; sound.SetVolume(SoundController.eAudioMixerGroup.SE, value); }); ToSoundScreen("_slider_se", value); Hear(sound, SoundController.eChannel.SE); },
            },
        };
    }

    /// REROLL's Sound screen keeps the volumes in its own sliders and saves
    /// those when it closes, so one open under the panel takes the change too.
    static void ToSoundScreen(string slider, float value)
    {
        foreach (var screen in U.Object.FindObjectsOfType<UIOujiStarSound>())
            if (screen.Showing() && OptionsPage.Field<U.UI.Slider>(screen, slider) is { } own) own.value = value;
    }

    /// What that screen has now, while it is open: the game gets it when it closes.
    static float? OnSoundScreen(string slider)
    {
        foreach (var screen in U.Object.FindObjectsOfType<UIOujiStarSound>())
            if (screen.Showing() && OptionsPage.Field<U.UI.Slider>(screen, slider) is { } own) return own.value;
        return null;
    }

    /// The last game's volumes, while the title plays at them and the player hasn't changed this one.
    static (float Bgm, float Se)? TitleLevels(string row) => forNewGame.ContainsKey(row) ? null : SaveFlow.TitleLevels;

    /// Where SE's slider stands. Title2Selector fades the Prince's roll into the letter, which plays on VOICE, from here.
    public static float SeLevel => TitleLevels("se")?.Se ?? SingletonMonoBehaviour<GlobalWork>.Instance.seVolume;

    /// REROLL gives a film the BGM volume when it starts, so one playing under the panel takes the change too.
    /// The King event's film isn't a UIMoviePlayer: it always plays at full volume, as in REROLL.
    static void ToFilm(float value)
    {
        foreach (var movie in U.Object.FindObjectsOfType<UIMoviePlayer>())
            OptionsPage.Field<CriManaMovieControllerForUI>(movie, "_criUI")?.player.SetVolume(value);
    }

    /// The panel stops all sound, so a new volume plays an example: the music
    /// that was playing for two seconds, or the click of REROLL's Sound screen.
    static void Hear(SoundController sound, SoundController.eChannel channel)
    {
        if (U.AudioSource.backend is not NativeAudioBackend backend ||
            OptionsPage.Field<List<List<U.AudioSource>>>(sound, "audioSource") is not { } sources) return;
        if (channel == SoundController.eChannel.SE)
        {
            var click = OptionsPage.Field<SoundData>(sound, "soundData")?.GetClip(SoundData.eClipGroup.CommonBank, 2);
            // As that screen plays it: at full volume, not at the last effect's.
            backend.Preview(sources[(int)channel][0], click, 0, 1, pitch: 2, volume: 1);
            return;
        }
        foreach (var source in sources[(int)channel])
            if (source.hostData != null) backend.Preview(source, source.clip, source.time, 2);
    }

    /// The panel closes: the game's own sound goes on.
    public static void StopVolumeExample() => (U.AudioSource.backend as NativeAudioBackend)?.StopPreview();

    public static string VolumesNote => "BGM and SE are REROLL's own volumes, also on the Sound screen on the Prince's planet. " + WhenSaved;

    /// In a mission, or with nothing for autosave to write to, they wait for the next save.
    static string WhenSaved => SaveFlow.AutosaveSlot >= 0
        ? "Autosave saves them with your game when you are on the planet."
        : "They are saved with your game at REROLL's next save.";

    /// Until a game is continued or started. It stays on screen while the player changes them.
    public static string TitleNote => "At the title, Control Type, Vibration, BGM and SE are for a new game. A saved game brings its own when you continue it."
        + (SaveFlow.TitleLevels != null ? " Until you change them here, BGM and SE show your last game's volumes, which the title plays at, and a new game starts them at full." : "");

    public static string Note => "These are REROLL's own options for Player 1, also on the bird's options screen on the Prince's planet. " + WhenSaved;
}
