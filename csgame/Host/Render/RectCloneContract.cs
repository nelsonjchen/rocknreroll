// SPDX-License-Identifier: MIT
using System;
using Godot;
using U=UnityEngine;
namespace KatamariReroll.Host.Render;
public partial class RectCloneContract : Node {
 public override void _Ready() {
  try {
   var parent=new U.GameObject("clone-layout-parent",true);var pr=(U.RectTransform)parent.transform;pr.sizeDelta=new U.Vector2(1600,800);
   var child=new U.GameObject("viewport",true);child.transform.SetParent(pr,false);var rect=(U.RectTransform)child.transform;
   rect.anchorMin=U.Vector2.zero;rect.anchorMax=U.Vector2.one;rect.pivot=new U.Vector2(0,1);rect.sizeDelta=new U.Vector2(-67.2f,-32);rect.anchoredPosition=new U.Vector2(20,-16);
   var copy=U.Object.Instantiate(parent);var copied=(U.RectTransform)copy.transform.GetChild(0);((U.RectTransform)copy.transform).sizeDelta=new U.Vector2(1600,800);
   if(copied.anchoredPosition!=new U.Vector2(20,-16) || copied.localPosition!=new U.Vector3(-780,384,0)) throw new Exception($"clone anchors {copied.anchoredPosition} local {copied.localPosition}");
   var newParent=new U.GameObject("new-parent",true);((U.RectTransform)newParent.transform).sizeDelta=new U.Vector2(2000,1000);
   var newRoot=U.Object.Instantiate(child,newParent.transform,false);var attached=(U.RectTransform)newRoot.transform;
   if(attached.anchoredPosition!=new U.Vector2(20,-16) || attached.localPosition!=new U.Vector3(-980,484,0)) throw new Exception($"root anchors {attached.anchoredPosition} local {attached.localPosition}");
   var nested=new U.GameObject("Circle_back0");nested.transform.SetParent(parent.transform,false);
   var name=new U.GameObject("CollectedPropName");name.transform.SetParent(nested.transform,false);
   if(U.GameObject.Find("Circle_back0/CollectedPropName")!=name)throw new Exception("Relative hierarchy path must match nested anchor");
   if(U.GameObject.Find("/clone-layout-parent/Circle_back0/CollectedPropName")!=name)throw new Exception("Absolute hierarchy path must match root");
   if(U.GameObject.Find("/Circle_back0/CollectedPropName")!=null)throw new Exception("Absolute hierarchy must not match nested anchor");
   nested.SetActive(false);
   if(U.GameObject.Find("Circle_back0/CollectedPropName")!=null)throw new Exception("Inactive ancestors excluded from Find");
   nested.SetActive(true);name.SetActive(false);
   if(U.GameObject.Find("Circle_back0/CollectedPropName")!=null)throw new Exception("Inactive result excluded from Find");
   GD.Print("RECT_CLONE_CONTRACT_PASS 7");GetTree().Quit();
  } catch(Exception e) {GD.PushError(e.ToString());GetTree().Quit(1);}
 }
}
