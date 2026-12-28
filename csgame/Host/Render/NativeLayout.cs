// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using U = UnityEngine;
using UI = UnityEngine.UI;
namespace KatamariReroll.Host.Render;

// Layout precedes canvas geometry. Width is resolved before measuring wrapped
// text; height then propagates from descendants to their content-size fitters.
internal static class NativeLayout
{
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<U.RectTransform, Stamp> stamps=new();
    sealed class Stamp { public int Value; public bool Set; }
    // Only layout groups and content-size fitters move anything here, so a root
    // with none of them in its active subtree needs no signature walk (which read
    // every node's components and text each frame). The roots that hold one come
    // from the cached scene queries, once per frame.
    static readonly List<U.Component> layoutScratch = new();
    static readonly HashSet<U.Transform> layoutRoots = new();
    static ulong layoutFrame = ulong.MaxValue; static int layoutEpoch;
    static readonly bool skipPlain = Array.IndexOf(LaunchArgs.Get(), "--no-layout-skip") < 0;
    static readonly bool verifySkip = Array.IndexOf(LaunchArgs.Get(), "--verify-layout-skip") >= 0;
    static readonly Type[] layoutTypes = { typeof(UI.HorizontalOrVerticalLayoutGroup), typeof(UI.GridLayoutGroup), typeof(UI.ContentSizeFitter) };
    static bool MayLayout(U.RectTransform root)
    {
        if (!skipPlain) return true;
        ulong frame = Godot.Engine.GetProcessFrames();
        if (layoutFrame != frame || layoutEpoch != U.SceneManagement.SceneManager.QueryEpoch)
        {
            layoutFrame = frame; layoutEpoch = U.SceneManagement.SceneManager.QueryEpoch; layoutRoots.Clear();
            foreach (var type in layoutTypes)
            {
                layoutScratch.Clear();
                U.SceneManagement.SceneManager.FindLoadedObjects(type, layoutScratch);
                foreach (var component in layoutScratch)
                    for (var t = component.transform; t != null; t = t.parent) layoutRoots.Add(t);
            }
        }
        bool may = layoutRoots.Contains(root);
        if (!may && verifySkip && HasLayout(root)) Godot.GD.Print($"[layout-skip] MISSED {root.name} frame {frame}");
        return may;
    }
    static bool HasLayout(U.Transform transform)
    {
        if (!transform.gameObject.activeInHierarchy) return false;
        if (transform.GetComponent<UI.GridLayoutGroup>() != null || transform.GetComponent<UI.HorizontalOrVerticalLayoutGroup>() != null || transform.GetComponent<UI.ContentSizeFitter>() != null) return true;
        foreach (U.Transform child in transform) if (HasLayout(child)) return true;
        return false;
    }
    static int Signature(U.Transform root)
    {
        var hash=new HashCode();
        void Visit(U.Transform transform)
        {
            hash.Add(transform.GetInstanceID());hash.Add(transform.gameObject.activeInHierarchy);
            if(transform is U.RectTransform rect) hash.Add(rect.rect.size);
            if(transform.GetComponent<UI.Text>() is {} text) {hash.Add(text.text);hash.Add(text.font);hash.Add(text.fontSize);hash.Add(text.lineSpacing);hash.Add(text.horizontalOverflow);hash.Add(text.supportRichText);hash.Add(text.fontStyle);}
            if(transform.GetComponent<UI.LayoutElement>() is {} element) {hash.Add(element.enabled);hash.Add(element.ignoreLayout);hash.Add(element.minWidth);hash.Add(element.minHeight);hash.Add(element.preferredWidth);hash.Add(element.preferredHeight);hash.Add(element.flexibleWidth);hash.Add(element.flexibleHeight);}
            if(transform.GetComponent<UI.HorizontalOrVerticalLayoutGroup>() is {} group) {hash.Add(group.enabled);hash.Add(group.spacing);hash.Add(group.childAlignment);hash.Add(group.padding.left);hash.Add(group.padding.right);hash.Add(group.padding.top);hash.Add(group.padding.bottom);hash.Add(group.childControlWidth);hash.Add(group.childControlHeight);hash.Add(group.childForceExpandWidth);hash.Add(group.childForceExpandHeight);}
            if(transform.GetComponent<UI.GridLayoutGroup>() is {} grid) {hash.Add(grid.enabled);hash.Add(grid.cellSize);hash.Add(grid.spacing);hash.Add(grid.startCorner);hash.Add(grid.startAxis);hash.Add(grid.constraint);hash.Add(grid.constraintCount);hash.Add(grid.childAlignment);hash.Add(grid.padding.left);hash.Add(grid.padding.right);hash.Add(grid.padding.top);hash.Add(grid.padding.bottom);}
            if(transform.GetComponent<UI.ContentSizeFitter>() is {} fitter) {hash.Add(fitter.enabled);hash.Add(fitter.horizontalFit);hash.Add(fitter.verticalFit);}
            using var children=transform.SnapshotChildren();
            foreach(var child in children) Visit(child);
        }
        // Texts are measured at the canvas's scale.
        if(root.GetComponent<U.Canvas>() is {} canvas) hash.Add(canvas.scaleFactor);
        Visit(root);return hash.ToHashCode();
    }
    internal static void Refresh(U.RectTransform root)
    {
        if(!MayLayout(root)) return;
        var stamp=stamps.GetOrCreateValue(root);int signature=Signature(root);
        if(stamp.Set && stamp.Value==signature) return;
        Rebuild(root);stamp.Value=Signature(root);stamp.Set=true;
    }
    static List<U.RectTransform> Children(U.Transform parent)
    {
        var result=new List<U.RectTransform>();
        foreach(U.Transform child in parent)
            if(child is U.RectTransform rt && child.gameObject.activeInHierarchy && child.GetComponent<UI.LayoutElement>() is not {ignoreLayout:true}) result.Add(rt);
        return result;
    }
    static float Axis(U.RectTransform rect,int axis)=>axis==0?rect.rect.width:rect.rect.height;
    static float Preferred(U.RectTransform rect,int axis)
    {
        if(rect.GetComponent<UI.GridLayoutGroup>() is {isActiveAndEnabled:true} grid)
            return GridInput(rect,grid,axis,false);
        if(rect.GetComponent<UI.HorizontalOrVerticalLayoutGroup>() is {isActiveAndEnabled:true} group)
        {
            bool along=(group is UI.HorizontalLayoutGroup)==(axis==0);
            float total=0; var children=Children(rect);
            foreach(var child in children) total=along?total+Preferred(child,axis):Math.Max(total,Preferred(child,axis));
            if(along) total+=Math.Max(0,children.Count-1)*group.spacing;
            return total+(axis==0?group.padding.horizontal:group.padding.vertical);
        }
        float preferred=-1;
        foreach(var element in rect.GetComponents<UI.ILayoutElement>())
        {
            float value=axis==0?element.preferredWidth:element.preferredHeight;
            if(value>=0) preferred=Math.Max(preferred,value);
        }
        return preferred>=0?preferred:Axis(rect,axis);
    }
    static void Fit(U.RectTransform rect,int axis)
    {
        if(rect.GetComponent<UI.ContentSizeFitter>() is not {isActiveAndEnabled:true} fitter) return;
        var mode=axis==0?fitter.horizontalFit:fitter.verticalFit;
        if(mode==UI.ContentSizeFitter.FitMode.Unconstrained) return;
        float size=Preferred(rect,axis);
        if(mode==UI.ContentSizeFitter.FitMode.MinSize)
        {
            if(rect.GetComponent<UI.GridLayoutGroup>() is {isActiveAndEnabled:true} grid) size=GridInput(rect,grid,axis,true);
            else if(rect.GetComponent<UI.LayoutElement>() is {} element) size=Math.Max(0,axis==0?element.minWidth:element.minHeight);
        }
        rect.SetSizeWithCurrentAnchors((U.RectTransform.Axis)axis,size);
    }
    static void Group(U.RectTransform rect,int axis)
    {
        if(rect.GetComponent<UI.GridLayoutGroup>() is {isActiveAndEnabled:true} grid) {Grid(rect,grid,axis);return;}
        if(rect.GetComponent<UI.HorizontalOrVerticalLayoutGroup>() is not {isActiveAndEnabled:true} group) return;
        var children=Children(rect); bool along=(group is UI.HorizontalLayoutGroup)==(axis==0);
        bool control=axis==0?group.childControlWidth:group.childControlHeight;
        bool expand=axis==0?group.childForceExpandWidth:group.childForceExpandHeight;
        float before=axis==0?group.padding.left:group.padding.top;
        float after=axis==0?group.padding.right:group.padding.bottom;
        float available=Math.Max(0,Axis(rect,axis)-before-after),total=0,flex=0;
        var sizes=new float[children.Count]; var weights=new float[children.Count];
        for(int i=0;i<children.Count;i++)
        {
            var child=children[i]; var element=child.GetComponent<UI.LayoutElement>();
            sizes[i]=control?Preferred(child,axis):Axis(child,axis);
            weights[i]=Math.Max(expand?1:0,element==null?0:axis==0?element.flexibleWidth:element.flexibleHeight);
            total+=sizes[i];flex+=weights[i];
        }
        total+=Math.Max(0,children.Count-1)*group.spacing;
        float alignment=axis==0?(int)group.childAlignment%3*.5f:(int)group.childAlignment/3*.5f;
        float cursor=before+(along && flex==0?Math.Max(0,available-total)*alignment:0);
        for(int i=0;i<children.Count;i++)
        {
            float size=sizes[i];
            if(control) size=along?size+(flex>0?Math.Max(0,available-total)*weights[i]/flex:0):expand?Math.Max(size,available):Math.Min(size,available);
            // Cross-axis alignment still applies when the child exceeds its
            // parent: centered/end-aligned overflow extends toward the start.
            float position=along?cursor:before+(available-size)*alignment;
            var child=children[i];
            // SetInset also sets the anchors on this axis and respects pivot.
            child.SetInsetAndSizeFromParentEdge(axis==0?U.RectTransform.Edge.Left:U.RectTransform.Edge.Top,position,size);
            if(along) cursor+=size+group.spacing;
        }
    }
    static float GridInput(U.RectTransform rect,UI.GridLayoutGroup grid,int axis,bool minimum)
    {
        int count=Children(rect).Count,cells;
        if(grid.constraint==UI.GridLayoutGroup.Constraint.Flexible)
            cells=axis==1?LinesFor(count,CellsThatFit(rect,grid,0,count)):minimum?1:(int)Math.Ceiling(Math.Sqrt(count));
        else
        {
            bool given=(grid.constraint==UI.GridLayoutGroup.Constraint.FixedColumnCount)==(axis==0);
            cells=given?grid.constraintCount:LinesFor(count,grid.constraintCount);
        }
        return (axis==0?grid.padding.horizontal:grid.padding.vertical)+cells*(grid.cellSize[axis]+grid.spacing[axis])-grid.spacing[axis];
    }
    // Rows (or columns) that `count` children need at `perLine` in each. A thousandth of a line is forgiven, but never the only one.
    static int LinesFor(int count,int perLine)=>count==0?0:Math.Max(1,(int)Math.Ceiling(count/(float)Math.Max(1,perLine)-.001f));
    // Cells that find room between the paddings: at least one, and never more than there are children to fill them.
    static int CellsThatFit(U.RectTransform rect,UI.GridLayoutGroup grid,int axis,int count)
    {
        float gap=grid.spacing[axis],step=grid.cellSize[axis]+gap;
        if(step<=0) return Math.Max(1,count);
        float space=Axis(rect,axis)-(axis==0?grid.padding.horizontal:grid.padding.vertical);
        return (int)Math.Max(1,Math.Min(count,Math.Floor((space+gap+.001f)/step)));
    }
    static void Grid(U.RectTransform rect,UI.GridLayoutGroup grid,int axis)
    {
        var children=Children(rect);
        if(axis==0)
        {
            foreach(var child in children) {child.anchorMin=child.anchorMax=U.Vector2.up;child.sizeDelta=grid.cellSize;}
            return;
        }
        int count=children.Count;
        if(count==0) return;
        int columns=grid.constraint switch
        {
            UI.GridLayoutGroup.Constraint.FixedColumnCount=>Math.Max(1,grid.constraintCount),
            UI.GridLayoutGroup.Constraint.FixedRowCount=>LinesFor(count,grid.constraintCount),
            _=>CellsThatFit(rect,grid,0,count),
        };
        int rows=grid.constraint switch
        {
            UI.GridLayoutGroup.Constraint.FixedColumnCount=>LinesFor(count,grid.constraintCount),
            UI.GridLayoutGroup.Constraint.FixedRowCount=>Math.Max(1,grid.constraintCount),
            _=>CellsThatFit(rect,grid,1,count),
        };
        bool byRows=grid.startAxis==UI.GridLayoutGroup.Axis.Horizontal;
        int line=byRows?columns:rows; // children in a full line
        // The block to align: the cells in use. Lines beyond those that fit run over its end and do not move it.
        int longest=Math.Min(line,count),lines=(count+line-1)/line;
        columns=Math.Min(columns,byRows?longest:lines);rows=Math.Min(rows,byRows?lines:longest);
        U.Vector2 cell=grid.cellSize,gap=grid.spacing,step=cell+gap;
        float spareX=Axis(rect,0)-grid.padding.horizontal-(columns*step.x-gap.x);
        float spareY=Axis(rect,1)-grid.padding.vertical-(rows*step.y-gap.y);
        float left=grid.padding.left+spareX*((int)grid.childAlignment%3*.5f);
        float top=grid.padding.top+spareY*((int)grid.childAlignment/3*.5f);
        bool fromRight=grid.startCorner is UI.GridLayoutGroup.Corner.UpperRight or UI.GridLayoutGroup.Corner.LowerRight;
        bool fromBottom=grid.startCorner is UI.GridLayoutGroup.Corner.LowerLeft or UI.GridLayoutGroup.Corner.LowerRight;
        for(int i=0;i<count;i++)
        {
            int column=byRows?i%line:i/line,row=byRows?i/line:i%line;
            if(fromRight) column=columns-1-column;
            if(fromBottom) row=rows-1-row;
            children[i].SetInsetAndSizeFromParentEdge(U.RectTransform.Edge.Left,left+column*step.x,cell.x);
            children[i].SetInsetAndSizeFromParentEdge(U.RectTransform.Edge.Top,top+row*step.y,cell.y);
        }
    }
    static void Horizontal(U.Transform transform)
    {
        if(!transform.gameObject.activeInHierarchy) return;
        if(transform is U.RectTransform rect) {Fit(rect,0);Group(rect,0);}
        foreach(U.Transform child in transform) Horizontal(child);
    }
    static void Vertical(U.Transform transform)
    {
        if(!transform.gameObject.activeInHierarchy) return;
        foreach(U.Transform child in transform) Vertical(child);
        if(transform is U.RectTransform rect) {Fit(rect,1);Group(rect,1);}
    }
    internal static void Rebuild(U.RectTransform root) { if(root==null) return; Horizontal(root);Vertical(root); }
}
