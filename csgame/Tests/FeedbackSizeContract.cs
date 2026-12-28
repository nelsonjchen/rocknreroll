using System;
using System.Linq;
using System.Reflection;
using Godot;
using KatamariReroll.Host.Render;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The zoom trail keeps its history's size while it has a picture, also when the window changes in the frame after the first
/// one was drawn: a new size would empty it, and the trail would darken the picture.
public partial class FeedbackSizeContract : Node
{
    public override void _Ready()
    {
        int code = 0;
        try
        {
            using var pass = new FeedbackPass();
            var effect = new U.GameObject("trail").AddComponent<FeedbackEffect>();
            effect.blend = .68f;
            var output = new TextureRect { Texture = ImageTexture.CreateFromImage(Image.CreateEmpty(640, 360, false, Image.Format.Rgba8)) };
            AddChild(output);
            string Sizes() => string.Join(" ", output.GetChildren().OfType<SubViewport>().Where(v => !v.Name.ToString().Contains("Composite")).Select(v => v.Size));
            pass.Update(effect, output, false);
            string before = Sizes();
            // As the engine's frame-post-draw leaves it.
            typeof(FeedbackPass).GetField("drawn", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(pass, true);
            output.Texture = ImageTexture.CreateFromImage(Image.CreateEmpty(800, 450, false, Image.Format.Rgba8));
            pass.Update(effect, output, false);
            if (before != "(320, 180) (320, 180)" || Sizes() != before) throw new Exception($"the history was {before} and is {Sizes()} after the window changed");
            GD.Print("feedback-size-contract: PASS 1");
        }
        catch (Exception e) { GD.PrintErr("feedback-size-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }
}
