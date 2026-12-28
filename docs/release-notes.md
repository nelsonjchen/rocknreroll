# Release notes

Rock and Reroll for Katamari Damacy is a personal fan project, provided as is,
with no promise of fixes or support. It is not affiliated with or endorsed by
Bandai Namco. Most of the code was written by AI coding agents (Anthropic's
Claude and OpenAI's GPT models) under one person's direction. It is checked by
testing, not by line-by-line human review. More in the [README](../README.md).

## 0.1.1 (alpha), December 2026

The game is the same as in 0.1.0.

- **The Mac app now allows macOS 15 and 26 too.** 0.1.0 asked for macOS 27, because that is
  the version we test on. We have not tried older ones yet: if it works or fails on yours,
  [tell us](https://github.com/nelsonjchen/rocknreroll/issues).
- Your saves, settings and converted game data stay as they are.
- The license has an additional permission for two of Microsoft's .NET files in the
  Windows app. The [README](../README.md#license) has the words.

## 0.1.0 (alpha), December 2026

The first release. [Download it here](https://github.com/nelsonjchen/rocknreroll/releases).

This is what you get compared with REROLL on a PC. Setup lets you pick one of two
presets. **Chef's choice**, the recommended one, has everything listed here.
**Original REROLL** stays closer to the PC game: it leaves out the parts listed
under "Chef's choice".

"The bird's options" are REROLL's own options screen, at the bird on the Prince's planet.

### New

Chef's choice (most of it has a switch in Settings):

- Smooth motion. REROLL moves everything 30 times a second. Rock and Reroll also draws the steps in between, up to 60 frames a second.
- Autosave when you come back to the Prince's planet. At the next start, the title continues your last game after three seconds. Move to choose another save. If all three slots are full, a new game is autosaved only after you save it once yourself.
- A quick menu on the Prince's planet and the Earth (Select/Back, or the key shown on screen). Pick a place you have unlocked, and the Prince goes there. The Space Mushroom (2 players) is not in it.
- Retry on the pause screen (Select/Back too) starts the level again. A new game's first level and 2-player games have no Retry.
- A Tutorial row in the bird's options, to play the first tutorial again.
- Every connected controller moves the Prince. In REROLL only one does. In 2-player games each player still has their own.
- The game pauses when your controller loses its connection during a level.
- Esc pauses a level.
- Button symbols have PlayStation's and Xbox's colors.
- If one of the King's lines waits for you for a few seconds, the button that moves it on appears in his speech bubble, until you have moved on three lines.
- After a 2-player game, the King's comment fits the lead. In REROLL, any lead over 2 cm gets the comment for a huge win.
- Levels, the King's talk, the Collection and the credits fill 16:10 and 4:3 screens. REROLL shows black bars there. Films still have them.
- A text that is a little too long for its place is drawn a little smaller, and whole.
- The title plays its music and sounds at the volumes of your last game. In REROLL it is always at full volume.
- In a new game, the first level plays WANDA WANDA, as on the US PS2. REROLL plays You Are Smart there.
- If you play with the keyboard, the King's first talk is about the keyboard, not a controller's vibration. Those lines are ours, not REROLL's.

Both presets:

- The katamari's shadow follows the ground, as on the PS2.
- Things far away are softly blurred, as on the PS2, but not in 2-player games. To turn it off, open the bird's options, then Display Settings → Depth of Field.
- The tutorial also has pictures of the DualSense and the Switch Pro Controller. REROLL shows a PS4 or Xbox controller instead.
- With the US PS2 disc, you can add the US English dub, pickup voices and size signs.

### REROLL problems fixed

Both presets:

- REROLL can miss Start when you skip through the results. Here one press is enough.

Chef's choice:

- REROLL's window can't be dragged to a new size, and its options offer only 16:9 sizes. Here you can drag the window to nearly any size and shape, and the game fills it from 4:3 to 32:9.
- The Earth on the Prince's planet turns smoothly, not in small jerks.
- REROLL never plays Que Sera Sera in the Eternal levels or 2-player games. Here it can come up.
- When you play the bear or cow level (Ursa Major, Taurus) again right after a catch, REROLL lets you win by waiting for the time to run out. Here you have to catch one again.
- In the same two levels, the first bear or cow you catch counts. In REROLL, a smaller one touched just after it can count instead.
- In REROLL, an extra press of Start can make the King's next talk about your size disappear. Here he still talks.
- On the result screen, one press of Start can end two of the King's comments in REROLL. Here it ends one.
- With Simple controls, if you look around in the middle of a Charge'n'Roll, REROLL's Prince can dash off by himself afterwards. Here he doesn't.
- If you roll up a cousin or a royal present while the King is talking, REROLL leaves out what he says about it. In one-player levels here, he says it when he is done.
- In Make a Star 4, the King says the same words about cousin Jungle twice in a row in some of REROLL's languages. Here he says them once.
- After the first family film, REROLL shows "To be continued..." for a third of a second. Here it stays for a second, as after the others.
- The size on a save card and in the ending is the largest katamari you ever made into a star or stardust. In REROLL it goes down when a smaller star takes a bigger one's place, and a katamari made into stardust doesn't count.
- In one-player levels, if you reach the next size and lose it again within a second, REROLL doesn't open the next area when you are back at that size. Here it opens.
- If the katamari falls under the level's goal size and grows back, REROLL can leave out its glitter for the rest of the level. Here the glitter comes back.
- The King warns you once in a level when the katamari falls under the goal size. If that happens just as the view changes to a new size, REROLL counts the warning as given though he says nothing. Here he warns you the next time instead.
- In the last seconds of Make a Star 3, Make a Star 8 and Make the Moon, REROLL's picture goes on turning white after the katamari has fallen under the goal size. Here you can see to win the size back.
- In the last part of Make a Star 8, REROLL's look-around view can look straight through a wall in front of you. Here you see the wall.
- When you look around, REROLL hides the katamari, but the stars of a trophy you just rolled up stay in the air, and so does a thing that sticks to it just then. Here they are hidden too.
- The Anti-Aliasing option also smooths the Prince's planet, the title's Earth and the Prince's photos. REROLL leaves them as they are.
- The Vignette and SSAO options also change the Prince's planet. In REROLL they count only in levels.
- If you move REROLL's window to another screen, Resolution still lists the first screen's sizes. Here it lists those of the screen the window is on.
- REROLL turns Vibration off when no controller is connected, and leaves it off. Here it stays as you set it. If REROLL already turned it off in your save, turn it on again in the bird's options.
- In the playable credits, the Comoros have a flag that was replaced in 2001, as in the PS2 game before it. Here they have the one of March 2004, when that game came out.
- In 2-player games, REROLL's Vignette option darkens only the corners of player 1's half. Here it darkens both.
- In 2-player games, REROLL draws player 2's dust, splashes and bumps as large as player 1's katamari makes them, and shows no stars when a katamari reaches a new size until someone has paused. Here each player's are the right size, and the stars show from the start.
- Fly away from the Space Mushroom and back: in REROLL, confirm can take the cousin of your last visit, though the screen shows none. Here you choose again.
- If you press Cancel in the Moon's Sound Library before you play a song, REROLL's Hoshino family sways in silence. Here they stand still.
- On the results of the bear and cow levels, REROLL's long names start outside their window. Here they fit.
- Click Yes, change to No with the arrow keys, press Enter: REROLL still takes Yes. Here Enter takes the answer that is lit, in questions, save slots and lists.
- In the crown level (Corona Borealis), a crown that you lose and roll up again with the thing it sits on counts again. In REROLL it doesn't.
- Some effects, such as the burst for a combo or the Prince's fall at Game Over, run too fast in REROLL above 60 frames a second and too slow below. Here they always take the same time.
- If you swap the keys for looking around and jumping, your look key opens the look-around view in REROLL but doesn't close it. Here it closes it too.
- In the Collection, when a thing with a set of its own is lit, REROLL opens that set wherever you click. Here you click the thing itself, so the arrows and the other things can be clicked too.
- If you leave an area in Locations while you hold a direction, REROLL opens it at another place the next time. Here it opens at the first.
- In View Constellations, the sky starts to turn when you do nothing for ten seconds, and in REROLL the mouse can't stop it. Here it can.
- Answer No to "Quit Game?" and press L1 or R1 at the same moment: in REROLL, nothing on the Prince's planet can be chosen after that. Here it can.
- Two quick presses on a question of the save and load pages can also press what is behind it in REROLL. Here they don't.
- If you answer No at the North Star just after you let go of the sticks, REROLL's Prince can go on turning on the spot. Here he stands still.
- In the Collection's menu, Locations, Size Chart and Photo Album, a click takes what is under the pointer. In REROLL it can take what the Prince's hand is still passing over.
- When all 12 places of the Photo Album are taken, REROLL doesn't let you put a new photo back once you have picked it up. Here Cancel puts it back.
- If you close REROLL's Presents while they turn, the next time can show two large pictures or the wrong present. Here it doesn't.
- If you change the keyboard layout while REROLL runs and then choose keys, they are other keys at the next start. Here they stay the same.
- On Windows, REROLL takes AltGr for the left Ctrl key. Here AltGr is a key of its own, and you can assign it.
- If REROLL can't save its options (a full disk, for example), the options page doesn't close. Here it closes.
- With Simple controls, REROLL's tutorial shows keyboard keys that mostly do something else. Here it shows keys that work.
- If you quit REROLL on the bird's options or Display Settings, it forgets what you changed there. Here it is kept. Control Type and Vibration belong to your save, so for those two Autosave has to be on.
- REROLL's Locations lists say you haven't caught the Crayon Box, the Toolbox or the Shogi Table until you have all the things in it. Here they show it as soon as you catch it.
- If no game is saved yet, REROLL ignores a click on Save. Here it opens the slots.
- At the start of one 2-player level, REROLL's pause screen doesn't say who leads. Here it does. When the lead is too small to compare with anything, it shows no comparison instead of an old one.
- The King says 1.5m or 1,5m, whichever your computer's number format uses, and Make a Star 5 shows the same. In REROLL he always says 1.5m.
- In the credits' list of countries, Guyana and the Central African Republic have their own names. The first game's USA version called them Ghana and Africa, and REROLL still does. In German, REROLL gives Turkey the name of the bird; here it is the country's. The list itself stays as it is.
- Some typing errors in REROLL's texts are corrected, such as a missing bracket or a word that is there twice.
- When the game runs below 30 frames a second, REROLL's clock runs on faster than the katamari rolls. Here the two stay together.

### Known problems

- Now and then a single frame is slow, for example when the area changes or the katamari grows.
- Smooth motion leaves out sparkles and other effects on the katamari and the Prince: they still follow the two 30 times a second.
- At the start of some fast dashes, things on the katamari can still flicker for a moment.
- Setup and the Settings window are in English only. In the game, our own Japanese, French, German, Italian and Spanish texts have not been checked by a native speaker.
- We did most controller tests with simulated controllers, not real ones.
- In a very wide window, such as 21:9, the title has a black bar on its right side.

### Source code and licenses

- The complete source of this version, for its GPL and LGPL parts, is at
  <https://github.com/nelsonjchen/rocknreroll/tree/v0.1.1>. Its `cleanroll`
  submodule names the exact version of Cleanroll.
- Rock and Reroll is GPL-3.0-only and Cleanroll LGPL-3.0-only. The stand-in for Unity's
  C# interface (`csgame/Shim`) and the drawing code (`csgame/Host/Render`) are under MIT,
  except for files that name another license at the top. These two folders do not build
  without the GPL parts yet.
- The notices for other people's code are in the app: Settings → About → Licenses.

### Saves

- Each save keeps the one before it as a backup. If a save file is damaged, the game goes back to that backup.
- If another program holds a save file for a moment, or its drive is away, the game waits and loads the save when it can. It is not treated as damaged.
- If the drive with REROLL on it is away for a moment, a level that is loading waits for it, and pictures, sounds and music come back with it.
- If the settings file, `settings.json`, is too damaged to read (after an edit by hand, for example), Autosave stays off until you set it again in Settings. Until then, the Prince's planet says so each time you come there. The old file is kept as `settings.json.unreadable`. Autosave also waits, and says so, while the file can't be opened.
- Only one copy of the game runs at a time.
- [Where the save files are](builder-help.md#save-files), and what the extra files beside them are.

### Mac

- For Apple silicon Macs with macOS 15 or later (0.1.0: macOS 27). We test on macOS 27 only.
- First-run setup looks for REROLL where Mac Steam puts it. You can also choose or drop a copied REROLL game folder.
- Setup rebuilds the game from your copy. Keep that copy: the game reads its art, sound and films from it.
- Sound is on from the first start. To turn it off: Settings (⌘,) → Play → Sound.
- With one DualSense connected, by cable or Bluetooth, the game plays the Switch version's HD Rumble. It is on in both presets whenever REROLL's own Vibration option is on; that option turns all rumble off. With two DualSenses, or any other controller, you get REROLL's ordinary rumble. We have not yet tried this version with a real DualSense.
- Saves, settings, logs, and converted game data are in `~/Library/Application Support/Rock and Reroll`.
- Known problem: in our tests, Make the Moon ran below 60 fps at the picture size of a MacBook Pro in full screen.

### Windows

- The Windows version is far less polished than the Mac version and may not even run. We tried test builds of this version, made in the days before its release, on one PC: setup, the tutorial, the first level, the Prince's planet and autosave. Automatic tests did the playing. It needs Windows x64.
- The app comes as an installer, the `windows-x64-setup.exe` file, for your Windows user only and without an administrator. It keeps your saves and settings when it updates or uninstalls. Or take the `windows-x64.zip` file and unzip it. Neither is signed, so Windows may warn about an unknown publisher.
- First-run setup finds REROLL in Steam libraries.
- You can also choose or drop a copied REROLL game folder.
- Setup rebuilds the game from your copy; on the test PC that took a little over a minute. Keep REROLL installed: the game reads its art, sound and films from it.
- Sound is on from the first start. To turn it off: Settings (Ctrl+,) → Play → Sound.
- HD rumble is only on the Mac.
- Saves, settings, logs, and converted game data use `%APPDATA%\Rock and Reroll`.
- Known problem: on a 75, 144 or 165 Hz screen with V Sync on, motion can look slightly uneven ([why](windows-guide.md#screens-with-75-144-or-165-hz)).
- Known problem: opening the Tutorial and the Prince's planet can stutter once.
