# Setup screen help

The first time you open Rock and Reroll, its setup screen builds the game
from your REROLL files. It runs again by itself when your REROLL copy or the
app changes. You can open it any time from **Settings → Advanced → Run setup again**
(⌘, on a Mac, Ctrl+, on Windows, or the options row on the Prince's planet).

The setup screen works with the mouse, the keyboard or a controller.

## Steps

1. **Welcome.**
2. **Find REROLL.** Setup looks where Mac Steam's `download_depot` puts the
   files and, on Windows, in your Steam libraries. You can also drop the game
   folder onto the window or choose it. It checks the game code's hash and
   refuses versions it doesn't know. If nothing is found on a Mac, it shows the steps
   in [Get REROLL with Mac Steam](get-reroll-with-mac-steam.md). On Windows, it asks you
   to install REROLL with Steam or to choose its folder.
3. **US PS2 disc** (optional). Add an `.iso` image of the US Katamari Damacy
   disc (SLUS-21008) or put the disc in a USB DVD drive. Setup checks it is
   that disc. It unlocks the US family dub, pickup voices and the "over 10 cm"
   signs. Skip it if you don't have one; you can add it
   later.
4. **Preset.**
   - **Chef's choice** (recommended): REROLL with this project's improvements,
     autosave and autoload, and the US pieces if you added a disc.
   - **Original REROLL**: close to REROLL as it shipped.

   The [release notes](release-notes.md) list what each one has.

   If you change single settings later, **Preset** in Settings shows **Custom**.
5. **Build.** Setup decompiles your copy's game code, applies this
   project's edits, compiles it and converts the game data. It shows each
   stage. If you quit, it carries on where it stopped next time. Keep the US disc
   where it is until its step is done. If you quit during that step, the game is
   ready without the extras; go on with the disc in Settings → US disc extras.

   If everything is already converted, setup keeps it. If something in the game
   is missing or wrong, press **Rebuild everything** on this page. While the game
   is open, the button says **Rebuild at the next start**. Saves,
   settings and the US disc extras stay.
6. **Play.** The game has sound from the first start. You can turn it off (below).

## Turn the sound off or on

Sound is on from the first start, with either preset. The switch is here:

- **Settings** (⌘, on a Mac, Ctrl+, on Windows) → **Play** → **Sound**.
- In the game: on the Prince's planet, the bird's options → **Rock and Reroll**, or
  Settings on the pause screen of a mission. Then **Play** → **Sound**.

It applies at once, and the app remembers it.

## Where things go

Everything setup makes, plus saves, settings and logs, is in
`~/Library/Application Support/Rock and Reroll` on a Mac and
`%APPDATA%\Rock and Reroll` on Windows. Delete that folder to remove it all, your saves too.
Setup never changes your REROLL files.

**Keep the REROLL folder** (about 3 GB; on Windows, keep REROLL installed). The
game reads its art, sound and films from it each time. If you move, rename or
delete it, setup opens instead of the game and asks where it is.
If its files change, after a mod or a Steam update for example, setup opens at the
next start and converts them again. If the game code itself changed, setup refuses that
copy: see "Unsupported version" [below](#problems).

## Save files

The saves are in `reroll/Saved/SaveGames/local/Save` inside the folder named above.
`saveDataONE`, `saveDataTWO` and `saveDataTHREE` are save slots 1 to 3. Quit the
game before you copy anything there.

- `.bak` files are the game's own backups: the save before the last one. If you remove only
  `saveDataONE`, the game brings that older save back. To empty slot 1, move both
  `saveDataONE` and `saveDataONE.bak` out of the folder.
- A file with `.kept-` in its name is a save that the game found in a slot but did
  not use, because it went back to its own backup, for example. The game never
  deletes these files. If you don't need them, you can.
- REROLL on a PC uses the same file names. In our tests, a REROLL save copied into
  the same slot here loaded, as long as Rock and Reroll had never saved to that slot,
  or both files had been moved out to empty it, as above.
  Copy only the `saveData` file, not REROLL's `systemData`.
  Don't copy one over a save made here: the game may set the copy aside as a `.kept-`
  file instead.

## Problems

- **"Unsupported version"**: setup builds only from the REROLL version it was made for, and
  this copy's game code is another one. If Steam just updated REROLL, downloading it again
  doesn't help: look for a newer Rock and Reroll, or choose a copy of the version it
  knows. If the files were modified or damaged, download them again.
- **"Rock and Reroll is already open"**: only one copy runs at a time, so that two
  can't save over each other's game. Quit the other one first.
- **"This copy is incomplete"**: REROLL files are missing or cut short. Let Steam
  finish, or download REROLL again.
- **"This copy may be unfinished"**: a REROLL file has a long blank part. Usually the
  download stopped early, so download it again. If you changed the file yourself, as
  in a modded copy, press **Use it anyway**.
- **"Files are missing from your copy of REROLL, or cut short"**: the game plays its films
  and sound from your copy. Setup opens at each start until the files are back. **Back to
  game** still plays, without what is missing.
- **macOS doesn't let the app read the disc**: allow it in System Settings → Privacy &
  Security → Files and Folders, then choose the disc again.
- **"This isn't the US Katamari Damacy disc"**: only the US release
  (SLUS-21008) is supported.
- **A build stage fails**: the stage shows ✗ and the reason. A failed US disc
  stage leaves the rest of the game playable.

Please don't post or ask for game files, converted data or links to them in
issues. Such issues are closed and deleted.
