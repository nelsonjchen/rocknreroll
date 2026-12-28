namespace KatamariReroll.Host;

/// The port's own words for the King when the player has a keyboard (KingLines). Ours, not REROLL's: they
/// need a native speaker's eye in every language but English. Edit them here and nowhere else.
///
/// Five pages a language, in the place of REROLL's five about vibration (KG_O_TTR_007 to 011), so his faces
/// stay: smiling, smiling, excited, calm, calm. Each page may follow or precede REROLL's, as the player can pick
/// up a controller at any time, so each must make sense alone.
/// Pages 4 and 5 are one sentence, as REROLL's are ("if you say so," / "then you can turn it off with..."): page
/// 4 ends with an "if" and a comma, page 5 is the "then". Either half may be REROLL's, so page 4 is about wanting
/// vibration, and both speak to the player.
/// - At most three lines a page, two in Japanese, and about 40 letters a line.
/// - {^4} is a pause (more is longer), {#7} pink, {#4} yellow, {#0} white again.
/// - Page 1 continues REROLL's page before it. In every language but Japanese it opens with REROLL's own
///   "but first" line, taken from the player's copy; only the line after it is here.
public static class KingLinesText
{
    public const int Pages = 5;

    /// By REROLL's language number: Japanese, English, French, German, Italian, Spanish.
    public static readonly string[][] Keyboard =
    {
        new[]
        {
            "ソレハ {#7}キーボード{#0} ナノ？",
            "チイサイ ボタンガ、{^4}\nイッパイ、イッパイ。",
            "ゼンブ オシチャッタ！{^4}\nモウ、サイコー！",
            "デモ、{^4}キーボードハ フルエナイノ。\nブルブルシタクナッタラ、",
            "{#4}コントローラー{#0} ヲ\nツナイデクダサイ。",
        },
        new[]
        {
            "{&s}is that a {#7}keyboard{#0} We see?",
            "So many little buttons.",
            "We pressed every one! {^4}\nIt was glorious!",
            "But a keyboard does not shake. {^4}\nNot even for Us. {^4}\nIf you would like some shaking,{^4}",
            "then connect a {#4}controller{#0}.",
        },
        new[]
        {
            "{&s}est-ce un {#7}clavier{#0} que Nous voyons\u00a0?",
            "Tant de petites touches.",
            "Nous avons appuyé sur toutes\u00a0! {^4}\nC'était grandiose\u00a0!",
            "Mais un clavier, ça ne vibre pas. {^4}\nPas même pour Nous. {^4}\nSi vous voulez des vibrations,{^4}",
            "alors branchez une {#4}manette{#0}.",
        },
        new[]
        {
            "{&s}Sehen wir da eine {#7}Tastatur{#0}?",
            "So viele kleine Tasten.",
            "Wir haben jede einzelne gedrückt! {^4}\nEs war herrlich!",
            "Aber eine Tastatur vibriert nicht. {^4}\nNicht einmal für uns. {^4}\nWenn du gern gerüttelt wirst,{^4}",
            "dann schließ einen {#4}Controller{#0} an.",
        },
        new[]
        {
            "{&s}è una {#7}tastiera{#0} quella che vediamo?",
            "Quanti piccoli tasti.",
            "Li abbiamo premuti tutti! {^4}\nÈ stato magnifico!",
            "Ma una tastiera non vibra. {^4}\nNemmeno per Noi. {^4}\nSe desideri qualche scossone,{^4}",
            "allora collega un {#4}controller{#0}.",
        },
        new[]
        {
            "{&s}¿eso que vemos es un {#7}teclado{#0}?",
            "Cuántas teclas pequeñitas.",
            "¡Las hemos pulsado todas! {^4}\n¡Ha sido glorioso!",
            "Pero un teclado no vibra. {^4}\nNi siquiera por nosotros. {^4}\nSi quieres algún temblor,{^4}",
            "conecta un {#4}mando{#0}.",
        },
    };
}
