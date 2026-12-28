# Release plan

A trimmed copy of the project's release plan: what was decided and why.

## Decisions

| Topic | Decision |
| --- | --- |
| Repositories | This public repository is a fresh export of the authored files, with no history. |
| Platforms | macOS on Apple silicon, and Windows x64 as best effort. Android, Quest and Linux are not release targets. |
| What ships | One app, a setup screen plus the game, with no REROLL code or content. The player's own copy supplies both. |
| Downloads | GitHub Releases of this repository. |
| Game code | Rebuilt on the player's machine: decompile with a pinned decompiler, apply the edit list, compile with Roslyn, load in the app. |
| US PS2 content | Optional: the US disc as an `.iso` image or in a USB DVD drive. Each US piece can be switched in the app without a rebuild. |
| Simulation | Cleanroll, a separate rewrite of REROLL's simulation library, as a Git submodule pinned to the version the port was tested with. |
| Licenses | Rock and Reroll: GPL-3.0-only. Cleanroll: LGPL-3.0-only. `csgame/Shim` and `csgame/Host/Render`: MIT, except for files that name another license at the top. |
| Cleanroll in the Mac app | An app signed for release loads only libraries signed by the same developer. To play with your own Cleanroll, [swap it and sign the app again](../README.md#use-your-own-cleanroll), or [build the app yourself](build-from-source.md). |
| Presets | Chef's choice (default) and Original REROLL; any change shows Custom. |

## Why there is no prebuilt game

REROLL's game code is Bandai Namco's. A prebuilt app with it compiled in
would redistribute it, so every player rebuilds it from their own
`Assembly-CSharp.dll`, and nothing decompiled leaves their machine.

## The edit list

The port's changes to REROLL's code ship as a hash-anchored edit list, not as
a patch. A unified diff carries original lines as context and as removed
lines; the edit list keeps only the lines this project puts in. Some repeat
most of the line they replace. Each entry has:

- `file`, and `at`: the line number in the pinned decompiler's output;
- `remove`: a count and the SHA-256 of the removed lines, never their text;
- `anchor`: SHA-256 hashes of the line before and the line after;
- `insert`: our lines in full.

The applier finds each spot by line number, falling back to the anchors, and
checks the removed-line hash before splicing. It also checks each edited
file's whole hash, so it refuses to build on any mismatch, such as an unknown
REROLL version or decompiler.

Rule for new edits: make a changed line a short call into host code, not a
lightly modified copy of an original line.

## Setup

1. Welcome.
2. Find REROLL: detect Mac Steam's `download_depot` folder or Windows Steam
   libraries, or take a dropped folder; hash-check the game code and refuse
   unknown versions.
3. Optional US PS2 disc, identified by hash; anything else is refused.
4. Preset.
5. Build, with staged progress that resumes after a quit and reruns when the
   REROLL copy or the app changes.
6. Play.

## Saves and updates

- Semantic versioning from 0.1.0. Setup's build record keeps the
  hash of REROLL's game code and one hash over the edit list and the app's own
  libraries. If the REROLL copy or the app changes, setup rebuilds the game
  before it starts.
- Updates are a new app download followed by an automatic rebuild.
- Saves keep REROLL's own slot format, written crash-safe (temporary file,
  rename, `.bak`).
- Autosave and autoload are on in Chef's choice and off in Original REROLL.
- On a Mac, one connected DualSense plays the Switch version's HD Rumble,
  in both presets, whenever REROLL's own Vibration option is on. That option
  turns all rumble off.

## Public conduct

- Point to REROLL's Steam store page wherever buying is mentioned.
- No REROLL logos or wordmark as branding, and no app icon from REROLL art.
- Never offer converted data or "skip setup" downloads. Issues that post or
  ask for game files, converted data or links to them are closed and deleted.
- Say up front that most of the code was written by AI agents under one
  person's direction and is checked by testing.
