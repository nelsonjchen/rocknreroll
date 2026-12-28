using System;
using System.Globalization;
using System.Text.RegularExpressions;
using UnityEngine;

namespace KatamariReroll.Host;

/// Small faults of REROLL's own, put right in Chef's choice. Original REROLL keeps every one of them.
/// REROLL's code asks here, one call each. No row in Settings.
public static class RerollFixes
{
    public static bool On => !Platform.GameSettings.Original;

    /// The "largest katamari" on the save cards and in the ending. REROLL showed the biggest star there is now: that went
    /// down when a smaller one took its place, and a record made into stardust never counted. It keeps the largest ever
    /// in the save, but showed it nowhere.
    public static int LargestKatamari(int biggestStar, int everRolled) => On ? Math.Max(biggestStar, everRolled) : biggestStar;

    /// A star is about to be replaced: the result of an Eternal level didn't note its size as the largest. Or the
    /// katamari becomes stardust, also when the level was lost, or left from the pause, near the goal: that has no result.
    public static void KeepLargest(GlobalWork work, int star)
    {
        if (On) work.u32KataMaxSize = Math.Max(work.u32KataMaxSize, Math.Max(star, work.katamariDiameterInt[0]));
    }

    /// MonoScene and NameSelector look an object's model up by its ID in small letters. On a computer set to
    /// Turkish or Azerbaijani, the small I has no dot and no model has that name: the Collection stopped there.
    public static string BundleName(string id) => On ? id.ToLowerInvariant() : id.ToLower();

    /// The Moon's Sound Library starts a song when its picture has grown, 0.2 s after the choice. REROLL let that go
    /// on after a cancel, and until then ignored another choice. The same song chosen again goes on as it is.
    public static void DropSong(MonoBehaviour library, ref Coroutine growing, ref bool canChoose, bool sameSong = false)
    {
        if (!On || growing == null || sameSong) return;
        library.StopCoroutine(growing);
        growing = null;
        canChoose = true;
    }

    /// The Presents ring, opened again after it was closed while it turned. REROLL let the turn go on: turned the other
    /// way, two pictures grew, and the old turn could put a wrong present in the first place. Stopped as the page opens,
    /// not as it closes: a direction pressed together with Cancel starts a turn just after that.
    public static void StopRing(MonoBehaviour presents, Coroutine turn, UnityEngine.UI.Image[] ring)
    {
        if (!On || turn == null) return;
        presents.StopCoroutine(turn);
        // The turn was fading one of them out and in.
        foreach (var picture in ring) picture.canvasRenderer.SetAlpha(1);
    }

    /// The Hoshino family on the Moon sways while a song plays. Their Animator is off until the first choice or cancel,
    /// and begins with the sway: a cancel before any song set it going, in silence, until a song was played and stopped.
    public static bool NoSongToStop(bool starts, bool swaying) => On && !starts && !swaying;

    /// "To be continued..." at the end of the first family film stood in REROLL's table to 23.29 s: up for 0.29 s, and then
    /// the black that was left for it stayed empty. After the seven other films it is up for a second. Here it stays until
    /// just before the film ends, at 24 s.
    public static float SubtitleEnd(Entity_subtitle.Param line) =>
        On && line.MOVIE_ID == "03" && line.TEXT_ID == "MV_S_STR_035" ? Math.Max(line.timeEnd, 23.97f) : line.timeEnd;

    /// "The katamari is N of these", in Japanese from 10,000 up: 16,500 is 1万6500. REROLL rounded the 万 and
    /// dropped the thousands (2万500).
    public static string CompareCount(float count, string rerolls)
    {
        if (!On) return rerolls;
        long whole = (long)Math.Round(count), rest = whole % 10000;
        return $"<size=\"90\">{whole / 10000}</size><size=\"36\">万</size>" + (rest > 0 ? $"<size=\"90\">{rest}</size>" : "");
    }

    /// The menu after a 2-player match is the pause's, which leaves "Continue" on it. REROLL put "Retry" back only
    /// when the King's talk was read to its end.
    public static void RematchWord(GameObject menu)
    {
        if (!On) return;
        if (menu.transform.Find("continue/Text") is { } retry) retry.gameObject.SetActive(true);
        if (menu.transform.Find("continue/Text2") is { } resume) resume.gameObject.SetActive(false);
    }

    /// The pause draws the Prince and the katamari over the stopped mission. In full screen on a 16:10 or 4:3 screen
    /// REROLL widened the pause's cameras but not the mission's: the mission's larger ones showed behind the pause's.
    public static void PauseView(GameObject game, GameObject katamari, Camera mission)
    {
        if (!On || mission == null) return;
        foreach (var pause in new[] { game, katamari })
            if (pause != null && pause.GetComponent<Camera>() is { } camera) camera.fieldOfView = mission.fieldOfView;
    }

    /// The last area of Make a Star 8, from 5 m on, draws nothing nearer than 10 m. The camera is about 20 m away there,
    /// but the look view's eye is over the katamari: the wall in front of it was cut away. The Prince's camera takes this too.
    /// It goes back to REROLL's value as the look ends.
    public static void LookNear(GlobalWork work, int player)
    {
        var camera = work.camGame[player];
        if (camera == null) return;
        ref var look = ref lookNear[player];
        float rerolls = look.ours > 0 && camera.nearClipPlane == look.ours ? look.rerolls : camera.nearClipPlane;
        // A tenth of the katamari's radius, in metres; elsewhere REROLL's own is 0.01.
        float near = On && work.oujiViewMode[player] == 2 ? Mathf.Min(rerolls, Mathf.Max(.01f, work.katamariDiameter[player] / 2000)) : rerolls;
        look = near < rerolls ? (rerolls, near) : default;
        if (camera.nearClipPlane != near) camera.nearClipPlane = near;
    }

    static readonly (float rerolls, float ours)[] lookNear = new (float, float)[2];

    /// REROLL widens the planets' camera in full screen on a 16:10 or 4:3 screen, right after this. Back in a window it
    /// stayed so, with the planets too small, until they were loaded again. 30 degrees is the scene's own angle.
    public static void PlanetView(Camera planets) { if (On) planets.fieldOfView = 30; }

    /// The Prince drifts off by himself after 15 seconds without input. His count looks at the pad once a second:
    /// after a tap between two looks REROLL's old count went on beside the new one, and he left the spot just chosen.
    public static void IdleCount(MonoBehaviour planet, ref Coroutine count, System.Collections.IEnumerator next)
    {
        if (On && count != null) planet.StopCoroutine(count);
        count = planet.StartCoroutine(next);
    }

    /// View Constellations turns by itself after ten seconds, until the stick is pushed. The mouse moved to the side brought
    /// the hand back, but the sky went on turning as well, and nothing lit up under the hand.
    public static bool MouseSteers(bool mouse, Vector2 way) => On && mouse && way != Vector2.zero;

    /// "Quit Game?" is gone a frame after its answer. L1 or R1 in that very frame switched the Prince's planet off with its
    /// note that the question is up: back there, nothing could be chosen until the planet was loaded again.
    public static bool StillAsked(bool noted, string question) =>
        noted && (!On || UnityEngine.SceneManagement.SceneManager.GetSceneByName(question).IsValid());

    /// The North Star's record in mm, for its new-record star. The card reads whole centimetres, and REROLL rounded
    /// only the new size: 10m0cm after 10m0cm could be a record.
    public static int NorthStarRecord(int size, int shown) => On ? shown : size;

    /// The new-record star beside a clear time. The times are thirtieths of a second and the result shows whole seconds:
    /// 5 min. 00 sec. after 5 min. 00 sec. could be a record. What is saved stays REROLL's.
    public static void ClearTimeStar(ResultController result, int time, int record)
    {
        if (!On || time / 30 != record / 30) return;
        result.image_newRecordIconClearTimeBig.gameObject.SetActive(false);
        result.image_newRecordIconClearTimeSmall.gameObject.SetActive(false);
    }

    /// The star chart's card, as the scene has it: an Eternal star's kept the Moon card's middled names.
    public static void EternalCard(UnityEngine.UI.Text level, UnityEngine.UI.Text star)
    {
        if (On) level.alignment = star.alignment = TextAnchor.MiddleRight;
    }

    /// The lead of a 2-player win, given in mm, for the King's five comments: up to 1, 8, 15 and 20, and more. The
    /// faces during the game take the same steps in cm. The comments took them in mm, so that any lead over 2 cm was
    /// "really huge". The PS2 game does that too: US mode and PS2-faithful mode keep it, as Original REROLL does.
    public static float VersusLead(float lead) =>
        On && !Platform.StandaloneSettings.UsLocalization && !Platform.StandaloneSettings.FaithfulGameplay ? lead / 10 : lead;

    /// The point in a level's goal, "1.5m" in the King's talk before Make a Star 5: the computer's own, as on the HUD.
    /// Japanese keeps REROLL's point, which is a wide one in the talk.
    public static string DecimalMark(DefineEnum.LANGUAGE language, string rerolls) =>
        !On || language == DefineEnum.LANGUAGE.JAPANESE ? rerolls : NumberFormatInfo.CurrentInfo.NumberDecimalSeparator == "," ? "," : ".";

    /// The same goal on the HUD, beside the size. REROLL writes it with the computer's mark too; an Arabic or Persian
    /// one is not in the game's font.
    public static string GoalSize(DefineEnum.LANGUAGE language, string rerolls) =>
        On ? rerolls.Replace(NumberFormatInfo.CurrentInfo.NumberDecimalSeparator, DecimalMark(language, ".")) : rerolls;

    /// "Current, 3 Egg difference" in 2-player: REROLL passes over what goes away in a later area. In the first area of
    /// VS_00 nothing else is left, and the pause and the result said neither who leads nor by how much. True: nothing
    /// was `found`, look once more with those. When that finds nothing either, the lead is smaller than anything there:
    /// REROLL then showed the object and the number of the last comparison. Now it shows none.
    public static bool CompareLater(int found, GlobalWork work, ref bool later)
    {
        if (!On || found != 0 || work.u8GameInfoMode != DefineEnum.GAMEINFO_MODE.GAMEINFO_MODE_VS) return false;
        if (later) work.su16CompareIdx = Math.Max(0, Array.FindIndex(work.objMono, thing => thing == null));
        return later = !later;
    }

    /// "Who leads" during play, when CompareLater left nothing to show: there is no message, so it is over at once.
    /// It ended with an animation that then never ran, and no later one could come until a pause or the result.
    public static bool NothingToCompare(int message, GameObject shown) => On && message != 0 && shown == null;

    /// Whose katamari sizes an effect. In a 2-player game REROLL sized player 2's dust (11, 15), splash (24), braking
    /// (28 to 30) and bumps (40 to 42) by player 1's. Other effects have another number in the player's place.
    public static int EffectOwner(int effect, int player, GlobalWork work) =>
        On && player == 1 && work.u8GameInfoMode == DefineEnum.GAMEINFO_MODE.GAMEINFO_MODE_VS && effect is 11 or 15 or 24 or (>= 28 and <= 30) or (>= 40 and <= 42) ? player : 0;

    /// The layer of the stars at a size step. REROLL's cameras of a 2-player game leave "Player" out until the first
    /// pause, whose layers they then keep: no stars before it, stars in both halves after it.
    public static string StarLayer(GlobalWork work) =>
        On && work.u8GameInfoMode == DefineEnum.GAMEINFO_MODE.GAMEINFO_MODE_VS ? "Default" : "Player";

    /// The Vignette row in a 2-player game. REROLL set it up for both halves and switched on only player 1's: his had
    /// dark corners and player 2's none.
    public static void BothVignettes(GlobalWork work)
    {
        if (!On || work.u8GameInfoMode != DefineEnum.GAMEINFO_MODE.GAMEINFO_MODE_VS || work.camGame[1] is not { } second) return;
        if (second.GetComponent<UnityEngine.PostProcessing.PostProcessingBehaviour>() is { } effects) effects.enabled = true;
    }

    /// The earlier cow or bear in "keep the new one?", at size 38. REROLL's long names began up to 90 units left of
    /// their window. They are written smaller, inside the text's own box; the others stay as they are.
    public static void OldStarName(UnityEngine.UI.Text name)
    {
        if (!On) return;
        var window = (RectTransform)name.transform.parent;
        var box = name.rectTransform.rect;
        float right = window.InverseTransformPoint(name.transform.TransformPoint(new Vector3(box.xMax, 0, 0))).x;
        if (name.preferredWidth <= right - window.rect.xMin) return;
        while (name.fontSize > 20 && name.preferredWidth > box.width) name.fontSize--;
    }

    /// The King's three lines with a size of their own ("Something over 1.5m"): the point is the computer's, as in his other sizes.
    static string OwnSize(string id, DefineEnum.LANGUAGE language, string line) => id is "KG_S_CMM_015" or "KG_S_CMM_025" or "KG_S_S08_006"
        ? Regex.Replace(line, @"(?<=[0-9])[.,](?=[0-9])", mark => DecimalMark(language, mark.Value)) : line;

    /// A line of the King's with a button's name filled in. Three were written for "le Bouton" in French and one for a
    /// masculine word in German, but "Touche" and "-Taste" are feminine. A colour ({#4}) may stand before the name.
    public static string ButtonArticle(string id, DefineEnum.LANGUAGE language, string line) => !On ? line : (language, id) switch
    {
        (DefineEnum.LANGUAGE.FRENCH, "KG_C_NRT_010" or "KG_O_TTR_011" or "KG_O_SLC_232") => Regex.Replace(line, @"\ble (?=(\{?#\d+\})?Touche )", "la "),
        (DefineEnum.LANGUAGE.GERMAN, "KG_O_TTR_011") => Regex.Replace(line, @"\bmit dem (?=(\{?#\d+\})?\S+-Taste\b)", "mit der "),
        _ => OwnSize(id, language, line),
    };
}
