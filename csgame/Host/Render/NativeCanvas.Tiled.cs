// SPDX-License-Identifier: MIT
using System;
using Godot;
using U=UnityEngine;
using UI=UnityEngine.UI;
namespace KatamariReroll.Host.Render;

public partial class NativeCanvas
{
    void DrawTiledImage(UI.Image image,U.Sprite sprite,U.Canvas canvas,U.Rect rect,U.Rect uv,Texture2D texture,Color color,Func<float,float,Vector2> point)
    {
        var border=sprite.border;float units=canvas.referencePixelsPerUnit/Math.Max(1,sprite.pixelsPerUnit);
        float shrinkX=Math.Min(1,rect.width/Math.Max(.001f,(border.x+border.z)*units));
        float shrinkY=Math.Min(1,rect.height/Math.Max(.001f,(border.y+border.w)*units));
        var xs=new[]{rect.xMin,rect.xMin+border.x*units*shrinkX,rect.xMax-border.z*units*shrinkX,rect.xMax};
        var ys=new[]{rect.yMin,rect.yMin+border.y*units*shrinkY,rect.yMax-border.w*units*shrinkY,rect.yMax};
        var us=new[]{uv.xMin,uv.xMin+border.x/texture.GetWidth(),uv.xMax-border.z/texture.GetWidth(),uv.xMax};
        var vs=new[]{uv.yMin,uv.yMin+border.y/texture.GetHeight(),uv.yMax-border.w/texture.GetHeight(),uv.yMax};
        float tileWidth=(sprite.rect.width-border.x-border.z)*units,tileHeight=(sprite.rect.height-border.y-border.w)*units;
        // Degenerate centers have no source pixels to repeat.
        if(tileWidth<=0) tileWidth=Math.Max(.001f,xs[2]-xs[1]);
        if(tileHeight<=0) tileHeight=Math.Max(.001f,ys[2]-ys[1]);
        if(image.fillCenter) (tileWidth,tileHeight)=WithinVertexLimit(xs[2]-xs[1],ys[2]-ys[1],tileWidth,tileHeight,border.sqrMagnitude>0);
        var shown=ShownPart(rect,point);
        for(int y=0;y<3;y++) for(int x=0;x<3;x++)
        {
            if(x==1 && y==1 && !image.fillCenter) continue;
            float width=xs[x+1]-xs[x],height=ys[y+1]-ys[y];if(width<=0 || height<=0) continue;
            float stepX=x==1?tileWidth:width,stepY=y==1?tileHeight:height;
            int columns=(int)Math.Ceiling(width/stepX),rows=(int)Math.Ceiling(height/stepY);
            var (firstColumn,endColumn)=ShownTiles(shown.xMin-xs[x],shown.xMax-xs[x],stepX,columns);
            var (firstRow,endRow)=ShownTiles(shown.yMin-ys[y],shown.yMax-ys[y],stepY,rows);
            for(int row=firstRow;row<endRow;row++) for(int column=firstColumn;column<endColumn;column++)
            {
                float left=xs[x]+column*stepX,bottom=ys[y]+row*stepY;
                float right=Math.Min(left+stepX,xs[x+1]),top=Math.Min(bottom+stepY,ys[y+1]);
                float u=us[x]+(us[x+1]-us[x])*(right-left)/stepX,v=vs[y]+(vs[y+1]-vs[y])*(top-bottom)/stepY;
                DrawPolygon(CanvasGeometryScratch.Quad(geometry.Points,point(left,bottom),point(right,bottom),point(right,top),point(left,top)),geometry.Tint(color),
                    CanvasGeometryScratch.Quad(geometry.Uvs,new Vector2(us[x],vs[y]),new Vector2(u,vs[y]),new Vector2(u,v),new Vector2(us[x],v)),texture);
            }
        }
    }

    // What one tiled picture may need, at four vertices a tile.
    const int MostVertices=65000;

    /// The size at which the centre's tiles are drawn.
    static (float Width,float Height) WithinVertexLimit(float areaWidth,float areaHeight,float tileWidth,float tileHeight,bool hasBorder)
    {
        if(areaWidth<=0 || areaHeight<=0 || tileWidth<=0 || tileHeight<=0) return (tileWidth,tileHeight);
        int rim=hasBorder?2:0;
        if(Fits(1)) return (tileWidth,tileHeight);
        // The smallest whole enlargement that fits. More of it never needs more tiles, also where one axis is
        // down to a single tile, so double it until it fits and then close in from both sides.
        int tooSmall=1,enough=2;
        while(!Fits(enough) && enough<1<<30) {tooSmall=enough;enough*=2;}
        while(enough-tooSmall>1)
        {
            int middle=tooSmall+(enough-tooSmall)/2;
            if(Fits(middle)) enough=middle; else tooSmall=middle;
        }
        return (tileWidth*enough,tileHeight*enough);

        // Counts as the drawing loop does, tiles cut at the edge included.
        bool Fits(int times)=>
            (Math.Ceiling(areaWidth/(tileWidth*times))+rim)*(Math.Ceiling(areaHeight/(tileHeight*times))+rim)*4<=MostVertices;
    }

    // The part of `rect` that can reach the viewport. The HUD's line from a collected
    // prop's picture to its name is up to 16,059 tiles long with about a hundred on
    // screen; submitting every tile cost 20-70 ms in each frame of a pickup burst.
    U.Rect ShownPart(U.Rect rect,Func<float,float,Vector2> point)
    {
        Vector2 origin=point(rect.xMin,rect.yMin),right=point(rect.xMax,rect.yMin)-origin,up=point(rect.xMin,rect.yMax)-origin;
        // A canvas with depth can bend this mapping: draw all of it then.
        float extent=Math.Max(1,right.Length()+up.Length());
        if((point(rect.xMax,rect.yMax)-(origin+right+up)).Length()>extent*1e-4f || Math.Abs(right.Cross(up))<1e-6f) return rect;
        var part=new Transform2D(right,up,origin).AffineInverse()*(GetGlobalTransformWithCanvas().AffineInverse()*GetViewportRect());
        return U.Rect.MinMaxRect(rect.xMin+part.Position.X*rect.width,rect.yMin+part.Position.Y*rect.height,
            rect.xMin+part.End.X*rect.width,rect.yMin+part.End.Y*rect.height);
    }

    // Tiles between two offsets from the first one, with a spare tile at each side.
    internal static (int First,int End) ShownTiles(float from,float to,float step,int count) =>
        ((int)Math.Clamp(Math.Floor(from/(double)step)-1,0,count),(int)Math.Clamp(Math.Ceiling(to/(double)step)+1,0,count));
}
