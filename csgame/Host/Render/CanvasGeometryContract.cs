// SPDX-License-Identifier: MIT
using System;
using Godot;
using U=UnityEngine;
using UI=UnityEngine.UI;
namespace KatamariReroll.Host.Render;

// Opt-in geometry check for screen-space camera canvases with mesh children.
public partial class CanvasGeometryContract:Node
{
    public override void _Ready()
    {
        try
        {
            int checks=0;
            void Check(bool value,string message){checks++;if(!value)throw new Exception(message);}
            var camera=new U.GameObject("camera").AddComponent<U.Camera>();
            camera.fieldOfView=20;camera.transform.position=new U.Vector3(2,3,4);
            camera.transform.rotation=U.Quaternion.Euler(10,30,5);
            var go=new U.GameObject("camera-canvas",true);
            var canvas=go.AddComponent<U.Canvas>();canvas.renderMode=U.RenderMode.ScreenSpaceCamera;canvas.worldCamera=camera;canvas.planeDistance=100;
            var scaler=go.AddComponent<UI.CanvasScaler>();scaler.uiScaleMode=UI.CanvasScaler.ScaleMode.ScaleWithScreenSize;scaler.referenceResolution=new U.Vector2(1920,1080);
            var root=(U.RectTransform)go.transform;root.localScale=new U.Vector3(.0166327f,.0166327f,.0166327f);
            void Corners(float worldHeight,float aspect=16f/9)
            {
                var corners=new U.Vector3[4];root.GetWorldCorners(corners);
                var expected=new[]{new U.Vector2(-1,-1),new U.Vector2(-1,1),new U.Vector2(1,1),new U.Vector2(1,-1)};
                for(int i=0;i<4;i++)
                {
                    var local=U.Quaternion.Inverse(camera.transform.rotation)*(corners[i]-camera.transform.position);
                    Check((local-new U.Vector3(expected[i].x*worldHeight*aspect/2,expected[i].y*worldHeight/2,canvas.planeDistance)).magnitude<.0002f,"Canvas corner matches camera plane "+i);
                }
            }
            NativeCanvas.PrepareRoot(canvas,1280,720);
            Check(root.rect.size==new U.Vector2(1920,1080),"CanvasScaler logical resolution");
            Check(Math.Abs(canvas.scaleFactor-2f/3)<.00001f,"Canvas scaleFactor matches pixel mapping");
            float height=200*MathF.Tan(10*U.Mathf.Deg2Rad);Corners(height);
            root.pivot=new U.Vector2(.1f,.8f);NativeCanvas.PrepareRoot(canvas,1280,720);Corners(height);
            camera.orthographic=true;camera.orthographicSize=8;canvas.planeDistance=12;NativeCanvas.PrepareRoot(canvas,1920,1080);Corners(16);
            var parent=new U.GameObject("scaled-parent");parent.transform.localScale=new U.Vector3(2,3,4);parent.transform.rotation=camera.transform.rotation;
            root.SetParent(parent.transform,false);NativeCanvas.PrepareRoot(canvas,1280,720);Corners(16);
            camera.targetTexture=new U.RenderTexture(400,300,0);camera.rect=new U.Rect(.25f,0,.5f,1);
            NativeCanvas.PrepareRoots(1280,720);Corners(16,2f/3);
            Check((root.rect.size-new U.Vector2(1920,2880)).magnitude<.001f,"Camera viewport within render target drives logical canvas dimensions");
            var child=new U.GameObject("nested",true);child.transform.SetParent(root,false);var nested=child.AddComponent<U.Canvas>();
            nested.renderMode=U.RenderMode.ScreenSpaceCamera;nested.worldCamera=camera;child.transform.localPosition=new U.Vector3(10,20,0);
            var position=child.transform.localPosition;NativeCanvas.PrepareRoots(1280,720);
            Check(child.transform.localPosition==position,"Nested canvases retain authored local transform");
            canvas.renderMode=U.RenderMode.WorldSpace;root.sizeDelta=new U.Vector2(30,40);NativeCanvas.PrepareRoots(1280,720);
            Check(root.sizeDelta==new U.Vector2(30,40),"World canvas is not viewport-driven");
            // UI_Kinoko was serialized at 640x480, but its original cursor
            // uses Transform.position as screen pixels for 3D cousin picking.
            var overlayGo=new U.GameObject("overlay-cursor-canvas",true);
            var overlay=overlayGo.AddComponent<U.Canvas>();overlay.renderMode=U.RenderMode.ScreenSpaceOverlay;
            var overlayRoot=(U.RectTransform)overlayGo.transform;
            overlayRoot.position=new U.Vector3(320,240,0);overlayRoot.localScale=U.Vector3.one/3;
            overlayRoot.sizeDelta=new U.Vector2(1920,1440);
            var overlayScaler=overlayGo.AddComponent<UI.CanvasScaler>();overlayScaler.uiScaleMode=UI.CanvasScaler.ScaleMode.ScaleWithScreenSize;overlayScaler.referenceResolution=new U.Vector2(1920,1080);
            void OverlayCorners(int width,int height)
            {
                NativeCanvas.PrepareRoot(overlay,width,height);
                var corners=new U.Vector3[4];overlayRoot.GetWorldCorners(corners);
                var expected=new[]{U.Vector3.zero,new U.Vector3(0,height,0),new U.Vector3(width,height,0),new U.Vector3(width,0,0)};
                for(int i=0;i<4;i++)Check((corners[i]-expected[i]).magnitude<.001f,"Overlay world corner is a screen-pixel corner "+i);
            }
            OverlayCorners(1280,720);
            var cursor=new U.GameObject("cursor",true);cursor.transform.SetParent(overlayRoot,false);
            cursor.transform.localPosition=new U.Vector3(-105,397.5f,0);
            Check((cursor.transform.position-new U.Vector3(570,625,0)).magnitude<.001f,"Original cursor world position reaches cousin screen target");
            overlayRoot.pivot=new U.Vector2(.2f,.8f);OverlayCorners(1920,1080);
            var overlayParent=new U.GameObject("overlay-scaled-parent");overlayParent.transform.localScale=new U.Vector3(2,3,4);
            overlayParent.transform.position=new U.Vector3(30,40,50);overlayRoot.SetParent(overlayParent.transform,false);OverlayCorners(1280,720);
            GD.Print($"CANVAS_GEOMETRY_CONTRACT_PASS {checks}");GetTree().Quit();
        }
        catch(Exception e){GD.PushError(e.ToString());GetTree().Quit(1);}
    }
}
