// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

public partial class FrameBufferContract : Node
{
    public override void _Ready()
    {
        try
        {
            int checks=0;
            void Check(bool ok,string why) { checks++; if(!ok) throw new Exception(why); }
            var canvasBuffer=new List<U.Canvas>();
            var a=new U.GameObject("first",true).AddComponent<U.Canvas>();
            var b=new U.GameObject("second",true).AddComponent<U.Canvas>();
            var c=new U.GameObject("third",true).AddComponent<U.Canvas>();
            a.sortingOrder=b.sortingOrder=4; c.sortingOrder=-2;
            void ComparePasses()
            {
                RenderFrameQueries.CanvasPasses(canvasBuffer);
                Check(canvasBuffer.SequenceEqual(NativeCanvas.SortPasses(U.Object.FindObjectsOfType<U.Canvas>())),"Stable canvas snapshot equals original LINQ oracle");
            }
            ComparePasses();
            b.transform.SetSiblingIndex(0);ComparePasses();
            c.enabled=false;ComparePasses();
            b.gameObject.SetActive(false);ComparePasses();
            b.gameObject.SetActive(true);b.transform.SetParent(a.transform,false);ComparePasses();
            b.overrideSorting=true;ComparePasses();
            U.Object.DestroyImmediate(c.gameObject);ComparePasses();
            long bytes=GC.GetAllocatedBytesForCurrentThread();
            for(int i=0;i<1000;i++) RenderFrameQueries.CanvasPasses(canvasBuffer);
            Check(GC.GetAllocatedBytesForCurrentThread()==bytes,"Warm canvas query and stable sort allocate nothing");

            var source=new List<object> {a,b};
            using(var outer=new U.PooledSnapshot<object>(source))
            {
                source.Clear();source.Add(c);
                using(var inner=new U.PooledSnapshot<object>(source))
                    foreach(var value in inner) Check(ReferenceEquals(value,c),"Nested snapshot has independent membership");
                int index=0;
                foreach(var value in outer) Check(ReferenceEquals(value,index++==0?a:b),"Outer snapshot survives source mutation and inner disposal");
                Check(index==2,"Frozen snapshot count");
            }
            using(var warm=new U.PooledSnapshot<object>(source)) {}
            bytes=GC.GetAllocatedBytesForCurrentThread();
            for(int i=0;i<1000;i++) { using var snapshot=new U.PooledSnapshot<object>(source); }
            Check(GC.GetAllocatedBytesForCurrentThread()==bytes,"Warm callback snapshots allocate nothing");
            GD.Print($"FRAME_BUFFER_CONTRACT_PASS {checks}");GetTree().Quit();
        }
        catch(Exception error) { GD.PushError(error.ToString());GetTree().Quit(1); }
    }
}
