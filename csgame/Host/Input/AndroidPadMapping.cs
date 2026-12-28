using System;
using System.Text;
using Godot;

namespace KatamariReroll.Host;

/// Godot's Android joypads are identified by the hex of their name's first 16
/// characters, so every "Sony Interactive Entertainment ..." pad (DualSense,
/// DualShock 4 v2) shares one controller database entry. In Godot 4.7.2 that
/// entry binds raw button 8 to misc1 ahead of rightstick, so R3 never reports
/// RightStick and the L3+R3 quick turn cannot happen; it also binds Back to the
/// digital L2 button. Godot's Android input already reports these pads in its
/// default layout (the one other DualShock 4 names receive), so use that.
public static class AndroidPadMapping
{
    public static readonly string SonyGuid = Convert.ToHexString(Encoding.ASCII.GetBytes("Sony Interactive")).ToLowerInvariant();

    // Godot's "Default Android Gamepad" bindings, named as Godot names the entry it replaces.
    public static readonly string Sony = SonyGuid + ",Sony PlayStation Controller,"
        + "leftx:a0,lefty:a1,dpdown:h0.4,rightstick:b8,rightshoulder:b10,rightx:a2,start:b6,righty:a3,dpleft:h0.8,"
        + "lefttrigger:a4,x:b2,dpup:h0.1,back:b4,leftstick:b7,leftshoulder:b9,y:b3,a:b0,dpright:h0.2,righttrigger:a5,"
        + "b:b1,dpup:b11,dpdown:b12,dpleft:b13,dpright:b14,platform:Android,";

    public static void Install()
    {
        if (!OS.HasFeature("android")) return;
        Godot.Input.RemoveJoyMapping(SonyGuid);
        Godot.Input.AddJoyMapping(Sony, true);
    }
}
