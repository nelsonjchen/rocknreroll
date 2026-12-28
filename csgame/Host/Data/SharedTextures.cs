using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace KatamariReroll.Data;

/// REROLL packs the same picture into many files: each of the 25 cousin bundles that stay loaded
/// carries the effect sheet, the face and the tear, and the key icons are there three times.
/// Pictures with the same name, shape and bytes share one engine texture (50 MB at the title).
/// Nothing here keeps a texture alive: it goes when the last picture that shows it does.
/// The read-ahead worker and the game's thread both load textures.
static class SharedTextures
{
    internal readonly record struct Shape(string Name, int Width, int Height, int Format, int Mips, int Bytes);
    sealed class Entry { public WeakReference<Godot.ImageTexture> Texture; public string Path; public UInt128 Hash; public int Users; }

    static readonly object gate = new();
    static readonly Dictionary<Shape, List<Entry>> entries = new();
    static readonly ConditionalWeakTable<Godot.Texture2D, Entry> held = new();

    static UInt128 Hash(byte[] bytes) => MemoryMarshal.Read<UInt128>(SHA256.HashData(bytes));

    /// The engine texture that already holds this picture, or `make`'s, which later ones then share.
    /// `bytes` came from `path`. They are compared (by hash) only once a second picture of the same name
    /// and shape comes: most never do.
    internal static Godot.ImageTexture Get(in Shape shape, string path, byte[] bytes, Func<Godot.ImageTexture> make)
    {
        UInt128 hash = default;
        Entry[] unhashed;
        bool alike;
        lock (gate)
        {
            alike = entries.TryGetValue(shape, out var list) && list.RemoveAll(entry => !entry.Texture.TryGetTarget(out _)) >= 0 && list.Count > 0;
            unhashed = alike ? list.FindAll(entry => entry.Path != null).ToArray() : Array.Empty<Entry>();
        }
        if (alike)
        {
            hash = Hash(bytes);
            foreach (var entry in unhashed)
                if (entry.Path is { } from && SideFiles.Read(from) is { } before)
                {
                    var theirs = Hash(before);
                    lock (gate) { entry.Hash = theirs; entry.Path = null; }
                }
            lock (gate)
                foreach (var entry in entries[shape])
                    if (entry.Path == null && entry.Hash == hash && entry.Users > 0 && entry.Texture.TryGetTarget(out var same)) { entry.Users++; return same; }
        }
        if (make() is not { } made) return null;
        var added = new Entry { Texture = new(made), Path = alike ? null : path, Hash = hash, Users = 1 };
        lock (gate)
        {
            if (!entries.TryGetValue(shape, out var list)) entries[shape] = list = new();
            list.Add(added);
            held.Add(made, added);
        }
        return made;
    }

    /// Whether the caller, which holds this texture, may change its pixels or free it: no other picture
    /// was given it, and none will be from now on.
    internal static bool Claim(Godot.Texture2D texture)
    {
        lock (gate)
        {
            if (texture == null || !held.TryGetValue(texture, out var entry)) return true;
            if (entry.Users > 1) return false;
            entry.Users = 0;
            return true;
        }
    }
}
