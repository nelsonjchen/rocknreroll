using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using KatamariReroll.Host;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Headless, no game data: the black bars WideFill puts around the picture the King's talks are drawn into (RenderUI,
/// 1920x1080 in the middle of a canvas fitted to the screen's width or height). Together with it they cover a screen of any
/// shape, and they are as black as the talk's own fade.
public partial class TalkBarsContract : Node
{
    int checks;

    void Check(bool passed, string what)
    {
        checks++;
        if (!passed) throw new InvalidOperationException(what);
    }

    /// The bar's left, right, bottom and top edges from the picture's middle.
    static (float left, float right, float bottom, float top) Edges(U.RectTransform bar)
    {
        float x = (bar.anchorMin.x - .5f) * 1920 + bar.anchoredPosition.x, y = (bar.anchorMin.y - .5f) * 1080 + bar.anchoredPosition.y;
        return (x - bar.pivot.x * bar.sizeDelta.x, x + (1 - bar.pivot.x) * bar.sizeDelta.x, y - bar.pivot.y * bar.sizeDelta.y, y + (1 - bar.pivot.y) * bar.sizeDelta.y);
    }

    public override void _Ready()
    {
        try
        {
            var canvas = new U.GameObject("Canvas", true); canvas.AddComponent<U.RectTransform>(); canvas.AddComponent<U.Canvas>();
            var picture = new U.GameObject("Image", true); picture.transform.SetParent(canvas.transform, false);
            var talk = picture.AddComponent<U.UI.RawImage>(); talk.texture = new U.RenderTexture(1920, 1080, 24) { name = "RenderUI" };
            talk.rectTransform.anchorMin = talk.rectTransform.anchorMax = talk.rectTransform.pivot = new U.Vector2(.5f, .5f);
            talk.rectTransform.sizeDelta = new U.Vector2(1920, 1080);
            U.UI.Image[] Bars() => Enumerable.Range(0, talk.transform.childCount).Select(i => talk.transform.GetChild(i).GetComponent<U.UI.Image>()).ToArray();
            WideFill.Apply(new U.UI.Graphic[] { talk }, "contract");
            WideFill.Apply(new U.UI.Graphic[] { talk }.Concat(Bars()), "again"); // the pass over what is on screen finds the bars too

            var bars = Bars();
            var edges = bars.Select(b => Edges(b.rectTransform)).ToArray();
            Check(bars.All(b => b.color.a == 0), "a bar is seen before the talk is black");
            foreach (var (shape, width, height) in new[] { ("16:9", 1920f, 1080f), ("16:10", 1920, 1200), ("4:3", 1920, 1440), ("1:1", 1920, 1920), ("21:9", 2580, 1080), ("32:9", 3840, 1080) })
                for (int across = 0; across <= 20; across++)
                    for (int up = 0; up <= 20; up++)
                    {
                        float x = (across / 20f - .5f) * (width - 2), y = (up / 20f - .5f) * (height - 2);
                        int over = edges.Count(e => x > e.left && x < e.right && y > e.bottom && y < e.top);
                        bool inside = Math.Abs(x) < 960 && Math.Abs(y) < 540;
                        Check(over == (inside ? 0 : 1), $"{shape}: {over} bars at {x:0},{y:0}");
                    }

            // The talk's own fade, drawn inside the picture, blackens them.
            var message = new U.GameObject("Canvas", true); message.AddComponent<U.RectTransform>(); message.AddComponent<U.Canvas>();
            var fadeObject = new U.GameObject("fade", true); fadeObject.transform.SetParent(message.transform, false);
            var fade = fadeObject.AddComponent<U.UI.Image>();
            foreach (float alpha in new[] { 0f, .5f, 1f, 0f })
            {
                fade.color = new U.Color(0, 0, 0, alpha); WideFill.Update();
                Check(bars.All(b => b.color.r == 0 && b.color.a == alpha), $"the talk's fade is {alpha}, the bars {string.Join(" ", bars.Select(b => b.color.a))}");
            }
            fade.color = U.Color.black; fadeObject.SetActive(false); WideFill.Update();
            Check(bars.All(b => b.color.a == 0), "the bars stay black when the talk is put away");
            GD.Print($"TalkBarsContract PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
