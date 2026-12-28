using UnityEngine.EventSystems;

namespace KatamariReroll.Host;

/// REROLL's Yes/No questions with mouse and keyboard together. The mouse leaves the answer it was pressed on
/// selected in the EventSystem, where the arrow keys don't move it. Enter then pressed that answer too, so with No
/// lit it could say Yes: quit the game, write over a save, leave the mission; or make a Star with Create Stardust lit.
/// The save slots, the 2-player pause, the collection's pages and the options rows had the same fault. All of them
/// read Enter themselves and need no selection, so in Chef's choice nothing stays selected while one is open, as
/// REROLL's own bird does it after a click (KatamariPauseController). Clicks don't go by the selection. Original
/// REROLL keeps it. Not for the keyboard settings and the EULA: there the selection is what is lit.
public static class QuestionKeys
{
    /// Each frame that a question, list or options page is open. The EventSystem runs before the questions' scripts.
    public static void Tick()
    {
        if (RerollFixes.On && EventSystem.current is { } events && events.currentSelectedGameObject != null) events.SetSelectedGameObject(null);
    }
}
