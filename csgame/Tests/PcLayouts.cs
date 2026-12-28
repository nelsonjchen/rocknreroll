using System.Collections.Generic;
using KatamariReroll.Host;

namespace KatamariReroll.Tests;

/// What Windows types with its own key layouts, alone and with Shift, for each of KeyLegends.Places: read off
/// https://kbdlayout.info, which shows Microsoft's layout files (KBDUS.DLL, KBDUK, KBDGR, KBDFR, KBD106, KBDBR,
/// KBDPL1, KBDCZ, KBDSP). "·" types nothing. Capitals: the case Windows gives. For contracts and the harness.
public static class PcLayouts
{
    public static readonly Dictionary<string, (string Plain, string Shifted, bool Japanese)> Known = new()
    {
        ["US"] = ("`1234567890-=qwertyuiop[]\\asdfghjkl;'zxcvbnm,./\\··", "~!@#$%^&*()_+QWERTYUIOP{}|ASDFGHJKL:\"ZXCVBNM<>?|··", false),
        ["UK"] = ("`1234567890-=qwertyuiop[]#asdfghjkl;'zxcvbnm,./\\··", "¬!\"£$%^&*()_+QWERTYUIOP{}~ASDFGHJKL:@ZXCVBNM<>?|··", false),
        ["German"] = ("^1234567890ß´qwertzuiopü+#asdfghjklöäyxcvbnm,.-<··", "°!\"§$%&/()=?`QWERTZUIOPÜ*'ASDFGHJKLÖÄYXCVBNM;:_>··", false),
        ["French"] = ("²&é\"'(-è_çà)=azertyuiop^$*qsdfghjklmùwxcvbn,;:!<··", "·1234567890°+AZERTYUIOP¨£µQSDFGHJKLM%WXCVBN?./§>··", false),
        ["Spanish"] = ("º1234567890'¡qwertyuiop`+çasdfghjklñ´zxcvbnm,.-<··", "ª!\"·$%&/()=?¿QWERTYUIOP^*ÇASDFGHJKLÑ¨ZXCVBNM;:_>··", false),
        ["Japanese"] = ("·1234567890-^qwertyuiop@[]asdfghjkl;:zxcvbnm,./·\\\\", "·!\"#$%&'()·=~QWERTYUIOP`{}ASDFGHJKL+*ZXCVBNM<>?·|_", true),
        ["Brazilian"] = ("'1234567890-=qwertyuiop´[]asdfghjklç~zxcvbnm,.;\\·/", "\"!@#$%¨&*()_+QWERTYUIOP`{}ASDFGHJKLÇ^ZXCVBNM<>:|·?", false),
        ["Polish"] = ("`1234567890-=qwertyuiop[]\\asdfghjkl;'zxcvbnm,./\\··", "~!@#$%^&*()_+QWERTYUIOP{}|ASDFGHJKL:\"ZXCVBNM<>?|··", false),
        ["Czech"] = (";+ěščřžýáíé=´qwertzuiopú)¨asdfghjklů§yxcvbnm,.-\\··", "°1234567890%ˇQWERTZUIOP/('ASDFGHJKL\"!YXCVBNM?:_|··", false),
        ["Russian"] = ("ё1234567890-=йцукенгшщзхъ\\фывапролджэячсмитьбю.\\··", "Ё!\"№;%:?*()_+ЙЦУКЕНГШЩЗХЪ/ФЫВАПРОЛДЖЭЯЧСМИТЬБЮ,/··", false),
    };

    /// The harness: play as if on a Windows PC with this layout.
    public static void Pretend(string name)
    {
        KeyboardPicture.Here = KeyboardPicture.Maker.Windows;
        var (plain, shifted, japanese) = Known[name];
        PcKeyLayout.Pretend(plain, shifted, japanese);
    }
}
