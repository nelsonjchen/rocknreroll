// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using U = UnityEngine;
using UI = UnityEngine.UI;

namespace KatamariReroll.Host.Render;

public partial class NativeCanvas
{
    /// `--no-canvas-cache` (debug/test) turns off the cached component
    /// lookups and per-frame mask memo below, for A/B against the plain walk.
    internal static readonly bool Cache = Array.IndexOf(LaunchArgs.Get(), "--no-canvas-cache") < 0;

    /// One object's component lookups for the canvas walk: the same answers
    /// GetComponent<T>() and the Graphic snapshot give (first live component of
    /// each kind, live Graphics and Shadows in component order). They are
    /// rebuilt when the object's component list changes or a component is
    /// destroyed (GameObject.componentsVersion). Enabled flags and values are
    /// still read every frame.
    internal sealed class CanvasNode
    {
        U.GameObject owner;
        int version;
        public U.Canvas Canvas;
        public U.CanvasGroup Group;
        public UI.Mask Mask;
        public UI.RectMask2D RectMask;
        public UI.Graphic[] Graphics = Array.Empty<UI.Graphic>();
        public UI.Shadow[] Shadows = Array.Empty<UI.Shadow>();
        static readonly List<UI.Graphic> graphicScratch = new();
        static readonly List<UI.Shadow> shadowScratch = new();

        internal static CanvasNode Of(U.GameObject go)
        {
            if (go.hostCanvasNode is CanvasNode node && ReferenceEquals(node.owner, go) && node.version == go.componentsVersion) return node;
            node = new CanvasNode { owner = go, version = go.componentsVersion };
            graphicScratch.Clear(); shadowScratch.Clear();
            foreach (var component in go.components)
            {
                if (component.destroyed) continue;
                if (component is U.Canvas canvas) node.Canvas ??= canvas;
                if (component is U.CanvasGroup group) node.Group ??= group;
                if (component is UI.Mask mask) node.Mask ??= mask;
                if (component is UI.RectMask2D rectMask) node.RectMask ??= rectMask;
                if (component is UI.Graphic graphic) graphicScratch.Add(graphic);
                if (component is UI.Shadow shadow) shadowScratch.Add(shadow);
            }
            if (graphicScratch.Count > 0) node.Graphics = graphicScratch.ToArray();
            if (shadowScratch.Count > 0) node.Shadows = shadowScratch.ToArray();
            go.hostCanvasNode = node;
            return node;
        }
    }

    /// isActiveAndEnabled for a component whose object is known to be active
    /// in the hierarchy: the walk only reaches active objects, and their
    /// ancestors are active too.
    static bool LiveOnActive(U.Behaviour behaviour) =>
        behaviour.enabled && !behaviour.destroyed && behaviour.gameObject != null;

    static float GroupAlphaCached(U.Transform transform)
    {
        float alpha = 1;
        for (var t = transform; t != null; t = t.parent)
            if (CanvasNode.Of(t.gameObject).Group is { enabled: true } group)
            { alpha *= group.alpha; if (group.ignoreParentGroups) break; }
        return alpha;
    }
}
