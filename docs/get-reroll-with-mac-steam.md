# Get REROLL with Mac Steam

Rock and Reroll needs the Windows version of Katamari Damacy REROLL from Steam
(app 848350). Mac Steam can download the Windows files even though its
Library does not offer to install them. You need the Steam account that owns
the game. [Buy it on Steam](https://store.steampowered.com/app/848350/) if you
don't have it.

You do these steps in Steam yourself.

1. Open Steam and sign in with the account that owns REROLL.
2. Open Steam's console. Paste `steam://nav/console` into the address bar of
   Safari or another web browser (not the one inside Steam) and let it open Steam.
   Or run this in Terminal:

   ```sh
   open 'steam://nav/console'
   ```

3. In the console, enter:

   ```text
   download_depot 848350 848351
   ```

4. Wait until Steam prints that the download is complete and where it put
   the files. That should be one of these folders:

   ```text
   ~/Library/Application Support/Steam/Steam.AppBundle/Steam/Contents/MacOS/steamapps/content/app_848350/depot_848351/
   ~/Library/Application Support/Steam/steamapps/content/app_848350/depot_848351/
   ```

5. Go back to Rock and Reroll's setup screen. It looks in both folders by
   itself every few seconds. Press **Continue** when it says **Found your copy**.
   If Steam named another folder, or setup keeps waiting, press **Choose folder…**
   and choose the folder that Steam named. The Library folder is hidden: in the
   chooser, press ⇧⌘G and paste the path.

Keep that folder (about 3 GB) after setup. The game reads its art, sound and films
from it each time, and does not start without it.

The game has sound from the first start; you can
[turn it off](builder-help.md#turn-the-sound-off-or-on).

## Copy a Windows install instead

If REROLL is installed on a Windows PC, copy its game folder (the one with
`katamari.exe` and `katamari_Data`) to your Mac. In setup, go on to the
**Find REROLL** page. Drop that folder onto it, or choose it with **Choose folder…**.

## If something goes wrong

- **Steam's console doesn't open.** Make sure Steam is running and signed in,
  then try the `steam://nav/console` link again.
- **The console says the command is unknown.** Steam has changed its console.
  Copying a Windows install, as above, still works.
- **Setup says "Unsupported version".** Setup checks the game code's hash
  and builds only from the Steam release it was made for. If Steam just updated
  REROLL, downloading it again doesn't help: look for a newer Rock and Reroll, or
  choose a copy of the version it knows. If the files were modified or damaged,
  download them again.
