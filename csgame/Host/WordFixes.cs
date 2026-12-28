using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DefineEnum;

namespace KatamariReroll.Host;

/// Slips in the game's texts, put right in Chef's choice. Original REROLL keeps every one of them. No row in Settings.
/// Entity_king_text.GetLocaliseText asks here at every read, so a change of the preset shows at the next one.
/// Only clear slips: another word than the one meant, or a typing error. The credits' countries are those the game
/// lists, as they were around 2004: none is renamed, added or taken away. Guyana's and the Central African Republic's
/// names were already so in the 2004 USA game; the German bird and the typing errors are in REROLL's texts.
/// The texts themselves are not here, only the new words and a hash of the word they replace (US mode has its own).
public static class WordFixes
{
    /// The five languages after Japanese, in the table's order; null keeps the word.
    static readonly Dictionary<string, (string Word, string Replaces)[]> Countries = new()
    {
        // Guyana, beside its flag, has the name of Ghana, as in the 2004 USA game.
        ["OT_OBJ_1527"] = Enumerable.Repeat(("Guyana", "583201c1efbf30eb"), 5).ToArray(),
        // Turkey, in German: REROLL has the bird.
        ["OT_OBJ_1568"] = new[] { default, default, ("Türkei", "54e8562bbc41dddd"), default, default },
        // The Central African Republic has the continent's name, as in the 2004 USA game.
        ["OT_OBJ_1620"] = new[]
        {
            ("Central African Republic", "c4a371acd7c3df8b"), ("République centrafricaine", "96c44291e0dbbc45"), ("Zentralafrikanische Republik", "5278722838b30152"),
            ("Repubblica Centrafricana", "c4a371acd7c3df8b"), ("República Centroafricana", "b63f6788ff1e4489"),
        },
    };

    /// Labels with another word than the one meant, by row and column, as above.
    static readonly Dictionary<(string Id, int Language), (string Word, string Replaces)> Labels = new()
    {
        // The goal of the North Star, called an object.
        [("UI_SYS_115", 3)] = ("Durchmesser/Ziel:", "a93cc5725b735edb"),
        // The Prince's cool mask, called one that cools the face.
        [("OT_PRE_005", 3)] = ("Coole Maske", "b786a7c06af2707e"),
    };

    /// Typing errors, by row and column: the pattern that is wrong and what stands there instead. A text that is
    /// already right does not match.
    static readonly Dictionary<(string Id, int Language), (Regex Wrong, string Right)> Typing = new()
    {
        // The bracket is never closed.
        [("OT_CON_203", 1)] = (new(@"(\([^()]*)$"), "$1)"),
        // A bracket was typed for the French word "à".
        [("KG_C_ET3_008", 2)] = (new(@"(?<= )\)(?=\n)"), "à"),
        // A closing quotation mark too many, before the next opening one.
        [("OT_CMM_1251", 2)] = (new(@"(?<=\w)\u00a0»(?=\n«)"), ""),
        // The first of two exclamations has its opening mark only.
        [("KG_S_S05_018", 5)] = (new(@"(?<=\w)(?= ¡)"), "!"),
        // The word before the line break is there again after it.
        [("KG_O_SLC_077", 3)] = Twice,
        [("OT_CMM_0730", 2)] = Twice,
        // Cousin Jungle, in Make a Star 4: the last line is the King's next text as well, so he says it twice. Japanese has
        // it once. In Italian the next one answers this one.
        [("KG_S_S03_014", 1)] = LastLine, [("KG_S_S03_014", 2)] = LastLine, [("KG_S_S03_014", 3)] = LastLine, [("KG_S_S03_014", 5)] = LastLine,
        // Two spaces in the middle of a sentence.
        [("KG_O_GMO_106", 2)] = Gap, [("UI_TTR_024", 4)] = Gap, [("OT_CMM_0188", 2)] = Gap, [("OT_CMM_0454", 1)] = Gap,
        [("OT_CMM_0494", 2)] = Gap, [("OT_CMM_0573", 1)] = Gap, [("OT_CMM_0897", 2)] = Gap, [("OT_CMM_1022", 2)] = Gap,
        [("OT_CMM_1091", 1)] = Gap, [("OT_CMM_1114", 2)] = Gap, [("OT_CMM_1403", 1)] = Gap,
        // No space between two words or sentences; most have a pause or a color there.
        [("KG_C_NRT_004", 1)] = Tight("But,", "there"), [("OT_CMM_0675", 1)] = Tight("ago\\.", "The"),
        [("KG_O_SLC_077", 2)] = Tight("importants,", "seuls"), [("KG_C_GMN_017", 2)] = Tight("Oh,", "voil"), [("KG_O_MSC_024", 2)] = Tight("les", "têtes"), [("OT_CMM_0728", 2)] = Tight("qui", "se"),
        [("KG_O_SLC_048", 3)] = Tight("Tulpen\\.", "Rosen"), [("KG_O_RSL_126", 3)] = Tight("!", "Was"), [("KG_O_RSL_181", 3)] = Tight("artig\\.", "Man"),
        [("KG_O_RSL_189", 4)] = Tight("della", "grazia"),
        [("KG_O_SLC_043", 5)] = Tight("buenos,", "pero"), [("KG_O_RSL_222", 5)] = Tight(",", "pero"),
        // A full stop after a question mark.
        [("KG_S_S10_008", 4)] = Stop, [("KG_S_S10_010", 4)] = Stop, [("KG_S_S10_011", 4)] = Stop,
        // Misspelt, or one letter away from the word that every other language has.
        [("KG_S_S05_016", 1)] = Typo("everwhere", "everywhere"), [("KG_O_SLC_205", 1)] = Typo("straighforward", "straightforward"), [("KG_O_GMO_010", 1)] = Typo("miniscule", "minuscule"),
        [("OT_CMM_0128", 1)] = Typo("aquaintance", "acquaintance"), [("OT_OBJ_1258", 1)] = Typo("Manderin", "Mandarin"), [("MO_M_MNM_009", 1)] = Typo("is did", "did"),
        [("MV_S_STR_003", 2)] = Typo("étoilent", "étoiles"), [("KG_O_SLC_042", 2)] = Typo("Mœlleux", "Moelleux"),
        [("KG_O_RSL_096", 2)] = What, [("KG_O_RSL_126", 2)] = What, [("KG_O_RSL_281", 2)] = What,
        [("OT_CMM_0878", 2)] = Typo("representent", "représente"), [("OT_CMM_1240", 2)] = Typo("faires", "faire"),
        [("UI_SYS_096", 3)] = Typo("famlie", "familie"), [("MO_M_MNM_008", 3)] = Typo("Familie her", "Familie hier"), [("MO_M_MNM_025", 3)] = Typo("Schnurbart", "Schnurrbart"),
        [("OT_OBJ_0739", 3)] = Typo("Meiter", "Meter"), [("OT_OBJ_1415", 3)] = Typo("Souvenier", "Souvenir"), [("OT_STR_242", 3)] = Typo("Klimanlage", "Klimaanlage"),
        [("KG_O_RSL_023", 4)] = Typo("tornarniamo", "torniamo"), [("MV_C_RVV_017", 4)] = Typo("con tuta", "con tutta"), [("MO_M_MNM_023", 4)] = Typo("direi", "dire"),
        [("OT_OBJ_0134", 4)] = Typo("metereo", "meteoro"), [("OT_STR_024", 4)] = Typo("volonta'", "volontà"), [("OT_STR_089", 4)] = Typo("eccesivo", "eccessivo"), [("OT_STR_380", 4)] = Typo("Pagea", "Pangea"),
        [("OT_CMM_0633", 5)] = Typo("espala", "espalda"),
    };
    static (Regex, string) Tight(string before, string after) => (new($@"({before}(?:\{{\^\d+\}})?)(?=(?:\{{[#^]\d+\}})?{after})"), "$1 ");
    static (Regex, string) Stop => (new(@"(?<=\?)\."), "");
    static (Regex, string) What => Typo("Qui a-t-il", "Qu'y a-t-il");
    static (Regex, string) Typo(string wrong, string right) => (new(wrong), right);
    static (Regex, string) Twice => (new(@"\s(\w+)(?=\s\1\b)"), "");
    static (Regex, string) LastLine => (new(@"(?<=\n.*)\n.*\z"), "");
    static (Regex, string) Gap => (new(@"(?<=[^\s.!?])  +(?=\S)"), " ");

    public static string Read(string id, int language, string rerolls)
    {
        if (rerolls == null || !RerollFixes.On) return rerolls;
        if (Countries.TryGetValue(id, out var names))
            return language >= 1 && language <= names.Length && names[language - 1] is { Word: not null } name && Hash(rerolls) == name.Replaces ? name.Word : rerolls;
        if (Labels.TryGetValue((id, language), out var label)) return Hash(rerolls) == label.Replaces ? label.Word : rerolls;
        return Typing.TryGetValue((id, language), out var slip) ? slip.Wrong.Replace(rerolls, slip.Right) : rerolls;
    }

    static string Hash(string word) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(word)), 0, 8).ToLowerInvariant();
}
