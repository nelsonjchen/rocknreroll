# Unity stand-in for Godot

The parts of Unity's C# interface that the game uses, written for Godot.

This folder is part of Rock and Reroll for Katamari Damacy. It is under the MIT
license (`LICENSE`), so you can use it in your own project, unlike the rest of the
port, which is GPL-3.0-only. A line at the top of each file names its license. If
it names another one than MIT, that license counts. The `.uid` files beside the code are
Godot's ids and have no such line; they are under MIT too.

**It does not build on its own yet.** It still uses GPL parts of the port and the
drawing code in `csgame/Host/Render`.
A version that stands alone is planned.
