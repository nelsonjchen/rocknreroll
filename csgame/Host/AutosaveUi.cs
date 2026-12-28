using System.Collections.Generic;
using System.Linq;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// What the player sees of autosave (SaveFlow), drawn on REROLL's own canvases
/// with its fonts and the turning flower of the house's SAVE button:
///
/// - Home Planet, after an autosave: the flower and "Autosaved" under the
///   planet's name, two seconds once the player has control, no sound. "Could
///   not autosave" stays there instead until a save works.
/// - The house's SAVE and LOAD cards: "Autosave" under the slot it writes to.
///   REROLL already starts the cursor on that slot. The title's save screen has
///   it over that slot's bubble when autoload is on.
/// - The first visit's save card (UIOujiStar.SaveLoadDescription), whose own
///   words say that unsaved progress is lost: the autosave words, only when a
///   slot has really been taken.
/// - "Quit Game?" (GameEnd2), whose words warn of the same: that quitting saves, only when it will.
///
/// With autosave off, every screen is REROLL's own.
public static class AutosaveUi
{
    // In REROLL's six languages (JP, EN, FR, DE, IT, ES). Drafts except the
    // English: they need a native reader's check. "Home Planet" is REROLL's own
    // word for it in each language (UI_SYS_282, UI_PRN_001).
    internal static readonly string[] MarkText = { "オートセーブ", "Autosave", "Sauvegarde auto", "Autospeichern", "Salvataggio auto", "Autoguardado" };
    internal static readonly string[] SavedText = { "オートセーブしました", "Autosaved", "Sauvegarde auto effectuée", "Automatisch gespeichert", "Salvato automaticamente", "Autoguardado completado" };
    internal static readonly string[] FailedText = { "オートセーブできませんでした", "Could not autosave", "Échec de la sauvegarde auto", "Autospeichern fehlgeschlagen", "Salvataggio auto non riuscito", "No se pudo autoguardar" };
    internal static readonly string[] CardSaves =
    {
        "王子星に戻ると、自動でセーブが行われます。",
        "The game saves by itself when you come back\nto Home Planet.",
        "Le jeu sauvegarde tout seul quand vous revenez\nsur votre planète d'origine.",
        "Das Spiel speichert von selbst, wenn du auf den\nHeimatplaneten zurückkehrst.",
        "Il gioco si salva da solo quando torni\nsul tuo pianeta.",
        "La partida se guarda automáticamente al volver\na tu Planeta natal.",
    };
    internal static readonly string[] CardHouse =
    {
        "おうちでも、いつでもセーブできます。",
        "You can also save at your house at any time.",
        "Votre maison permet aussi de sauvegarder à tout moment.",
        "Du kannst auch jederzeit in deinem Haus speichern.",
        "Puoi anche salvare a casa tua in qualsiasi momento.",
        "También puedes guardar en tu casa cuando quieras.",
    };
    internal static readonly string[] CardFlower =
    {
        "この花が出たら、セーブ完了です。",
        "This flower means it has saved.",
        "Cette fleur indique que la partie est sauvegardée.",
        "Diese Blume zeigt, dass gespeichert wurde.",
        "Questo fiore indica che il gioco è stato salvato.",
        "Esta flor indica que la partida se ha guardado.",
    };
    internal static readonly string[] QuitText =
    {
        "ゲームを終了すると、自動でセーブが行われます。",
        "Your progress is saved automatically when you quit.",
        "Votre progression est sauvegardée automatiquement\nquand vous quittez le jeu.",
        "Dein Fortschritt wird automatisch gespeichert,\nwenn du das Spiel beendest.",
        "I tuoi progressi vengono salvati automaticamente\nquando esci dal gioco.",
        "Tu progreso se guarda automáticamente\nal salir del juego.",
    };

    // Sizes and places are in REROLL's 1920 x 1080 canvas units.
    internal const int MarkSize = 28, SignSize = 26, FailedSize = 22;
    internal const float CardWidth = 1200f, CardIndent = 68f, FlowerGap = 12f, SignFlower = 36f;
    const float CardFlowerSize = 52f, MarkDrop = 98f, TitleMarkRise = 84f, SignDrop = 55f;
    // The failed sign's two lines fit between the planet's name and the comet around the little Earth.
    const float FailedSpacing = 0.55f, FailedDrop = 48f;
    const string MarkName = "Text_Autosave", SignName = "AutosaveSign";

    static string Words(string[] table) => OptionsPage.Pick(table, (int)SingletonMonoBehaviour<GlobalWork>.Instance.language);

    /// Every line drawn here with its size (JP, then the rest) and the width it has, for the font check.
    internal static IEnumerable<(string[] Table, int Asia, int Efigs, float Width)> PortText()
    {
        yield return (MarkText, MarkSize, MarkSize, 300f); // under a 210 wide card, nothing beside it
        yield return (SavedText, SignSize, SignSize, 620f);
        yield return (FailedText, FailedSize, FailedSize, 620f);
        yield return (CardSaves, 40, 36, CardWidth);
        yield return (CardHouse, 40, 36, CardWidth);
        yield return (CardFlower, 40, 36, CardWidth - CardIndent);
        yield return (QuitText, 32, 28, 1104f); // REROLL's own sizes there
    }

    /// The house's SAVE flower, turning as it does there (its UIRotator), from
    /// UI_OujiStar, which the Home Planet keeps open. The canvas draws it from a
    /// copy that suits the window's real pixels (Render.ReducedArt).
    static void AddFlower(U.Transform parent, U.Vector2 position, float size)
    {
        if (U.Object.FindObjectOfType<UIOujiStarSave>() is not { } house ||
            OptionsPage.Field<U.UI.Image>(house, "_image_saveSelected") is not { } original) return;
        var flower = ((U.GameObject)U.Object.Instantiate(original.gameObject, parent)).GetComponent<U.UI.Image>();
        flower.name = "Image_flower";
        flower.raycastTarget = false;
        flower.rectTransform.sizeDelta = new U.Vector2(size, size);
        flower.rectTransform.anchoredPosition = position;
        flower.gameObject.SetActive(true);
    }

    static U.UI.Text Copy(U.UI.Text text, U.Transform parent, string name)
    {
        var copy = (U.GameObject)U.Object.Instantiate(text.gameObject, parent);
        copy.name = name;
        var label = copy.GetComponent<U.UI.Text>();
        label.raycastTarget = false;
        return label;
    }

    /// UIOujiStar.SaveLoadDescription, before it shows the card.
    public static void Card(U.GameObject card)
    {
        if (SaveFlow.AutosaveSlot < 0 || SaveFlow.AutosaveFailed || card == null) return;
        var saves = card.transform.Find("Text")?.GetComponent<U.UI.Text>();
        var house = card.transform.Find("Text (1)")?.GetComponent<U.UI.Text>();
        if (saves == null || house == null) return;
        foreach (var text in new[] { saves, house })
            if (text.GetComponent<UITextLocalizer>() is { } localizer) U.Object.DestroyImmediate(localizer);
        saves.text = Words(CardSaves);
        house.text = Words(CardHouse);

        var flower = Copy(house, card.transform, "Text_flower");
        flower.text = Words(CardFlower);
        var place = house.rectTransform.anchoredPosition;
        flower.rectTransform.sizeDelta = new U.Vector2(CardWidth - CardIndent, house.rectTransform.sizeDelta.y);
        flower.rectTransform.anchoredPosition = place + new U.Vector2(CardIndent / 2f, -90f);
        AddFlower(card.transform, new U.Vector2(place.x - CardWidth / 2f + CardFlowerSize / 2f, place.y - 60f), CardFlowerSize);
    }

    /// SaveFlow: "Quit Game?" has opened. Its warning becomes QuitWords' to change.
    internal static void QuitQuestion()
    {
        foreach (var root in U.SceneManagement.SceneManager.GetSceneByName("GameEnd2").GetRootGameObjects())
            foreach (var words in root.GetComponentsInChildren<UITextLocalizer>(true))
                if (OptionsPage.Field<string>(words, "textID") == QuitWords.Warning) words.gameObject.AddComponent<QuitWords>();
    }

    internal static string QuitPromise => Words(QuitText);

    // The house's cards while they are open.
    static U.UI.Text openDescription;
    static U.GameObject[] openCards;

    /// The Settings panel closed: Autosave may have been changed in it, over the open cards.
    internal static void Resumed() { if (openDescription != null) Mark(openDescription, openCards); }

    /// SaveSlotSelector: the cards show their dates.
    public static void Mark(U.UI.Text description, U.GameObject[] cards)
    {
        HideMark(description);
        (openDescription, openCards) = (description, cards);
        int slot = SaveFlow.AutosaveSlot;
        if (slot < 0) return;
        var parent = description.transform.parent;
        var mark = parent.Find(MarkName)?.GetComponent<U.UI.Text>();
        if (mark == null)
        {
            mark = Copy(description, parent, MarkName);
            mark.fontSize = MarkSize;
        }
        mark.text = Words(MarkText);
        mark.rectTransform.anchoredPosition = ((U.RectTransform)cards[slot].transform).anchoredPosition - new U.Vector2(0f, MarkDrop);
        mark.gameObject.SetActive(true);
    }

    /// The title's save screen (AutoloadTitle): the same word over the bubble autosave
    /// writes to. It comes and goes with the bubble.
    internal static void MarkTitle(U.UI.Text label, U.UI.Image[] bubbles)
    {
        foreach (var other in bubbles)
            if (other.transform.Find(MarkName) is { } old) U.Object.DestroyImmediate(old.gameObject);
        int slot = Platform.GameSettings.Autosave ? SaveFlow.LastGame : -1;
        if (slot < 0) return;
        var bubble = bubbles[slot];
        var mark = Copy(label, bubble.transform, MarkName);
        if (mark.GetComponent<UITextLocalizer>() is { } localizer) U.Object.DestroyImmediate(localizer);
        mark.alignment = U.TextAnchor.MiddleCenter;
        mark.fontSize = MarkSize;
        mark.text = Words(MarkText);
        mark.rectTransform.sizeDelta = new U.Vector2(300f, mark.rectTransform.sizeDelta.y);
        // The bubble is REROLL's speech bubble upside down.
        mark.rectTransform.rotation = bubble.canvas.transform.rotation;
        mark.rectTransform.anchoredPosition = U.Quaternion.Inverse(bubble.rectTransform.localRotation) * new U.Vector3(0f, TitleMarkRise, 0f);
        mark.gameObject.SetActive(true);
    }

    public static void HideMark(U.UI.Text description)
    {
        (openDescription, openCards) = (null, null);
        if (description.transform.parent.Find(MarkName) is { } mark) mark.gameObject.SetActive(false);
    }

    /// SaveFlow: an autosave was written, or could not be. The sign lives on the
    /// planets' own canvas, so it costs nothing elsewhere.
    internal static void Report()
    {
        var scene = U.SceneManagement.SceneManager.GetSceneByName("UI_MainMenu");
        if (!scene.IsValid()) return;
        var roots = scene.GetRootGameObjects();
        // Inactive ones too: the first visit's talk switches the planet off.
        T Find<T>() where T : U.Component => roots.Select(root => root.GetComponentInChildren<T>(true)).FirstOrDefault(found => found != null);
        if (Find<StartsMover>() is not { } mover || Find<UICommon>() is not { } common ||
            OptionsPage.Field<U.UI.Text>(common, "_text_title") is not { } title) return;
        var parent = title.transform.parent;
        if (parent.Find(SignName) is { } old) U.Object.DestroyImmediate(old.gameObject);
        var text = Copy(title, parent, SignName);
        text.text = "";
        text.fontSize = SignSize;
        text.color = U.Color.white;
        text.rectTransform.anchoredPosition = title.rectTransform.anchoredPosition - new U.Vector2(0f, SignDrop);
        var shadow = text.gameObject.AddComponent<U.UI.Shadow>();
        shadow.effectColor = U.Color.black;
        shadow.effectDistance = new U.Vector2(2f, -3f);
        var sign = text.gameObject.AddComponent<AutosaveSign>();
        (sign.Title, sign.Mover, sign.Failed) = (title, mover, SaveFlow.AutosaveFailed);
    }

    /// The sign's words, right-aligned under the planet's name, and the flower
    /// before them. A failed autosave has no flower (the flower means it has saved) and says why.
    internal static void ShowSign(U.UI.Text text, bool saved)
    {
        text.text = saved ? Words(SavedText) : Words(FailedText) + "\n" + SaveTrouble.Reason;
        if (!saved)
        {
            text.fontSize = FailedSize;
            text.lineSpacing = FailedSpacing;
            text.rectTransform.anchoredPosition += new U.Vector2(0f, SignDrop - FailedDrop);
        }
        if (saved)
            AddFlower(text.transform, new U.Vector2(text.rectTransform.rect.width / 2f - text.preferredWidth - FlowerGap - SignFlower / 2f, 0f), SignFlower);
    }
}

/// The autosave sign: waits until the player has control of the Prince on the
/// Home Planet (not over the King, the save card or the fade in), then turns
/// for two seconds and fades. A failure stays under the planet's name, on every
/// planet, until a save works.
public sealed class AutosaveSign : U.MonoBehaviour
{
    const float Shown = 2f, Fade = 0.4f;

    internal U.UI.Text Title;
    internal StartsMover Mover;
    internal bool Failed;
    Fade2D fadeIn;
    U.CanvasGroup group;
    float age;

    void Start() => fadeIn = OptionsPage.Field<Fade2D>(Mover, "_fade2D");

    void Update()
    {
        // Saved by hand since, or autosave turned off.
        if (Failed != SaveFlow.AutosaveFailed) { Remove(); return; }
        if (group == null)
        {
            if (!Mover.PortCanTravel || fadeIn != null && !fadeIn.IsEnd()) return;
            // Back on the Space Mushroom after a VS game: the sign belongs to the Home Planet.
            if (!Failed && !OnHomePlanet) { Remove(); return; }
            group = gameObject.AddComponent<U.CanvasGroup>();
            AutosaveUi.ShowSign(GetComponent<U.UI.Text>(), !Failed);
        }
        float alpha = Title.text.Length > 0 ? 1f : 0f; // no name while flying
        if (!Failed)
        {
            age += U.Time.deltaTime;
            if (!OnHomePlanet) age = U.Mathf.Max(age, Shown); // flying off: fade now
            if (age >= Shown + Fade) { Remove(); return; }
            alpha *= U.Mathf.Clamp01((Shown + Fade - age) / Fade);
        }
        group.alpha = alpha;
    }

    bool OnHomePlanet => Mover.PortStarKind == StartsMover.STAR_KIND.OUJI_STAR;

    void Remove() => U.Object.Destroy(gameObject);
}

/// The sentence under "Quit Game?". REROLL's warning, which is wrong when quitting saves: then it says that. Settings
/// can turn Autosave on and off over the open question, and a save on its way can fail.
public sealed class QuitWords : U.MonoBehaviour
{
    internal const string Warning = "UI_SYS_283";
    (int, bool, bool, bool)? seen;

    void Update()
    {
        bool writing = SaveFlow.StillWriting(); // first: it may note the end of one
        var now = (SaveFlow.AutosaveSlot, Platform.GameSettings.Autosave && !SaveFlow.AutosaveFailed, writing, SaveFlow.Stuck);
        if (seen == now) return;
        seen = now;
        var work = SingletonMonoBehaviour<GlobalWork>.Instance;
        GetComponent<U.UI.Text>().text = SaveFlow.SavesOnQuit ? AutosaveUi.QuitPromise : work.localKingText.GetLocaliseText(Warning, (int)work.language);
    }
}
