// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

public partial class RenderLayerContract : Node
{
    public override void _Ready()
    {
        var objects = new List<U.GameObject>();
        try
        {
            int checks = 0;
            void Check(bool ok, string why) { checks++; if (!ok) throw new Exception(why); }
            var cameras = new List<U.Camera>(); var passes = new List<U.Canvas>();
            var plan = new RenderLayerPlan();
            for (int i = 0; i < 32; i++)
            {
                var go = new U.GameObject("layer " + i); objects.Add(go);
                var camera = go.AddComponent<U.Camera>(); camera.cullingMask = 1 << i; cameras.Add(camera);
            }
            void Verify()
            {
                foreach (var camera in cameras)
                    for (int layer = 0; layer < 32; layer++)
                        Check(((plan.Camera(camera) & plan.Layer(layer)) != 0) == (((uint)camera.cullingMask & (1u << layer)) != 0), "Original camera/layer membership");
            }
            plan.Build(cameras, passes); Verify();
            Check(plan.Camera(cameras[31]) == 0x80000000u, "Native bit31 is available");
            // Two camera-plane owners fit alongside all32 source layers,
            // without exposing either plane to another camera.
            foreach (int i in new[] { 0, 31 })
            {
                var go = new U.GameObject("canvas " + i); objects.Add(go);
                var canvas = go.AddComponent<U.Canvas>(); canvas.renderMode = U.RenderMode.ScreenSpaceCamera; canvas.worldCamera = cameras[i]; passes.Add(canvas);
            }
            plan.Build(cameras, passes); Verify();
            Check(plan.Camera(cameras[0]) != plan.Camera(cameras[31]), "Camera-plane owners remain distinct");
            // Overlapping masks require objects to have several native bits.
            var random = new Random(26025);
            foreach (var camera in cameras) camera.cullingMask = (int)random.NextInt64(0, 1L << 32);
            plan.Build(cameras, passes); Verify();
            foreach (var camera in cameras) camera.cullingMask = -1;
            plan.Build(cameras, passes); Verify();
            Check(plan.Camera(cameras[0]) != plan.Camera(cameras[1]) && plan.Camera(cameras[31]) != plan.Camera(cameras[1]), "Canvas owners isolated from same-mask world views");
            Check(plan.Camera(cameras[1]) == plan.Camera(cameras[30]), "Canvas-free equal masks share an audience");
            cameras[0].enabled = false; cameras[31].rect = new U.Rect(0, 0, 0, 1);
            foreach (var camera in cameras) camera.cullingMask = 1 << 7;
            plan.Build(cameras, passes);
            Check(plan.Camera(cameras[0]) == 0 && plan.Camera(cameras[31]) == 0, "Inactive/zero-area views consume no audience");
            Check(plan.Layer(31) == 0 && plan.Layer(7) != 0, "Prior frame membership is retired");
            cameras[0].enabled = true; cameras[31].rect = new U.Rect(0, 0, 1, 1);
            cameras[0].cullingMask = 0;
            plan.Build(cameras, passes);
            Check(plan.Camera(cameras[0]) != 0 && (plan.Layer(7) & plan.Camera(cameras[0])) == 0, "Zero-world-mask camera still sees its own canvas");
            passes.Clear(); plan.Build(cameras, passes);
            Check(plan.Camera(cameras[0]) == 0, "No world or canvas needs no bit");
            for (int i = 0; i < 100; i++) plan.Build(cameras, passes);
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++) plan.Build(cameras, passes);
            Check(GC.GetAllocatedBytesForCurrentThread() == allocated, "Warm planning allocates no managed memory");
            GD.Print($"RENDER_LAYER_CONTRACT_PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
        finally { foreach (var go in objects) U.Object.DestroyImmediate(go); }
    }
}
