# Rock and Reroll on Windows

**The Windows version is far less polished than the Mac version and may not even run.**
We tried test builds of version 0.1.0, made in the days before its release, on one PC: setup, the
tutorial, the first level, the pause and result screens, the Prince's planet, autosave and full
screen. Automatic tests did the playing, with the sound off, no real controller and some debug
shortcuts. On the same PC we tried installing, updating, repairing and uninstalling with test
copies of the installer.

## What you need

- A 64-bit Windows 10 or Windows 11 PC.
- Katamari Damacy REROLL installed from Steam.

Rock and Reroll uses the REROLL copy on your PC. The REROLL game is not part of
the Rock and Reroll download.

## Install the app

1. Download the installer, the `windows-x64-setup.exe` file, from the
   [releases page](https://github.com/nelsonjchen/rocknreroll/releases) and open it.
2. Follow its steps. It installs for your Windows user only and needs no administrator.
3. On the last page, leave **Start Rock and Reroll** ticked. Later, start the app from
   the Start menu.

The installer is not signed, so Windows may show **Windows protected your PC** and call its
publisher unknown. To go on, choose **More info**, then **Run anyway**.

Windows 11 also has **Smart App Control**. While it is on, it can block an app that is not
signed altogether, without that choice. We have not tried Rock and Reroll with it.

### Or use the zip

If you would rather not install anything, download the `windows-x64.zip` file from the same
page and unzip it. It contains one folder named `Rock and Reroll`. Put that folder where you
want to keep the app, then open it and run `rocknreroll.exe`. Windows may show the same warning.

## First launch and setup

On the first launch, setup looks for REROLL in your Steam libraries, including
libraries on other drives and the usual Steam install location. You can also
drop a copied REROLL game folder onto the **Find REROLL** page, or choose that
folder. The folder must contain `katamari.exe`.

Setup checks the REROLL game code before it can build. It reads the code from
your copy, adapts it, and rebuilds it here. It also converts some of the game's
data. On the test PC, the build took a little over a minute. Your time may be
different.

Keep REROLL installed, or keep the folder you chose. The game reads its art,
sound and films from it each time. If it is gone, setup opens instead of the
game and asks where it is.

## Turn the sound off or on

Sound is on from the first start. To turn it off, press Ctrl+, to open
**Settings**, then **Play** → **Sound**. It applies at once, and the app remembers it.

## Saves and settings

Rock and Reroll keeps its saves, settings, logs, and converted game data in:

`%APPDATA%\Rock and Reroll`

## Open setup again

Press Ctrl+, to open **Settings**, then **Advanced** → **Run setup again**.

## Update

Close the game, then open the new version's installer. It replaces the app and keeps your
saves, settings and converted game data. If the app is damaged, run the same installer again.
Files you added to the app's folder stay, but a file of the app that you replaced, such as
`cleanroll.dll`, is put back.

To move the app to another folder, uninstall it first, then install it again.

If you use the zip, delete the old app folder and unzip the new one.

## Uninstall

Uninstall Rock and Reroll in Windows' **Settings** → **Apps**, like any other app. It asks
whether to delete the converted game data too. The game can build it again from REROLL, but the
extras from a US PS2 disc need the disc again. Your saves and settings always stay, in
`%APPDATA%\Rock and Reroll`. If you use the zip, delete the app folder instead; the
converted game data then stays there too.

Delete `%APPDATA%\Rock and Reroll` as well to remove everything, your saves too. Your REROLL
installation stays in Steam.

## Screens with 75, 144 or 165 Hz

With V Sync on, the game draws 60 frames a second. V Sync is in the game's
Display Settings, and it is on by default. A screen that refreshes 75, 144 or
165 times a second can't show 60 frames evenly: some stay on screen longer than others, so motion can look slightly uneven. 60, 120
and 240 Hz divide evenly. We have not tried the game on a 75, 144 or 165 Hz screen.

## Best effort on Windows

We tried only what the top of this page names, and only on one PC. Expect more bugs than on
the Mac, which is the main platform. If you report a problem, say that you play on
Windows. It may not get a reply or a fix.
