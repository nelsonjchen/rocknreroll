using System.Collections.Generic;
using UnityEngine;

namespace KatamariReroll.Host;

/// The look with the Prince's eyes takes the katamari and all that is stuck to it out of the picture. REROLL switched
/// off the things' meshes only: the glow of a cousin's antenna and the stars of a fresh trophy, crown or statue
/// stayed in the empty air for as long as the look went on. In Chef's choice they go too, and come back with the katamari.
public static class LookView
{
    static readonly List<Renderer> hidden = new();

    /// Player.Update, as the look begins. The bulbs' light is REROLL's own to switch.
    public static void Hide(AttachableProp prop)
    {
        if (!RerollFixes.On) return;
        foreach (var effect in prop.GetComponentsInChildren<Renderer>(true))
        {
            if (effect.forceRenderingOff || Has(prop.mRenderers, effect) || Has(prop.smRenderers, effect)) continue;
            effect.forceRenderingOff = true;
            hidden.Add(effect);
        }
    }

    /// AttachableProp.UpdateMono: a thing sticks to the katamari. One that came to it during the look, an ant say, hung in
    /// the empty air until its end: REROLL took out only what was there as it began. Player.Update brings it back.
    public static bool Caught(AttachableProp prop)
    {
        var work = SingletonMonoBehaviour<GlobalWork>.Instance;
        if (!RerollFixes.On || work.u8GameInfoMode != DefineEnum.GAMEINFO_MODE.GAMEINFO_MODE_1P || work.oujiViewMode[0] != 2 || work.player[0].katamari.activeSelf) return false;
        Hide(prop);
        return true;
    }

    // The meshes REROLL switches off and on itself.
    static bool Has(Renderer[] meshes, Renderer one) => meshes != null && System.Array.IndexOf(meshes, one) >= 0;

    /// As it ends: also for what fell off meanwhile.
    public static void End()
    {
        foreach (var effect in hidden) if (effect != null) effect.forceRenderingOff = false;
        hidden.Clear();
    }
}
