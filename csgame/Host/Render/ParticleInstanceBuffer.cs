// SPDX-License-Identifier: MIT
using System;
using Godot;
namespace KatamariReroll.Host.Render;

// MultiMesh's 3D transform + color + custom-data layout. Publish an emitter
// in one command instead of crossing the native boundary three times per particle.
internal static class ParticleInstanceBuffer
{
    internal const int Stride=20;
    internal static bool ShouldBatch(int count,int capacity)=>count>=64 && count>=capacity/2;
    internal static void Write(Span<float> slot,Transform3D transform,Color color,Color custom)
    {
        var basis=transform.Basis;var origin=transform.Origin;
        slot[0]=basis.X.X;slot[1]=basis.Y.X;slot[2]=basis.Z.X;slot[3]=origin.X;
        slot[4]=basis.X.Y;slot[5]=basis.Y.Y;slot[6]=basis.Z.Y;slot[7]=origin.Y;
        slot[8]=basis.X.Z;slot[9]=basis.Y.Z;slot[10]=basis.Z.Z;slot[11]=origin.Z;
        slot[12]=color.R;slot[13]=color.G;slot[14]=color.B;slot[15]=color.A;
        slot[16]=custom.R;slot[17]=custom.G;slot[18]=custom.B;slot[19]=custom.A;
    }
}
