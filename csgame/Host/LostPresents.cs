using System;
using System.IO;
using System.Linq;
using MyGame;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Saves from before 2026-12-21: brings back a present that Retry lost.
///
/// Retry from the pause screen used to leave through REROLL's end of a mission,
/// which marks a rolled-up present as given (SI_MISSION.u8SwPresent) before the
/// result screen gives it (SI_GAME.u8SwItem). Retry never reached that screen,
/// and a marked present never appears in its mission again (AttachableProp).
///
/// A healthy save never has a present marked as given that the Prince doesn't
/// have: the game saves on the planet, after the result screen has given it, and
/// nothing takes a present away. The mark is removed, so the present lies in its
/// mission again.
///
/// The same Retry could also count a clear that wasn't one. That is not repaired:
/// on a cleared mission it reads like a replay, and taking it from an uncleared
/// one would close the missions the player opened through it.
///
/// The save on disk changes with the next ordinary save. A copy of the file as
/// it was is kept first, beside it (`<name>.before-present-repair-<checksum>`);
/// without the copy nothing is repaired.
public static class LostPresents
{
    /// SaveManager2.SetSaveData: a save is being continued.
    public static void Restore(ref SaveManager2.SaveData data)
    {
        if (Array.TrueForAll(data.siMission, mission => mission.u8SwPresent != 1)) return;
        var table = U.Resources.Load<Entity_mission>("mission");
        if (table != null) Restore(ref data, mission => int.TryParse(table.list.Find(row => row.MISSION_ID == mission.ToString())?.ITEM, out int item) ? item : -1);
    }

    internal static bool Restore(ref SaveManager2.SaveData data, Func<int, int> itemOf)
    {
        var lost = Lost(data, itemOf);
        if (lost.Length == 0 || data.saveSlotIndex is < 0 or > 2) return false;
        var path = SafeSave.SlotPath((SaveManager2.Slot)data.saveSlotIndex);
        try
        {
            var bytes = File.ReadAllBytes(path);
            var copy = $"{path}.before-present-repair-{MyUtility.Crc32(bytes, 0, bytes.Length):x8}";
            if (!File.Exists(copy)) SafeSave.Write(copy, bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Godot.GD.PushWarning($"[lost-presents] The save could not be copied, so it stays as it is. {e.Message}");
            return false;
        }
        foreach (int mission in lost) data.siMission[mission].u8SwPresent = 0;
        Godot.GD.Print($"[lost-presents] slot {data.saveSlotIndex + 1}: the present is back in mission {string.Join(", ", lost)}");
        return true;
    }

    /// The missions whose present is marked as given but isn't among the Prince's.
    static int[] Lost(SaveManager2.SaveData data, Func<int, int> itemOf)
    {
        var items = data.siGame.u8SwItem;
        return Enumerable.Range(0, data.siMission.Length).Where(mission => data.siMission[mission].u8SwPresent == 1
            && itemOf(mission) is var item && item >= 0 && item < items.Length && items[item] == 0).ToArray();
    }
}
