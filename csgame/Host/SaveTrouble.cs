using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using MyGame;
using UnityEngine.Events;
using Slot = SaveManager2.Slot;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// What the player sees when a save file can't be opened, or a save can't be
/// written, on REROLL's own cards and dialogs:
///
/// - A slot whose file can't be opened (another program holds it, wrong
///   permissions) says "can't load" where REROLL says "no data". Choosing it
///   says why, and it is never written. Once every file opens again, the
///   title's and the house's cards show the games by themselves.
/// - A save that failed says why (disk full, folder not writable, a file that
///   is locked or can't be opened): the house's dialog, and the autosave sign.
public static class SaveTrouble
{
    // In REROLL's six languages (JP, EN, FR, DE, IT, ES). Drafts except the English: they need a
    // native reader's check. "Unable to load m file." and the questions are REROLL's own words.
    internal static readonly string[] CardText = { "読めません", "can't load", "illisible", "Unlesbar", "illeggibile", "ilegible" };
    internal static readonly string[] HeldText =
    {
        "ロックされているか、ほかのアプリが使用中です。",
        "It is locked or already in use.",
        "Il est verrouillé ou déjà utilisé.",
        "Sie ist gesperrt oder wird gerade benutzt.",
        "È bloccato o già in uso.",
        "Está bloqueado o ya en uso.",
    };
    internal static readonly string[] KeptText =
    {
        "データはそのまま残っています。",
        "The file has not been changed.",
        "Le fichier n'a pas été modifié.",
        "Die Datei wurde nicht verändert.",
        "Il file non è stato modificato.",
        "El archivo no se ha modificado.",
    };
    internal static readonly string[] FailedText =
    {
        "セーブできませんでした。",
        "Could not save.",
        "Échec de la sauvegarde.",
        "Speichern fehlgeschlagen.",
        "Salvataggio non riuscito.",
        "No se pudo guardar.",
    };
    internal static readonly string[] FullText =
    {
        "ディスクの空き容量が足りません。",
        "The disk is full.",
        "Le disque est plein.",
        "Der Datenträger ist voll.",
        "Il disco è pieno.",
        "El disco está lleno.",
    };
    internal static readonly string[] FolderText =
    {
        "セーブフォルダーに書き込めません。",
        "The save folder can't be written to.",
        "Le dossier de sauvegarde est protégé.",
        "Der Speicherordner ist schreibgeschützt.",
        "La cartella dei salvataggi è protetta.",
        "La carpeta de guardado está protegida.",
    };
    internal static readonly string[] FileText =
    {
        "セーブファイルがロック中か使用中です。",
        "A save file is locked or already in use.",
        "Sauvegarde verrouillée ou déjà utilisée.",
        "Speicherdatei gesperrt oder in Gebrauch.",
        "Un salvataggio è bloccato o già in uso.",
        "Un guardado está bloqueado o ya en uso.",
    };
    // The autosave sign only: the settings are lost, and Autosave may have been off (GameSettings.AutosaveHeld). In the
    // past tense: it also shows in later launches, when there is a new file that can be read.
    internal static readonly string[] SettingsText =
    {
        "settings.jsonを読み込めませんでした。",
        "settings.json couldn't be read.",
        "settings.json était illisible.",
        "settings.json war nicht lesbar.",
        "settings.json era illeggibile.",
        "settings.json era ilegible.",
    };
    internal static readonly string[] LaterText =
    {
        "このまま遊んで、あとでセーブできます。",
        "You can keep playing and save later.",
        "Continuez à jouer et sauvegardez plus tard.",
        "Spiele weiter und speichere später.",
        "Continua a giocare e salva più tardi.",
        "Sigue jugando y guarda más tarde.",
    };

    // REROLL's 1920 x 1080 canvas units: a slot's card, and the dialogs' text.
    internal const int CardSize = 32, DialogSize = 32;
    internal const float CardWidth = 180f, DialogWidth = 800f;

    /// Every line written here, with its size and the width it has, for the font check.
    internal static IEnumerable<(string[] Table, int Size, float Width)> PortText()
    {
        yield return (CardText, CardSize, CardWidth);
        foreach (var table in new[] { HeldText, KeptText, FailedText, FullText, FolderText, FileText, LaterText }) yield return (table, DialogSize, DialogWidth);
        foreach (var table in new[] { FullText, FolderText, FileText, SettingsText }) yield return (table, AutosaveUi.FailedSize, 620f);
    }

    // REROLL's pictures of the letters, spaced as in its own dialogs.
    static readonly string[] Letters = { " <sprite=\"Sprite Packer\" index=2> ", "<sprite=\"Sprite Packer\" index=1>", " <sprite=\"Sprite Packer\" index=0> " };

    static int Language => (int)SingletonMonoBehaviour<GlobalWork>.Instance.language;
    static string Words(string[] table) => OptionsPage.Pick(table, Language);
    static string Reroll(string id) => SingletonMonoBehaviour<GlobalWork>.Instance.localKingText.GetLocaliseText(id, Language);

    /// "Unable to load m file." and why, or only that when the file is gone. The first sentence is the one REROLL's damaged-save dialog starts with.
    static string Unable(Slot slot)
    {
        bool there = File.Exists(SafeSave.SlotPath(slot));
        var text = string.Format(FirstSentence(Reroll("UI_SYS_288")), Letters[(int)slot]);
        if (SafeSave.IsAway(slot)) return text + "\n" + Words(KeptText); // neither locked nor in use
        if (SafeSave.CantOpen(slot) || there && SafeSave.CantOpenSystem) return text + "\n" + Words(HeldText) + "\n" + Words(KeptText);
        return there ? text + "\n" + Words(KeptText) : text;
    }

    internal static string FirstSentence(string text) => text[..(text.IndexOfAny(new[] { '.', '。' }) + 1)] is { Length: > 0 } first ? first : text;

    // ---- a save that can't be opened ----

    static float nextLook;

    /// About once a second: true when every save file can be opened again after one couldn't.
    public static bool Recovered()
    {
        if (U.Time.realtimeSinceStartup < nextLook && nextLook - U.Time.realtimeSinceStartup <= 1f) return false;
        nextLook = U.Time.realtimeSinceStartup + 1f;
        return SafeSave.Recover();
    }

    /// Title2Manager: a letter whose save didn't load.
    public static void Card(Title2Manager title, U.UI.Text noData, Slot slot)
    {
        bool closed = SafeSave.IsUnavailable(slot);
        shownClosed = closed ? shownClosed | 1 << (int)slot : shownClosed & ~(1 << (int)slot);
        // REROLL's own component writes "no data" when the card first shows.
        if (closed && noData.GetComponent<UITextLocalizer>() is { } localizer) U.Object.DestroyImmediate(localizer);
        if (noData.GetComponent<UITextLocalizer>() == null) noData.text = CardWords(slot);
        if (closed && title.GetComponent<SaveWatch>() == null) title.gameObject.AddComponent<SaveWatch>().Title = title;
    }

    static int shownClosed;

    /// Its title card says "can't load", or would now.
    public static bool Closed(Slot slot) => slot < Slot.MAX && ((shownClosed & 1 << (int)slot) != 0 || SafeSave.IsUnavailable(slot));

    /// What a card without a game says.
    public static string CardWords(Slot slot) => SafeSave.IsUnavailable(slot) ? Words(CardText) : Reroll("UI_SYS_010");

    /// Title2Manager.ShowDialog, rolling into a letter without a game: REROLL's "Start a new game?".
    /// For one that can't be loaded now, its dialog says so first, and the answer starts at "No".
    /// A new game leaves that file alone (SaveFlow.FirstEmptySlot).
    public static void AskNewGame(Title2Manager title, Slot slot, UIDialogOne notice, UIDialogYesNo question)
    {
        if (Closed(slot)) title.StartCoroutine(Tell(title, slot, notice, question));
        else question.gameObject.SetActive(true);
    }

    static IEnumerator Tell(Title2Manager title, Slot slot, UIDialogOne notice, UIDialogYesNo question)
    {
        notice.textMP_description.text = Unable(slot);
        notice._eventYes.RemoveAllListeners();
        notice._eventCancel.RemoveAllListeners();
        var guide = OptionsPage.Field<U.GameObject>(title, "_go_dialogGuide"); // the question's; the notice has its own
        guide.SetActive(false);
        notice.gameObject.SetActive(true);
        while (notice.gameObject.activeSelf) yield return null;
        guide.SetActive(true);
        // As after REROLL's damaged-save dialog: the same press doesn't answer the question too.
        SingletonMonoBehaviour<InputController>.Instance.Pad().RequestClear();
        yield return null;
        question.selectedYes = false; // read when it shows
        question.gameObject.SetActive(true);
        question.selectedYes = true;
    }

    /// SaveSlotSelector, while the player is choosing: shows the slots again when a save file
    /// that couldn't be opened can be read now.
    public static bool ShowRecovered(UnityAction hideSlots, UnityAction showSlots)
    {
        if (!Recovered()) return false;
        hideSlots();
        showSlots();
        return true;
    }

    /// SaveSlotSelector: the player chose a slot to save to. True when its game can't be
    /// opened: the dialog says so and leads back to the slots.
    public static bool Refuse(Slot slot, UIOujiStarSave house, UnityAction hideSlots, UnityAction showSlots)
    {
        if (!SafeSave.CantOpen(slot)) return false;
        house.ShowDialog(Unable(slot), showSlots, showSlots);
        hideSlots();
        return true;
    }

    /// SaveSlotSelector: the slot chosen to load can't be read any more.
    public static void LoadFailed(Slot slot, UIOujiStarSave house) => house.ShowDialog(Unable(slot), house.Hide, house.Hide);

    // ---- a save that can't be written ----

    internal static string[] reason = FolderText;

    /// Why the last save failed.
    internal static string Reason => Words(reason);
    internal static string CouldNotSave => Words(FailedText) + "\n" + Words(reason) + "\n" + Words(LaterText);

    internal static void Failed(Exception e, Slot slot) =>
        reason = IsFull(e) ? FullText : SafeSave.IsAway(slot) ? FolderText : SafeSave.CouldNotReplace(e) || SafeSave.CantOpen(slot) || SafeSave.CantOpenSystem || SafeSave.IsLocked(slot) ? FileText : FolderText;

    /// ENOSPC and the quota's EDQUOT; ERROR_DISK_FULL and ERROR_HANDLE_DISK_FULL on Windows.
    static bool IsFull(Exception e) => e is IOException && (OperatingSystem.IsWindows()
        ? (e.HResult & 0xFFFF) is 112 or 39
        : e.HResult == 28 || e.HResult == (OperatingSystem.IsMacOS() ? 69 : 122));
}

/// The title's save screen with a save that can't be opened: shows its game once it can be.
public sealed class SaveWatch : U.MonoBehaviour
{
    internal Title2Manager Title;
    Title2Selector selector;
    CoroCoroController prince;
    U.GameObject notice, question;

    void Start()
    {
        selector = OptionsPage.Field<Title2Selector>(Title, "_title2Selector");
        prince = OptionsPage.Field<CoroCoroController>(Title, "_corocoro");
        notice = OptionsPage.Field<UIDialogOne>(Title, "_uiDialogOne").gameObject;
        question = OptionsPage.Field<UIDialogYesNo>(Title, "_uiDialogYesNo").gameObject;
    }

    void Update()
    {
        // Only while the player is choosing: rolling into a letter hides the other cards.
        if (!selector.isActiveAndEnabled || selector.PortRolling || prince.MovingSideway() || notice.activeInHierarchy || question.activeInHierarchy) return;
        if (!SaveTrouble.Recovered()) return;
        Title.PortShowSaves();
        AutoloadTitle.Resumed();
    }
}
