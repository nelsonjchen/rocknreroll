// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using Godot;
using U = UnityEngine;
using UI = UnityEngine.UI;
using RS = Godot.RenderingServer;
namespace KatamariReroll.Host.Render;

public partial class NativeCanvas
{
    internal sealed class GraphicItem : IDisposable
    {
        public Rid Clip = RS.CanvasItemCreate(), Content = RS.CanvasItemCreate();
        public bool Used;
        public bool MirrorQuadU;
        public ShaderMaterial AlphaMask;
        public Shader MaskShader;
        public Rid AlphaMaskRid;
        readonly Dictionary<StringName,(Texture2D Resource,Rid Rid)> maskTextures=new();
        bool? visible, clipped;
        int? order;
        Rect2? clipRect;
        Rid material;
        bool materialSet;
        CanvasPolygonCommands polygons;
        bool recordingPolygons;
        // A UI Text's commands (CanvasTextCommands), while one is drawing.
        CanvasTextCommands text;
        bool recordingText;
        internal enum Commands { Immediate, Polygons, Text }
        internal readonly struct CommandScope(GraphicItem item,Commands mode,int epoch) : IDisposable
        {
            public void Dispose()
            {
                if(mode==Commands.Polygons)
                {
                    item.recordingPolygons=false;
                    if(item.polygons.Finish()) item.polygons.Publish(item.Content);
                }
                else if(mode==Commands.Text)
                {
                    item.recordingText=false;
                    if(item.text.Finish(epoch)) item.text.Publish(item.Content);
                }
            }
        }
        public CommandScope BeginCommands(Commands mode,int epoch)
        {
            recordingPolygons=mode==Commands.Polygons;
            recordingText=mode==Commands.Text;
            if(mode!=Commands.Polygons) polygons?.Reset();
            if(mode!=Commands.Text) text?.Reset();
            if(mode==Commands.Polygons) { polygons??=new(); polygons.Begin(); }
            else if(mode==Commands.Text) { text??=new(); text.Begin(); }
            else RS.CanvasItemClear(Content);
            return new(this,mode,epoch);
        }
        public void SetTextTransform(Transform2D transform)
        {
            if(recordingText) text.SetTransform(transform);
            else RS.CanvasItemAddSetTransform(Content,transform);
        }
        public void DrawText(NativeTextLayout layout,Vector2 position,Color color,Vector2 offset)
        {
            if(recordingText) text.Draw(layout,position,color,offset);
            else layout.Draw(Content,position,color,offset);
        }
        public void AddPolygon(Vector2[] points,Color[] colors,Vector2[] uvs,Texture2D texture)
        {
            uvs??=Array.Empty<Vector2>();
            var rid=texture?.GetRid()??default;
            if(recordingPolygons) polygons.Add(points,colors,uvs,rid,texture);
            else CanvasPrimitives.Submit(Content,points,colors,uvs,rid);
        }
        public GraphicItem(Rid parent)
        {
            RS.CanvasItemSetParent(Clip, parent); RS.CanvasItemSetParent(Content, Clip);
            RS.CanvasItemSetDefaultTextureFilter(Content, RS.CanvasItemTextureFilter.Linear);
        }
        public void Dispose() { RS.FreeRid(Content); RS.FreeRid(Clip); AlphaMask?.Dispose(); }
        public void SetVisible(bool value)
        {
            if (visible == value) return;
            RS.CanvasItemSetVisible(Clip,value); visible=value;
        }
        public void SetOrder(int value)
        {
            if (order == value) return;
            RS.CanvasItemSetDrawIndex(Clip,value); order=value;
        }
        public void SetClip(Rect2? rect)
        {
            if (clipped.HasValue && clipRect == rect) return;
            RS.CanvasItemSetCustomRect(Clip,rect.HasValue,rect);
            if (clipped != rect.HasValue) RS.CanvasItemSetClip(Clip,rect.HasValue);
            clipRect=rect; clipped=rect.HasValue;
        }
        public void SetMaterial(Rid value)
        {
            if (materialSet && material == value) return;
            RS.CanvasItemSetMaterial(Content,value); material=value; materialSet=true;
        }
        public void SetMaskShader(Shader shader)
        {
            if (AlphaMask == null) { AlphaMask=new ShaderMaterial(); AlphaMaskRid=AlphaMask.GetRid(); }
            if (!ReferenceEquals(MaskShader,shader)) { AlphaMask.Shader=shader; MaskShader=shader; ForgetMaskParameters(); }
        }
        // The mask inputs this item last set in full, by mask index. When a
        // mask's inputs are unchanged, every one of its uniforms would be
        // skipped as unchanged, so the whole set is skipped at once.
        NativeCanvas.MaskState[] appliedMasks=Array.Empty<NativeCanvas.MaskState>();
        static bool Same(NativeCanvas.MaskState a,NativeCanvas.MaskState b) =>
            a.Triangles==null && b.Triangles==null && a.U==b.U && a.V==b.V && ReferenceEquals(a.Texture,b.Texture) && a.TextureRid==b.TextureRid
            && a.Uv==b.Uv && a.Fill==b.Fill && a.TriangleCount==b.TriangleCount && a.Mode==b.Mode && a.Border==b.Border
            && a.SourceBorder==b.SourceBorder && a.Tile==b.Tile && a.Center==b.Center && a.Alpha.Equals(b.Alpha);
        public void ApplyMask(int index,NativeCanvas.MaskState state)
        {
            if (NativeCanvas.Cache && CanvasTextCommands.Enabled && index<appliedMasks.Length && appliedMasks[index] is {} applied && Same(applied,state))
            { MaskCalls+=11; return; }
            var names=ShaderUniforms.Mask(index);
            SetMaskParameter(names.MaskU,state.U);
            SetMaskParameter(names.MaskV,state.V);
            SetMaskTexture(names.MaskTexture,state.Texture);
            SetMaskParameter(names.MaskUv,state.Uv);
            if(state.Triangles!=null)
            {
                Variant maskVertices=state.Triangles;using var own=maskVertices.Own();
                AlphaMask.SetShaderParameter(names.MaskTriangles,maskVertices); // array: set as before
            }
            SetMaskParameter(names.MaskFill,state.Fill);
            SetMaskParameter(names.MaskTrianglesCount,state.TriangleCount);
            SetMaskParameter(names.MaskImageMode,state.Mode);SetMaskParameter(names.MaskBorder,state.Border);SetMaskParameter(names.MaskSourceBorder,state.SourceBorder);SetMaskParameter(names.MaskTile,state.Tile);SetMaskParameter(names.MaskCenter,state.Center);
            SetMaskParameter(names.MaskAlpha,state.Alpha);
            if (!NativeCanvas.Cache) return;
            if (index>=appliedMasks.Length) Array.Resize(ref appliedMasks,index+1);
            appliedMasks[index]=state;
        }
        // The mask uniforms this item last set. Setting an unchanged value is
        // still an engine call and marks the material for a uniform update;
        // every graphic under a Mask sets about a dozen each frame.
        readonly Dictionary<StringName,Vector4> maskVectors=new();
        readonly Dictionary<StringName,int> maskInts=new();
        readonly Dictionary<StringName,float> maskFloats=new();
        /// Mask uniforms set, and calls made, since the last profile report.
        public static int MaskSets, MaskCalls;
        void ForgetMaskParameters() { maskVectors.Clear(); maskInts.Clear(); maskFloats.Clear(); maskTextures.Clear(); Array.Clear(appliedMasks); }
        public void SetMaskParameter(StringName name,Vector4 value)
        {
            MaskCalls++;
            if (maskVectors.TryGetValue(name,out var previous) && CanvasTextCommands.Enabled && previous==value) return;
            AlphaMask.SetShaderParameter(name,value); maskVectors[name]=value; MaskSets++;
        }
        public void SetMaskParameter(StringName name,Vector3 value)
        {
            MaskCalls++;
            var key=new Vector4(value.X,value.Y,value.Z,0);
            if (maskVectors.TryGetValue(name,out var previous) && CanvasTextCommands.Enabled && previous==key) return;
            AlphaMask.SetShaderParameter(name,value); maskVectors[name]=key; MaskSets++;
        }
        public void SetMaskParameter(StringName name,Vector2 value)
        {
            MaskCalls++;
            var key=new Vector4(value.X,value.Y,0,0);
            if (maskVectors.TryGetValue(name,out var previous) && CanvasTextCommands.Enabled && previous==key) return;
            AlphaMask.SetShaderParameter(name,value); maskVectors[name]=key; MaskSets++;
        }
        public void SetMaskParameter(StringName name,int value)
        {
            MaskCalls++;
            if (maskInts.TryGetValue(name,out var previous) && CanvasTextCommands.Enabled && previous==value) return;
            AlphaMask.SetShaderParameter(name,value); maskInts[name]=value; MaskSets++;
        }
        public void SetMaskParameter(StringName name,bool value)
        {
            MaskCalls++;
            int key=value?1:0;
            if (maskInts.TryGetValue(name,out var previous) && CanvasTextCommands.Enabled && previous==key) return;
            AlphaMask.SetShaderParameter(name,value); maskInts[name]=key; MaskSets++;
        }
        public void SetMaskParameter(StringName name,float value)
        {
            MaskCalls++;
            if (maskFloats.TryGetValue(name,out var previous) && CanvasTextCommands.Enabled && previous.Equals(value)) return;
            AlphaMask.SetShaderParameter(name,value); maskFloats[name]=value; MaskSets++;
        }
        public void SetMaskTexture(StringName name,Texture2D texture)
        {
            var rid=texture?.GetRid()??default;
            if(maskTextures.TryGetValue(name,out var previous) && ReferenceEquals(previous.Resource,texture) && previous.Rid==rid) return;
            // Equal texture assignments still invalidate Godot's uniform set,
            // requiring a new Metal argument-buffer copy. Pixel updates on an
            // unchanged RID remain live without rebinding the texture.
            AlphaMask.SetTexture(name,texture);
            maskTextures[name]=(texture,rid);
        }
    }
    /// Profile counters (`--profile-frames`): mask uniforms set, and asked for, since the last call.
    internal static int MaskSetsPerReport() { int n=GraphicItem.MaskSets; GraphicItem.MaskSets=0; return n; }
    internal static int MaskCallsPerReport() { int n=GraphicItem.MaskCalls; GraphicItem.MaskCalls=0; return n; }
    readonly Dictionary<UI.Graphic, GraphicItem> graphicItems = new();
    readonly HashSet<UI.RectMask2D> rotatedClipWarnings = new();
    GraphicItem currentItem;
    int drawOrder;
    void BeginCanvasFrame() { drawOrder = 0; foreach (var item in graphicItems.Values) item.Used = false; }
    void EndCanvasFrame()
    {
        List<UI.Graphic> destroyed = null;
        foreach (var pair in graphicItems)
        {
            if (!pair.Value.Used) pair.Value.SetVisible(false);
            if (!pair.Key) (destroyed ??= new()).Add(pair.Key);
        }
        if (destroyed != null) foreach (var key in destroyed) { graphicItems[key].Dispose(); graphicItems.Remove(key); }
        rotatedClipWarnings.RemoveWhere(mask => !mask);
        RetireTextLayouts();
    }
    public override void _ExitTree()
    {
        foreach (var item in graphicItems.Values) item.Dispose();
        graphicItems.Clear(); rotatedClipWarnings.Clear(); currentItem = null;
        foreach (var layout in textLayouts.Values) ReleaseTextLayout(layout);
        textLayouts.Clear();
    }
    bool PrepareGraphic(UI.Graphic graphic, U.Canvas canvas, float scale, U.Rect root)
    {
        Rect2? clip = null;
        if (graphic is UI.MaskableGraphic { maskable: true })
        {
            for (var parent = graphic.transform.parent; parent != null; parent = parent.parent)
            {
                var mask = Cache ? CanvasNode.Of(parent.gameObject).RectMask : parent.GetComponent<UI.RectMask2D>();
                if (mask == null || !(Cache ? LiveOnActive(mask) : mask.isActiveAndEnabled) || mask.rectTransform == null) continue;
                var rect = mask.rectTransform.rect;
                var space = new CanvasSpace(RelativeMatrix(mask.transform,canvas.transform),root,scale,depthPerUnit);
                var a = space.Point(rect.xMin,rect.yMin); var b = space.Point(rect.xMax,rect.yMin);
                var c = space.Point(rect.xMax,rect.yMax); var d = space.Point(rect.xMin,rect.yMax);
                var bounds = new Rect2(a,Vector2.Zero).Expand(b).Expand(c).Expand(d);
                if (Math.Abs(a.Y-b.Y) > .01f || Math.Abs(a.X-d.X) > .01f)
                    if (rotatedClipWarnings.Add(mask)) GD.PushWarning("RectMask2D rotated relative to canvas: using axis-aligned bounds; rotated-mask fidelity unverified");
                clip = clip.HasValue ? clip.Value.Intersection(bounds) : bounds;
                if (!clip.Value.HasArea()) return false;
            }
        }
        if (!graphicItems.TryGetValue(graphic,out var item)) graphicItems[graphic] = item = new GraphicItem(GetCanvasItem());
        item.Used = true; currentItem = item;
        item.SetVisible(true); item.SetOrder(drawOrder++);
        item.SetClip(clip);
        ApplyAlphaMasks(graphic, canvas, scale, root, item);
        return true;
    }
    new void DrawPolygon(Vector2[] points, Color[] colors, Vector2[] uvs = null, Texture2D texture = null) =>
        currentItem.AddPolygon(points,colors,uvs,texture);
    void DrawFontString(Font font, Vector2 position, string text, HorizontalAlignment alignment, float width, int size, Color color) =>
        font.DrawString(currentItem.Content,position,text,alignment,width,size,color);
}
