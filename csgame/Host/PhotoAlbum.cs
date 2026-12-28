using System;
using System.Reflection;
using MyGame;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// The photo album on the Prince's planet (MemoryScene).
public static class PhotoAlbum
{
    /// After a photo is thrown away nothing is held, so the prompt goes back
    /// to "Grab Photo". REROLL left it at "Drop Photo" until the next grab.
    public static void PromptGrab(U.UI.Text prompt, GlobalWork work)
        => prompt.text = work.localKingText.GetLocaliseText("UI_NIC_024", (int)work.language);

    /// The open album's photos, for the save as the window closes; null when there are none to save. One in the
    /// player's hand is in no place, and REROLL doesn't let the player leave then: it goes back to where the hand took
    /// one from, in a copy. A new photo's place isn't known, but only new ones left theirs empty.
    internal static SI_GAME Kept(MemoryScene album)
    {
        if (OptionsPage.Field<SI_GAME>(album, "_siGame") is not { } photos || OptionsPage.Field<U.UI.Image>(album, "_image_attachPhoto") is not { } hand) return null;
        if (!hand.enabled) return photos;
        const BindingFlags inside = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
        int Number(string name) => (int)typeof(MemoryScene).GetField(name, inside).GetValue(album);
        photos = (SI_GAME)typeof(MemoryScene).GetMethod("CopyPhotoOnly", inside).Invoke(null, new object[] { photos });
        int from = Number("_attachedPhotoIndex"), place = from >= 0 ? from : Array.IndexOf(photos.newPhotoSize, 0);
        var (pictures, dates, sizes) = from >= 0 ? (photos.memoryPhoto, photos.memoryPhotoDate, photos.memoryPhotoSize) : (photos.newPhoto, photos.newPhotoDate, photos.newPhotoSize);
        if (place < 0 || sizes[place] > 0 || OptionsPage.Field<byte[]>(album, "workPhoto") is not { } picture || OptionsPage.Field<char[]>(album, "workPhotoDate") is not { } date) return null;
        (pictures[place], dates[place], sizes[place]) = (picture, date, Number("workPhotoSize"));
        return photos;
    }

    /// The new photo in hand is the one that was taken from this place. In REROLL the place was gone, and with all 12
    /// of the album taken the only way on was to burn a photo. In Chef's choice Cancel puts it back. A photo of the
    /// album stays in hand, taken in exchange or grabbed there: also this one, once it was put in the album.
    public static bool GoesBack(MemoryPoint place, U.Sprite photo, U.UI.Image held)
        => RerollFixes.On && place != null && photo != null && held.enabled && held.sprite == photo;

    /// The sound of Cancel on this page, as the photo goes back.
    public static void PutBackSound()
        => SingletonMonoBehaviour<SoundController>.Instance.Play(SoundController.eChannel.SE, SoundData.eClipGroup.CommonBank, 0, false, 1f);

    /// The page greys "Back" out while a photo is in hand: not when it does something.
    public static void LightBack(MemoryPoint place, U.Sprite photo, U.UI.Image held, U.UI.Image button, U.UI.Text word)
    {
        if (GoesBack(place, photo, held)) button.color = word.color = U.Color.white;
    }
}
