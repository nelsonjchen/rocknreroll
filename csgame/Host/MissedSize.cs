using System.Runtime.CompilerServices;
using UnityEngine;

namespace KatamariReroll.Host;

/// A size reached, lost and reached again. The katamari grows to the next area's size or to the level's goal, the zoom
/// trail starts, and REROLL asks once, 0.8 or 1 s later, whether it is still that large. Knocked just under it in that
/// time, nothing happens, and growing back does not ask again before the next camera size: the way that opens at
/// 10 cm stayed shut until 15 cm (Make a Star 2), and the King never said that the goal was reached.
///
/// Here the missed one starts over, trail and all, when the size is back. What else REROLL loses with a size that comes
/// back is here too: the glitter, the King's warning, the clear picture of the last seconds. One player only. Chef's
/// choice only: Original REROLL, US mode and PS2-faithful mode keep REROLL's behaviour. It has no row in Settings.
public static class MissedSize
{
    static readonly ConditionalWeakTable<Player, object> missed = new(); // a new Player comes with each level

    static bool Enabled => RerollFixes.On && !Platform.StandaloneSettings.UsLocalization && !Platform.StandaloneSettings.FaithfulGameplay;

    /// The one moment that REROLL asks. `arrived` is its note that the goal's talk was started.
    public static void Asked(Player player, GlobalWork work, GlobalManager game, int number, ref int arrived)
    {
        missed.Remove(player);
        if (work.u8GameInfoMode != DefineEnum.GAMEINFO_MODE.GAMEINFO_MODE_1P || !Enabled || game.gYm_KataCheckArrive(number) != 0) return;
        arrived = 0; // as REROLL does at a camera size without the goal
        if (game.gYm_AreaChangeCheck() == 0) missed.Add(player, null);
    }

    /// While no size change runs and the camera size is the same: does the missed one start over?
    public static bool Again(Player player, GlobalWork work, GlobalManager game, int number, int arrived)
    {
        if (!missed.TryGetValue(player, out _) || work.u8State != DefineEnum.GAMEINFO_STATE.GAMEINFO_STATE_PLAY || work.u8SwMapChange != 0 || work.u8SwFreeze != 0) return false;
        bool goal = arrived == 0 && game.gYm_KataCheckArrive(number) != 0;
        if (!goal && game.gYm_AreaChangeCheck() == 0) return false;
        missed.Remove(player);
        if (!Enabled) return false;
        if (goal) player.StopCoroutine("sCtrl"); // the glitter's: the goal's effect starts it anew
        return true;
    }

    /// Player.sCheckClearSize, as the katamari is at the goal's size: REROLL took the glitter away with the size and
    /// made it again only with the goal's whole effect, which had been (`arrived`). Its coroutine still runs.
    public static void Glitter(Player player, ParticleManager particles, float size, int arrived, ref ParticleSystem[] glitter)
    {
        if (arrived == 0 || glitter != null || !Enabled) return;
        var effect = Object.Instantiate(particles.GetVisualFX(13));
        effect.name = "prefabEffectPikaPika";
        effect.transform.SetParent(player.transform);
        effect.transform.localPosition = Vector3.zero;
        effect.transform.localScale = Vector3.one * (size * .0082f); // as Player.StartGameClearEffect
        effect.SetActive(true);
        glitter = effect.GetComponentsInChildren<ParticleSystem>();
        foreach (var one in glitter) one.Stop();
    }

    /// The goal's effect starts. A swirl of the first start, up to 4 seconds long, no longer goes with the katamari: it
    /// stood in the air beside the new one.
    public static void OneSwirl(ParticleSystem earlier)
    {
        if (Enabled && earlier != null) Object.Destroy(earlier.gameObject);
    }

    /// The King's "It just got smaller!" comes once in a level. During a size's zoom trail he takes no requests: REROLL
    /// counted it as said, and he was silent at the next loss too. (A literal keeps REROLL's Define out of the names-only stub.)
    public static bool Unheard(MsgSys talk) => Enabled && talk.gYm_MessageCheckDisable() != 0;

    /// Make a Star 3, 8 and the Moon fade to white in their last 30 to 40 seconds with the goal reached. Player sets it
    /// to 0 when the size is lost, but the simulation's own value goes on to 0.7 and was drawn all the same.
    public static float White(GlobalWork work, float simulation) =>
        work.u8SwClearSize == 0 && work.u8GameInfoMode == DefineEnum.GAMEINFO_MODE.GAMEINFO_MODE_1P && Enabled ? 0 : simulation;
}
