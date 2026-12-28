// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

// Private result buffers retain capacity, not query membership. The scene
// index still applies current activation/destruction and hierarchy ordering.
internal static class RenderFrameQueries
{
    internal static void Canvases(List<U.Canvas> result)
    {
        result.Clear();
        U.SceneManagement.SceneManager.FindLoadedObjects(typeof(U.Canvas),result);
    }

    static readonly Comparison<U.Canvas> CanvasOrder = (a,b) => a.sortingOrder.CompareTo(b.sortingOrder);
    internal static void CanvasPasses(List<U.Canvas> result)
    {
        Canvases(result);
        int retained=0;
        for(int i=0;i<result.Count;i++)
        {
            var canvas=result[i];
            if(canvas.isActiveAndEnabled && (canvas.isRootCanvas || canvas.overrideSorting))
                result[retained++]=canvas;
        }
        if(retained<result.Count) result.RemoveRange(retained,result.Count-retained);
        StableSort(result,CanvasOrder);
    }

    // Camera/canvas lists are short. Unlike List.Sort, insertion sort retains
    // source traversal order for equal keys, matching the original OrderBy.
    internal static void StableSort<T>(List<T> values,Comparison<T> compare)
    {
        for(int i=1;i<values.Count;i++)
        {
            var value=values[i]; int j=i;
            while(j>0 && compare(values[j-1],value)>0) { values[j]=values[j-1]; j--; }
            values[j]=value;
        }
    }
}

public partial class NativeCanvas
{
    static readonly List<U.Canvas> rootCanvases=new();
    readonly List<U.Canvas> framePasses=new();
}
