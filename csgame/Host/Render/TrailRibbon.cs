// SPDX-License-Identifier: MIT
using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Godot;
using Vector3=Godot.Vector3;
using U=UnityEngine;
using RS=Godot.RenderingServer;
namespace KatamariReroll.Host.Render;

/// The strip of light a TrailRenderer draws. Written from docs/streak-behaviour.md alone, with geometry of its own.
///
/// The samples go to the graphics card in a small texture; the vertex shader places the mesh, so each camera gets a
/// strip turned toward itself. Each piece of the path, from sample to sample, has a ground of its own on either side: up
/// to where the texture still shows something, and at a bend up to the line that halves the corner. Mostly a pixel lies
/// on one ground alone and is lit by that piece. Where the path folds over within the width of the strip, such pieces
/// would end in hard edges against each other. There the light is worked out for each pixel from every piece near it:
/// each adds the light of a strip with round ends, and each sample where two meet takes one round end away again.
/// The same is done in a small disc where a round bend is just so tight that all grounds end in one point, its middle:
/// lit by one piece each, the pixels there would go from nothing to full light in one step.
sealed class TrailRibbon : IDisposable
{
    internal const int FirstCapacity=32;
    const int Steps=64;                     // parts of the texture's length
    const int RowLength=1024,Texels=2;      // samples side by side in the texture; texels of one sample
    static readonly StringName samplesName=new("trail_samples"),countName=new("trail_count");
    static readonly ArrayMesh[] strips=new ArrayMesh[32];    // for 1, 2, 4... samples
    static readonly System.Collections.Generic.Dictionary<ulong,float[]> rims=new();    // by the texture's instance id

    float[] data;
    Image image;
    ImageTexture texture;
    int capacity,count,shownCount=-1;
    bool textureNew;
    U.Vector3 last,low,high;
    float widest,lastAlong;
    int shown;      // samples up to the last piece that shows
    Rid shownMesh,shownInstance;

    /// Only the numbers of its vertices matter. Of each side of a piece: the two ends, then the rim from one to the other.
    internal static ArrayMesh Strip(int samples)
    {
        int size=BitOperations.Log2(BitOperations.RoundUpToPowerOf2((uint)Math.Max(samples,FirstCapacity)));
        if(strips[size]!=null)return strips[size];
        int sides=2<<size,at=0;var indices=new int[sides*12];
        for(int side=0;side<sides;side++)
            foreach(int corner in (ReadOnlySpan<int>)[0,2,3, 0,3,4, 0,4,1, 1,4,5])indices[at++]=side*6+corner;
        var arrays=EngineValues.SurfaceArrays();using var own=arrays.Own();
        arrays.Put(Mesh.ArrayType.Vertex,new Vector3[sides*6]);
        arrays.Put(Mesh.ArrayType.Index,indices);
        var mesh=new ArrayMesh();mesh.AddSurface(arrays);
        return strips[size]=mesh;
    }

    /// How far from the middle a texture shows anything, as a share of the strip's half width, for each of `Steps` parts
    /// of its length. Only where its opacity is nothing at all does it show nothing. Read once for each texture.
    internal static float[] RimsOf(Texture2D texture)
    {
        if(rims.TryGetValue(texture.GetInstanceId(),out var known))return known;
        var rim=new float[Steps];
        using var picture=texture.GetImage();
        if(picture?.IsCompressed()==true)picture.Decompress();
        int width=picture?.GetWidth()??0,height=picture?.GetHeight()??0;
        if(width==0)Array.Fill(rim,1);      // no picture to read, as without a window
        for(int x=0;x<width;x++)for(int y=0;y<height;y++)
        {
            if(picture.GetPixel(x,y).A<=0)continue;
            // The filter spreads a texel by another one to each side.
            float far=Math.Min(1,(Math.Abs(2*y+1-height)+3f)/height);
            for(int step=Math.Max(0,(x-1)*Steps/width);step<=Math.Min(Steps-1,(x+2)*Steps/width);step++)rim[step]=Math.Max(rim[step],far);
        }
        return rims[texture.GetInstanceId()]=rim;
    }
    /// Of the texture in use; null where all of the strip counts as visible.
    internal float[] Rims;

    float Reach(float from,float to)
    {
        if(Rims==null)return 1;
        if(from>to)(from,to)=(to,from);
        float reach=0;
        for(int step=(int)(Math.Clamp(from,0,1)*(Steps-1));step<=Math.Min(Steps-1,(int)(Math.Clamp(to,0,1)*Steps));step++)reach=Math.Max(reach,Rims[step]);
        return reach;
    }

    internal void Begin(int samples)
    {
        count=shown=0;widest=0;
        if(samples<=capacity)return;
        capacity=(int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(samples,FirstCapacity));
        int width=Math.Min(capacity,RowLength),height=capacity/width*Texels;
        data=new float[width*height*4];
        image?.Dispose();texture?.Dispose();
        image=Image.CreateEmpty(width,height,false,Image.Format.Rgbaf);
        texture=ImageTexture.CreateFromImage(image);
        textureNew=true;
    }

    internal void Point(U.Vector3 position,float along,float halfWidth,U.Color color)
    {
        if(!float.IsFinite(position.x+position.y+position.z+along+halfWidth+color.r+color.g+color.b+color.a))return;
        halfWidth=Math.Max(0,halfWidth);
        // A sample in the same place gives no direction.
        float same=.001f*halfWidth;
        if(count>0 && (position-last).sqrMagnitude<=same*same)return;
        // Before the first piece that shows, only the newest sample is kept.
        float reach=count==0?0:Reach(lastAlong,along);
        if(reach==0 && shown==0)count=0;
        int width=Math.Min(capacity,RowLength),texel=count/width*Texels*width+count%width;
        Put(texel,position.x,position.y,-position.z,halfWidth);
        Put(texel+width,Two(color.r,color.g),Two(color.b,color.a),along,reach);
        low=count==0?position:U.Vector3.Min(low,position);
        high=count==0?position:U.Vector3.Max(high,position);
        widest=Math.Max(widest,halfWidth);
        last=position;lastAlong=along;count++;
        if(reach>0)shown=count;
    }
    // Two shares in one number, each in 4095 steps.
    static float Two(float a,float b)=>MathF.Round(Math.Clamp(a,0,1)*4095)*4096+MathF.Round(Math.Clamp(b,0,1)*4095);
    void Put(int texel,float x,float y,float z,float w)
    {
        texel*=4;data[texel]=x;data[texel+1]=y;data[texel+2]=z;data[texel+3]=w;
    }

    /// Bends are round whatever the number of corner vertices.
    internal void Publish(Rid instance,ShaderMaterial material,int corners)
    {
        count=shown;
        int width=Math.Min(capacity,RowLength);
        image.SetData(width,capacity/width*Texels,false,Image.Format.Rgbaf,MemoryMarshal.AsBytes(data.AsSpan()));
        texture.Update(image);
        if(textureNew){material.SetTexture(samplesName,texture);textureNew=false;}
        if(shownCount!=count)material.SetShaderParameter(countName,shownCount=count);
        var mesh=Strip(capacity).GetRid();
        if(shownMesh!=mesh || shownInstance!=instance)
        {
            RS.InstanceSetBase(instance,mesh);RS.InstanceGeometrySetMaterialOverride(instance,material.GetRid());
            shownMesh=mesh;shownInstance=instance;
        }
        if(count==0)return;
        var room=2*widest*U.Vector3.one;var from=low-room;var size=high+room-from;
        RS.InstanceSetCustomAabb(instance,new Aabb(from.x,from.y,-from.z-size.z,size.x,size.y,size.z));
    }

    public void Dispose()
    {
        texture?.Dispose();image?.Dispose();texture=null;image=null;capacity=0;
    }

    /// Holds vertex() and, for fragment(), trail_light(). The shader it is pasted into has to say before how the strip
    /// looks, in trail_look(vec2 uv,vec4 color): the colour with opacity at a place of the texture, for a sample's own colour.
    internal static readonly string ShaderCode="""
uniform bool transform_alignment=false;
uniform vec3 plane_normal=vec3(0.0,0.0,-1.0);
uniform sampler2D trail_samples : filter_nearest, repeat_disable;
uniform int trail_count=0;

// The flat plane the strip is worked out in: the picture (clip space / w, stretched so that x and y have the same scale)
// or, for local alignment, the trail's own plane.
varying vec3 trail_at;          // the place on the picture, x and y still to be divided by z
// Where the path folds over: the first and last sample whose light can come here, and the end of the own piece. In a round
// bend so tight that the grounds end in its middle: that place, and below 0 the radius of the disc around it that is lit from all pieces. Else 0.
varying flat vec3 trail_range;
// Of the own piece: where the pixel lies beside it (times trail_at.z on the picture), the colours, texture places and half widths at
// both ends, its length, how sharply the path turns toward this side at either end, and how much nearer its end is.
varying vec2 trail_place;
varying flat vec4 trail_from;
varying flat vec4 trail_to;
varying flat vec4 trail_ends;
varying flat vec4 trail_shape;  // the length is 0 on the disc in the middle of a bend
varying flat vec4 trail_pixels; // the size of a pixel on the picture, and half as many as there are

struct TrailView {
    mat4 clip;          // from the world to clip space, stretched
    vec3 origin;
    vec3 x; vec3 y;     // the axes of the trail's own plane
};
TrailView trail_view(mat4 projection,mat4 camera) {
    TrailView v;
    v.clip=projection*camera;
    for(int column=0;column<4;column++)v.clip[column].xy/=vec2(projection[0][0],projection[1][1]);
    v.origin=texelFetch(trail_samples,ivec2(0),0).xyz;
    v.x=normalize(cross(abs(plane_normal.y)<.9 ? vec3(0.0,1.0,0.0) : vec3(1.0,0.0,0.0),plane_normal));
    v.y=cross(plane_normal,v.x);
    return v;
}

struct TrailSpot {
    int id;
    vec4 world;         // place and half width
    vec4 clip;
    vec4 color;
    vec2 look;          // texture place, and how much of its half width the piece ending here shows
    vec3 at;            // place and half width on the flat plane
    float w;            // what they were divided by
};
void trail_flatten(TrailView v,inout TrailSpot s) {
    s.w=transform_alignment ? 1.0 : s.clip.w;
    s.at=transform_alignment ? vec3(dot(s.world.xyz-v.origin,v.x),dot(s.world.xyz-v.origin,v.y),s.world.w) : vec3(s.clip.xy,s.world.w)/s.clip.w;
}
vec2 trail_two(float both) { float first=floor(both/4096.0);return vec2(first,both-4096.0*first)/4095.0; }
TrailSpot trail_spot(TrailView v,int i) {
    ivec2 place=ivec2(i&1023,(i>>10)*2);
    vec4 more=texelFetch(trail_samples,place+ivec2(0,1),0);
    TrailSpot s;
    s.id=i;s.world=texelFetch(trail_samples,place,0);s.clip=v.clip*vec4(s.world.xyz,1.0);
    s.color=vec4(trail_two(more.x),trail_two(more.y));s.look=more.zw;
    trail_flatten(v,s);
    return s;
}
// Below zero: nearer than the camera's near plane, or behind it.
float trail_front(vec4 clip) { return min(clip.w-clip.z,clip.w+clip.z); }
// The place between two samples, `share` of the way in space.
TrailSpot trail_between(TrailView v,TrailSpot a,TrailSpot b,float share) {
    TrailSpot s=b;
    s.world=mix(a.world,b.world,share);s.clip=mix(a.clip,b.clip,share);s.color=mix(a.color,b.color,share);s.look.x=mix(a.look.x,b.look.x,share);
    trail_flatten(v,s);
    return s;
}

struct TrailPiece {
    TrailSpot a; TrailSpot b;
    vec2 way;
    float size;         // its length. 0: it is not there
    float start; float end; // how sharply the path turns left at either end: the tangent of half the angle
    bool open;          // its far end is in sight
};
// The piece from the sample `last` to sample i; with none before, i becomes `last`. A sample in the place of the last one is as if it were not there.
bool trail_next(TrailView v,inout TrailSpot last,int i,out TrailPiece s) {
    s.a=last;s.b=trail_spot(v,i);
    if(last.id<0){last=s.b;return false;}
    s.start=0.0;s.end=0.0;s.size=0.0;s.open=true;s.way=vec2(1.0,0.0);
    if(!transform_alignment) {
        // What lies behind the near plane is cut off.
        float from=trail_front(s.a.clip),to=trail_front(s.b.clip);
        last=s.b;
        s.open=to>=0.0;
        if(from<0.0 && to<0.0)return true;
        TrailSpot cut=trail_between(v,s.a,s.b,from/(from-to));
        if(from<0.0)s.a=cut;
        if(to<0.0)s.b=cut;
    }
    vec2 path=s.b.at.xy-s.a.at.xy;
    float size=length(path);
    if(size<=.002*max(s.a.at.z,s.b.at.z) || size<1e-9){last=s.a;return !s.open;}
    last=s.b;s.size=size;s.way=path/size;
    return true;
}
// Only a sample's place and half width on the flat plane, and what they were divided by. False: it is out of sight.
bool trail_quick(TrailView v,int i,out vec4 at) {
    vec4 world=texelFetch(trail_samples,ivec2(i&1023,(i>>10)*2),0);
    if(transform_alignment) {
        at=vec4(dot(world.xyz-v.origin,v.x),dot(world.xyz-v.origin,v.y),world.w,1.0);
        return true;
    }
    vec4 clip=v.clip*vec4(world.xyz,1.0);
    at=vec4(vec3(clip.xy,world.w)/clip.w,clip.w);
    return trail_front(clip)>=0.0;
}
// How sharply the path turns left from one direction to another: the tangent of half the angle.
float trail_turn(vec2 way,vec2 next) {
    float ahead=dot(way,next);
    return min(sqrt(max(1.0-ahead,0.0)/max(1.0+ahead,1e-6)),1e3)*(way.x*next.y>=way.y*next.x ? 1.0 : -1.0);
}
// Joins two pieces. False: the path is broken off between them.
bool trail_join(inout TrailPiece s,inout TrailPiece next) {
    if(s.size==0.0 || next.size==0.0 || !s.open)return false;
    s.end=next.start=trail_turn(s.way,next.way);
    return true;
}
vec2 trail_left(vec2 way) { return vec2(-way.y,way.x); }
// Where p lies beside a piece: how far along it, and how far to its left.
vec2 trail_beside(TrailPiece s,vec2 p) { return vec2(dot(p-s.a.at.xy,s.way),dot(p-s.a.at.xy,trail_left(s.way))); }

// The direction at right angles to the line that halves the corner between two joined pieces.
vec2 trail_onward(TrailPiece s,TrailPiece next) {
    vec2 both=s.way+next.way;
    return dot(both,both)>1e-6 ? normalize(both) : trail_left(s.way)*sign(s.end);
}
// How far to one side the lines through both ends of a piece that halve the corners there come together.
float trail_deepest(TrailPiece s,float side) {
    float narrows=(s.start+s.end)*side;
    return s.size>0.0 && narrows>0.0 ? s.size/narrows : 1e9;
}
// A piece has a ground of its own on either side: up to the rim, and at its ends up to those lines. So on the outside
// of a bend it has half of each round corner, and on the inside it ends where they meet. These are two of the outer
// points of the ground, relative to one end of the piece: on the line, and straight beside the end. The pieces `from`
// and `to` meet there. Both have the same point on the line, or there would be gaps between them.
void trail_corner(TrailPiece from,TrailPiece to,bool joined,bool at_end,float side,out vec2 line,out vec2 straight) {
    TrailPiece own=to;
    if(at_end)own=from;
    float turn=(at_end ? own.end : own.start)*side,other=(at_end ? own.start : own.end)*side,forth=at_end ? -1.0 : 1.0;
    float radius=(at_end ? own.b.at.z : own.a.at.z)*(joined ? max(from.b.look.y,to.b.look.y) : own.b.look.y);
    float slant=inversesqrt(1.0+turn*turn),deep=trail_deepest(own,side);
    vec2 left=trail_left(own.way)*side,lean=left+own.way*forth*turn;
    line=lean;
    if(joined && slant>.2)line=(trail_left(from.way)+trail_left(to.way))*side/(1.0+dot(from.way,to.way));
    float most=min(radius,deep),both=most;
    // Not quite to where the lines meet: in a circle that is one place for all pieces, and rounding could swap their points.
    if(turn>0.0)both=min(most,.98*min(trail_deepest(from,side),trail_deepest(to,side)));
    else {
        // Both a little further out, so that the straight cut between them leaves all of the round.
        radius/=sqrt(.5+.5*slant);
        both=min(slant*radius,deep);
    }
    // Rounded, as both pieces must come to the same place to the last bit.
    float grain=exp2(floor(log2(max(at_end ? own.b.at.z : own.a.at.z,1e-12)))-12.0);
    line=round(line*both/grain)*grain;
    // Where the two points would nearly fall together they are one, or a sliver between them could turn over.
    if(turn>0.0)straight=line+lean*(most>1.04*both ? most-both : 0.0);
    else if(turn>-.004)straight=line;
    else straight=left*min(radius,other>0.0 ? own.size/other : 1e9);
}

// Around the middle of a bend each pixel lies beside several pieces, as far out as they are long: the disc for that, in lengths.
const float trail_tip_size=2.5;

// Whether no two grounds lie over each other. Then each pixel is lit by one piece alone. Else the path folds over, or a
// corner is so sharp that its round has to be worked out for each pixel. `tip` is for the grounds on one side; `doubled`: a sample lies in
// the place of another.
bool trail_simple(TrailView v,float side,out vec3 tip,out bool doubled) {
    tip=vec3(0.0);doubled=false;
    float turned=0.0,reached=0.0,meet=1e9,tightest=1e9,widest=0.0;
    // The piece in hand: where it starts, its direction, length, widest rim and turn at its start.
    vec2 from=vec2(0.0),way=vec2(1.0,0.0);
    float size=0.0,rim=0.0,start=0.0;
    vec4 a,b;
    if(!trail_quick(v,0,a))return false;
    for(int i=1;i<=trail_count;i++) {
        vec2 path=vec2(0.0);
        float next=0.0,end=0.0;
        if(i<trail_count) {
            if(!trail_quick(v,i,b))return false;
            path=b.xy-a.xy;next=length(path);
            if(next<=.002*max(a.z,b.z) || next<1e-9){doubled=true;continue;}
            path/=next;
        }
        if(size>0.0) {
            if(next>0.0)end=trail_turn(way,path);
            // Around a circle all grounds end in its middle. None may go on past it.
            float narrows=start+end,deep=size/max(abs(narrows),1e-9);
            meet=min(meet,deep);reached=max(reached,min(deep,rim));
            turned+=2.0*abs(end);
            if(abs(end)>.1 || turned>3.1)return false;
            if(narrows*side>0.0) {
                widest=max(widest,rim);
                if(deep<tightest) {
                    tightest=deep;
                    tip=vec3(from+(trail_left(way)+way*start)*side*deep,-max(trail_tip_size*size,.03*deep));
                }
            }
        }
        if(i<trail_count) {
            rim=max(a.z,b.z)*texelFetch(trail_samples,ivec2(i&1023,(i>>10)*2+1),0).w;
            from=a.xy;way=path;size=next;start=end;a=b;
        }
    }
    if(widest<tightest+tip.z)tip=vec3(0.0);     // none of them comes that far
    return reached<=1.005*meet;
}

void vertex() {
    trail_at=vec3(0.0,0.0,1.0);trail_range=vec3(0.0);trail_place=vec2(0.0);
    trail_from=vec4(0.0);trail_to=vec4(0.0);trail_ends=vec4(0.0);trail_shape=vec4(0.0);
    trail_pixels=vec4(2.0/(VIEWPORT_SIZE*vec2(PROJECTION_MATRIX[0][0],PROJECTION_MATRIX[1][1])),.5*VIEWPORT_SIZE);
    // Where nothing is drawn, all vertices are in one place.
    POSITION=vec4(0.0,0.0,.5,1.0);
    int own_id=VERTEX_ID/12+1,corner=VERTEX_ID%6;
    float side=VERTEX_ID%12<6 ? 1.0 : -1.0;
    // The place after the last piece is for the disc in the middle of a bend, one for each side.
    if(own_id<=trail_count) {
        TrailView v=trail_view(PROJECTION_MATRIX,VIEW_MATRIX);
        vec3 tip;
        bool doubled,simple=trail_simple(v,side,tip,doubled);
        if(simple)trail_range=tip;
        if(own_id==trail_count && trail_range.z<0.0) {
            // A hexagon around it.
            float turn=(corner==0 ? 0.0 : corner==1 ? 5.0 : float(corner-1))*1.0471976;
            vec4 foot=v.clip*vec4(texelFetch(trail_samples,ivec2(0),0).xyz,1.0);
            vec4 start;
            trail_quick(v,0,start);
            vec2 at=tip.xy+vec2(cos(turn),sin(turn))*tip.z*-1.16-start.xy;
            POSITION=foot+(transform_alignment ? v.clip*vec4(v.x*at.x+v.y*at.y,0.0) : vec4(at*foot.w,0.0,0.0));
            trail_at=POSITION.xyw;
            POSITION.xy*=vec2(PROJECTION_MATRIX[0][0],PROJECTION_MATRIX[1][1]);
        }
        // The own piece and those next to it.
        TrailSpot last;
        last.id=-1;
        TrailPiece none;
        none.size=0.0;none.open=false;none.start=0.0;none.end=0.0;
        TrailPiece before=none,own=none,after=none,s;
        bool from=false,to=false;       // whether they are joined to it
        int found=0;
        for(int i=simple && !doubled ? max(own_id-3,0) : 0;i<trail_count && found<3;i++) {
            if(!trail_next(v,last,i,s))continue;
            if(found==2){trail_join(after,s);found=3;}
            if(found==1){to=trail_join(own,s);after=s;found=2;}
            if(found==0) {
                if(i>own_id)break;
                before=own;own=s;from=trail_join(before,own);
                if(i==own_id)found=1;
            }
        }
        if(found>0 && own.size>0.0) {
            vec2 points[6];
            points[0]=own.a.at.xy;points[1]=own.b.at.xy;
            trail_corner(before,own,from,false,side,points[2],points[3]);
            trail_corner(own,after,to,true,side,points[5],points[4]);
            points[2]+=points[0];points[3]+=points[0];points[4]+=points[1];points[5]+=points[1];
            if(!simple) {
                // Which pieces reach into this ground? It is made a little larger, as each pixel then finds out whose it is.
                float more=.15*max(own.a.at.z,own.b.at.z);
                vec2 back=from ? trail_onward(before,own)*more : vec2(0.0),onward=to ? trail_onward(own,after)*more : vec2(0.0);
                for(int i=0;i<6;i++)points[i]+=(i==1 || i>3 ? onward : -back)+(i<2 ? vec2(0.0) : trail_left(own.way)*side*more);
                ivec2 range=ivec2(own_id-1,own_id);
                last.id=-1;
                for(int i=0;i<trail_count;i++) {
                    if(!trail_next(v,last,i,s) || s.size==0.0)continue;
                    vec2 low=vec2(1e9),high=vec2(-1e9);
                    for(int point=0;point<6;point++) {
                        vec2 at=trail_beside(s,points[point]);
                        low=min(low,at);high=max(high,at);
                    }
                    // With its round ends.
                    float radius=max(s.a.at.z,s.b.at.z)*s.b.look.y;
                    if(all(lessThan(low,vec2(s.size+radius,radius))) && all(greaterThan(high,vec2(-radius))))range=ivec2(min(range.x,s.a.id),max(range.y,i));
                }
                trail_range=vec3(ivec3(max(range.x-1,0),min(range.y+1,trail_count-1),own_id));
            }
            // Place the vertex.
            bool at_end=corner==1 || corner>3;
            TrailSpot foot=own.a;
            if(at_end)foot=own.b;
            vec2 at=points[corner]-foot.at.xy;
            trail_from=own.a.color;trail_to=own.b.color;
            trail_ends=vec4(own.a.look.x,own.b.look.x,own.a.at.z,own.b.at.z);
            trail_shape=vec4(own.size,max(own.start*side,0.0),max(own.end*side,0.0),own.b.w/own.a.w);
            trail_place=trail_beside(own,points[corner])*foot.w;
            POSITION=foot.clip+(transform_alignment ? v.clip*vec4(v.x*at.x+v.y*at.y,0.0) : vec4(at*foot.clip.w,0.0,0.0));
            trail_at=POSITION.xyw;
            POSITION.xy*=vec2(PROJECTION_MATRIX[0][0],PROJECTION_MATRIX[1][1]);
        }
    }
}

// Nothing past the rim.
vec4 trail_shade(float along,float across,vec4 color) {
    if(abs(across)>=1.0)return vec4(0.0);
    vec4 seen=trail_look(vec2(along,.5+.5*across),color);
    return vec4(seen.rgb*seen.a,seen.a);
}
// Whether p, `along` beside a piece, is near enough for its light, or a little further: that of the next piece may be wider.
bool trail_within(TrailPiece s,vec2 p,float along) {
    if(s.size==0.0)return false;
    float share=clamp(along/s.size,0.0,1.0);
    return distance(p,mix(s.a.at.xy,s.b.at.xy,share))<mix(s.a.at.z,s.b.at.z,share)*s.b.look.y*1.1;
}
// The light at a place where the path folds over. It is drawn once, on the ground of the first piece that has one there.
vec4 trail_folded(TrailView v,vec2 p,ivec3 range) {
    vec4 light=vec4(0.0),brightest=vec4(0.0);
    TrailSpot last;
    last.id=-1;
    TrailPiece now,s;
    now.size=0.0;now.open=false;now.b.id=0;
    vec2 at=vec2(0.0);
    bool begun=false;       // the pixel lies past the line at the start of `now`
    for(int i=range.x;i<=range.y+1;i++) {
        s.size=0.0;s.open=false;
        if(i<=range.y && !trail_next(v,last,i,s))continue;
        bool joined=trail_join(now,s);
        vec2 next=trail_beside(s,p);
        // The line between two pieces must be the same for both, or a pixel on it would be drawn twice or not at all.
        bool ended=joined ? dot(p-s.a.at.xy,trail_onward(now,s))>=0.0 : at.x>now.size;
        bool mine=begun && !ended && trail_within(now,p,at.x);
        if(now.size>0.0 && (now.b.id<range.z ? mine : now.b.id==range.z && !mine))return vec4(0.0);
        begun=joined ? ended : next.x>=0.0 && (now.b.id>0 || range.x==0);
        if(s.size>0.0) {
            float share=next.x/s.size,radius=mix(s.a.at.z,s.b.at.z,share),far=distance(p,s.a.at.xy);
            bool ahead=next.x<0.0;
            if(!ahead && next.x<s.size && abs(next.y)<radius) {
                float deep=share*s.a.w/(share*s.a.w+(1.0-share)*s.b.w);
                vec4 own=trail_shade(mix(s.a.look.x,s.b.look.x,deep),next.y/radius,mix(s.a.color,s.b.color,deep));
                light+=own;brightest=max(brightest,own);
            }
            // Outside a bend neither piece reaches the pixel: a round corner. Inside it both do: one too many.
            if(joined && far<s.a.at.z && (at.x>=now.size)==ahead) {
                vec4 corner=trail_shade(s.a.look.x,(ahead==(s.start>=0.0) ? -far : far)/s.a.at.z,s.a.color);
                light+=ahead ? corner : -corner;
                if(ahead)brightest=max(brightest,corner);
            }
        }
        now=s;at=next;
    }
    return clamp(light,vec4(0.0),brightest);
}

void trail_quick_look(int i,out vec4 color,out float along) {
    vec4 more=texelFetch(trail_samples,ivec2(i&1023,(i>>10)*2+1),0);
    color=vec4(trail_two(more.x),trail_two(more.y));along=more.z;
}
// The same light near the middle of a bend, where all pieces are there, in sight and joined.
vec4 trail_middle(TrailView v,vec2 p) {
    vec4 light=vec4(0.0),brightest=vec4(0.0),a,b,color;
    trail_quick(v,0,a);
    float along,away=dot(p-trail_range.xy,p-trail_range.xy);
    int last=0,was=2;           // whether p lay before the start of the piece before this one, beside it or past its end: -1, 0, 1
    vec2 before=vec2(0.0);
    for(int i=1;i<trail_count;i++) {
        trail_quick(v,i,b);
        vec2 way=b.xy-a.xy,to=p-a.xy;
        float size=dot(way,way),least=.002*max(a.z,b.z);
        if(size<=max(least*least,1e-18))continue;
        float at=dot(to,way);
        int now=at<0.0 ? -1 : at>=size ? 1 : 0;
        // Before the start of the first piece no other comes near, and after the pieces beside it only those across the middle.
        if(now<0 && (was==2 || (was==0 && away>1.5*size)))break;
        // Outside a bend neither piece reaches the pixel: a round corner. Inside it both do: one too many.
        if(was<2 && (was==1)==(now<0)) {
            float far=length(to);
            if(far<a.z) {
                trail_quick_look(last,color,along);
                bool left=before.x*way.y>=before.y*way.x;
                vec4 corner=trail_shade(along,((now<0)==left ? -far : far)/a.z,color);
                light+=now<0 ? corner : -corner;
                if(now<0)brightest=max(brightest,corner);
            }
        }
        if(now==0) {
            float share=at/size,across=(way.x*to.y-way.y*to.x)*inversesqrt(size)/mix(a.z,b.z,share);
            if(abs(across)<1.0) {
                float deep=share*a.w/(share*a.w+(1.0-share)*b.w),end;
                vec4 other;
                trail_quick_look(last,color,along);trail_quick_look(i,other,end);
                vec4 own=trail_shade(mix(along,end,deep),across,mix(color,other,deep));
                light+=own;brightest=max(brightest,own);
            }
        }
        a=b;last=i;was=now;before=way;
    }
    return clamp(light,vec4(0.0),brightest);
}

// For fragment(): the light there, multiplied by its opacity, and its depth. Takes the camera, UV and FRAGCOORD.z.
vec4 trail_light(mat4 projection,mat4 camera,vec2 uv,float here,out float depth) {
    depth=here;
    if(trail_range.z!=0.0) {
        bool middle=trail_shape.x==0.0;
        TrailView v;
        if(middle || trail_range.z>0.0 || transform_alignment)v=trail_view(projection,camera);
        // The middle of the pixel to the last bit, as each piece that comes here has to work with the same place.
        vec2 p=(floor(trail_at.xy/trail_at.z/trail_pixels.xy+trail_pixels.zw)+.5-trail_pixels.zw)*trail_pixels.xy;
        if(transform_alignment) {
            // From the picture back to the trail's own plane.
            vec3 on=inverse(mat3((v.clip*vec4(v.x,0.0)).xyw,(v.clip*vec4(v.y,0.0)).xyw,(v.clip*vec4(v.origin,1.0)).xyw))*vec3(p,1.0);
            p=on.xy/on.z;
        }
        // The disc in the middle of a bend and the grounds around it share no pixel and leave none out.
        if(trail_range.z>0.0)return trail_folded(v,p,ivec3(trail_range));
        if((distance(p,trail_range.xy)<-trail_range.z)!=middle)return vec4(0.0);
        if(middle)return trail_middle(v,p);
    }
    vec2 at=transform_alignment ? trail_place : trail_place/trail_at.z;
    float size=trail_shape.x,beyond=at.x-clamp(at.x,0.0,size);
    // Inside a bend the ends of the pieces lean, and so do all places between them.
    vec2 lean=trail_shape.yz*abs(at.y);
    float share=clamp((at.x-lean.x)/max(size-lean.x-lean.y,1e-9),0.0,1.0),deep=share/(share+(1.0-share)*trail_shape.w);
    float far=beyond==0.0 ? at.y : length(vec2(beyond,at.y))*(at.y<0.0 ? -1.0 : 1.0);
    return trail_shade(mix(trail_ends.x,trail_ends.y,deep),far/max(mix(trail_ends.z,trail_ends.w,share),1e-9),mix(trail_from,trail_to,deep));
}
""";
}
