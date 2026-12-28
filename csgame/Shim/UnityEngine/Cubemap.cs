// SPDX-License-Identifier: MIT
using System;

namespace UnityEngine;

/// Six original face/mip chains, retained separately from 2D texture bindings.
public sealed class Cubemap : Texture
{
    [NonSerialized] internal Godot.Cubemap godotCubemap;
}
