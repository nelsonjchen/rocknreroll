using System;
using System.Collections.Generic;
using Godot;
using U=UnityEngine;
using UI=UnityEngine.UI;

namespace KatamariReroll.Host;

public partial class ComponentSnapshotContract : Node
{
    static int Count(U.GameObject go)
    {
        int count=0;
        using var snapshot=go.SnapshotComponents<UI.Graphic>();
        foreach(var component in snapshot) count++;
        return count;
    }
    static int First(U.GameObject go)
    {
        using var snapshot=go.SnapshotComponents<UI.Graphic>();
        foreach(var component in snapshot) return component.GetInstanceID();
        return 0;
    }
    public override void _Ready()
    {
        try
        {
            int checks=0;
            void Check(bool yes,string message){checks++;if(!yes)throw new Exception(message);}
            var go=new U.GameObject("component-snapshot",true);
            // The asset loader attaches before field population/OnEnable.
            // Its CanvasRenderer may be created lazily by the first draw.
            var first=new UI.RawImage();go.AttachComponent(first);
            var second=new UI.RawImage();go.AttachComponent(second);
            go.AddComponent<U.CanvasGroup>();
            Check(go.GetComponent<U.CanvasRenderer>()==null,"Fixture exercises lazy renderer creation");
            var publicSnapshot=go.GetComponents<UI.Graphic>();
            var seen=new List<UI.Graphic>();
            UI.RawImage added=null;
            using(var snapshot=go.SnapshotComponents<UI.Graphic>())
                foreach(var graphic in snapshot)
                {
                    seen.Add(graphic);
                    if(ReferenceEquals(graphic,first))
                    {
                        Check(first.canvasRenderer!=null,"Drawing can attach a lazy CanvasRenderer during the walk");
                        added=go.AddComponent<UI.RawImage>();
                        U.Object.DestroyImmediate(second);
                        using var nested=go.SnapshotComponents<UI.Graphic>();
                        var current=new List<UI.Graphic>();foreach(var item in nested)current.Add(item);
                        Check(current.Count==2&&ReferenceEquals(current[0],first)&&ReferenceEquals(current[1],added),"Nested snapshot observes add/destroy in component order");
                    }
                }
            Check(seen.Count==2&&ReferenceEquals(seen[0],publicSnapshot[0])&&ReferenceEquals(seen[1],publicSnapshot[1]),"Outer and public snapshots retain their original references after mutations");
            Check(!second&&Count(go)==2,"Later snapshots exclude destroyed components");
            added.enabled=false;go.SetActive(false);
            Check(Count(go)==2,"Component query membership includes disabled/inactive graphics");
            go.SetActive(true);
            var all=go.GetComponents<U.Component>();int index=0;
            using(var snapshot=go.SnapshotComponents<U.Component>())
                foreach(var component in snapshot)Check(ReferenceEquals(component,all[index++]),"Base component query preserves exact public order");
            Check(index==all.Length,"Base component query count");
            var empty=new U.GameObject("empty-snapshot");
            Check(Count(empty)==0&&First(empty)==0,"Empty query/early return");
            int firstId=first.GetInstanceID();
            for(int i=0;i<200;i++){Count(go);First(go);Count(empty);First(empty);}
            long begin=GC.GetAllocatedBytesForCurrentThread();int total=0;
            for(int i=0;i<1000;i++){total+=Count(go);total+=First(go)==firstId?1:0;total+=Count(empty)+First(empty);}
            long allocated=GC.GetAllocatedBytesForCurrentThread()-begin;
            Check(total==3000,"Warmed full/early-return/empty queries retain results");
            Check(allocated==0,"Warmed component snapshots allocated "+allocated+" bytes");
            U.Object.DestroyImmediate(go);U.Object.DestroyImmediate(empty);
            GD.Print($"COMPONENT_SNAPSHOT_CONTRACT_PASS {checks}");GetTree().Quit();
        }
        catch(Exception error){GD.PushError(error.ToString());GetTree().Quit(1);}
    }
}
