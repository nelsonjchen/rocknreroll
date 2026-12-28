// SPDX-License-Identifier: MIT
using System.Text.Json;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

sealed partial class ParticleBridge
{
    internal static bool SupportsBox(JsonElement shape)
    {
        int type=(int)F(shape,"type");
        if(type is not (5 or 15 or 16) || F(shape,"randomDirectionAmount")!=0
            || F(shape,"sphericalDirectionAmount")!=0 || F(shape,"randomPositionAmount")!=0)return false;
        // Retain the existing volume path. Boundary shapes currently cover the
        // shipped zero-thickness, untextured Goldstar effects only.
        if(type==5)return true;
        if(shape.TryGetProperty("alignToDirection",out var align) && align.GetBoolean())return false;
        if(shape.TryGetProperty("m_Texture",out var texture) && texture.TryGetProperty("m_PathID",out var id) && id.GetInt64()!=0)return false;
        return !shape.TryGetProperty("boxThickness",out var thickness)
            || (F(thickness,"x")==0 && F(thickness,"y")==0 && F(thickness,"z")==0);
    }

    // Unit box, centered on zero, before the source shape's TRS. Box particles
    // travel along +Z even when born on a side face/edge. Retail random streams
    // and boundary-selection weights are not recovered; this restores the
    // authored boundary topology without substituting a volume emitter.
    internal static U.Vector3 SampleBox(int type,float x,float y,float z,int boundary)
    {
        var point=new U.Vector3(x-.5f,y-.5f,z-.5f);
        if(type==15)
        {
            float side=(boundary&1)==0?-.5f:.5f;
            switch(boundary/2){case 0:point.x=side;break;case 1:point.y=side;break;case 2:point.z=side;break;}
        }
        else if(type==16)
        {
            float first=(boundary&1)==0?-.5f:.5f,second=(boundary&2)==0?-.5f:.5f;
            switch(boundary/4)
            {
                case 0:point.y=first;point.z=second;break;
                case 1:point.x=first;point.z=second;break;
                case 2:point.x=first;point.y=second;break;
            }
        }
        return point;
    }
}
