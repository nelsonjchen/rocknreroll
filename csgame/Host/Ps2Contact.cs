using U = UnityEngine;

namespace KatamariReroll.Host;

/// The simulation's world collision queries, seen by the PS2 house options
/// (`--ps2-see-through`, `--ps2-house-camera`). Hooks in the recovered
/// `CallbackDoHit` and `PS2KatamariSimulation.DoTick` (csgame/patches/recovered.patch).
///
/// The PS2 sets its semi-translucent mark (which draws the kotatsu blanket at
/// 0.5) when any of player 1's surviving floor or wall contact records in an
/// update has attribute 23. It clears the mark at the start of every contact
/// pass. The USA executable's `func_0010D618` decodes each record of the
/// player's contact list, then each attached-prop contact.
/// REROLL runs the same contact logic, but it
/// retagged the attribute-23 floor as 24 and never exports the mark.
///
/// So the port watches the simulation's own contact queries. A world query
/// that starts at player 1's katamari, or at a prop stuck to it, and hits the
/// kotatsu patch counts as attribute-23 contact for that tick. The patch is
/// REROLL's 24 patch in area A (`s1a_hit_cyan`, the PS2's 23 footprint), or the
/// same shape in area B. The previous completed tick's result drives the fade,
/// with no smoothing, as on the PS2. One difference: the PS2 merges
/// near-parallel records before decoding them. The trim beside the patch never
/// shares a contact with it: a ball on the trim can't reach the floor.
public static class Ps2Contact
{
    static bool contactQuery, touching;

    /// Player 1 touched the kotatsu patch in the last completed tick.
    public static bool Touched { get; private set; }

    /// From the recovered `CallbackDoHit`: `result` is CollisionHelper.DoHit's
    /// return value (the hit's attribute or -1 for world queries, a hit count
    /// for object queries). Returns what the simulation should see.
    public static int AfterHit(U.Vector3 start, U.Vector3 end, bool includeObjects, int callType, int result)
    {
        if (includeObjects || result < 0 || !(Render.SeeThrough.Enabled || Ps2HouseCamera.Enabled)) return result;
        float x = 0, y = 0, z = 0;
        CollisionHelper.GetImpactPoint(0, ref x, ref y, ref z);
        var point = new U.Vector3(x, y, z);
        if (Render.SeeThrough.Enabled && !touching && callType == 0 && FromBall(start) && Render.SeeThrough.OnPatch(point)) touching = true;
        return Ps2HouseCamera.Override(point, result);
    }

    /// After each simulation tick.
    public static void EndTick()
    {
        if (!Render.SeeThrough.Enabled) return;
        Touched = touching;
        touching = false;
    }

    /// Contact rays start at the ball's centre, its prior centre plus offsets
    /// of one radius (sweeps), or at props stuck to it; allow twice the radius
    /// plus 5 cm of motion since the last transform.
    static bool FromBall(U.Vector3 start)
    {
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        var player = global?.player != null ? global.player[0] : null;
        var ball = player ? player.katamari : null;
        if (!ball) return false;
        float reach = global.katamariDiameterInt[0] * 0.001f + 0.05f;
        return (start - ball.transform.position).sqrMagnitude <= reach * reach;
    }
}
