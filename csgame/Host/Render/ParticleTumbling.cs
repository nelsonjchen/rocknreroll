// SPDX-License-Identifier: MIT
using Godot;
using U=UnityEngine;

namespace KatamariReroll.Host.Render;

/// Billboards that face the camera but turn about all three of their own axes:
/// the combo confetti (Ef_Chain04). Those turned about Z alone spin in the shader.
sealed partial class ParticleBridge
{
    bool Tumbles()=>rotation3D && !(Zero(rotationX) && Zero(rotationY) && (!separateRotation || Zero(angularX) && Zero(angularY)));
    static bool Zero(U.MinMaxCurve curve)=>curve.mode switch
    {
        U.ParticleSystemCurveMode.Constant=>curve.constantMax==0,
        U.ParticleSystemCurveMode.TwoConstants=>curve.constantMin==0 && curve.constantMax==0,
        _=>false,
    };

    /// The piece's sides in view axes (right, up, towards the camera). Unity turns a
    /// billboard's corners by the negative angles: about Z, then X, then Y
    /// (2018.1.9f2, its routine run alone with known angles). That Unity takes this
    /// routine for the confetti is not shown, nor compared with a REROLL picture.
    internal static Basis TumblingBasis(U.Vector3 degrees,U.Vector3 size)
    {
        var turn=U.Quaternion.Euler(degrees*-1);
        static Vector3 Axis(U.Vector3 v)=>new(v.x,v.y,v.z);
        return new Basis(Axis(turn*new U.Vector3(size.x,0,0)),Axis(turn*new U.Vector3(0,size.y,0)),Axis(turn*new U.Vector3(0,0,size.z)));
    }
}
