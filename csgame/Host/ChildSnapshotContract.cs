using System;
using System.Collections.Generic;
using Godot;
using U=UnityEngine;

namespace KatamariReroll.Host;

/// Opt-in host traversal checks; public Transform enumeration stays independent.
public partial class ChildSnapshotContract : Node
{
    static int Walk(U.Transform root)
    {
        int count=1;
        using var children=root.SnapshotChildren();
        foreach(var child in children) count+=Walk(child);
        return count;
    }
    static int First(U.Transform root)
    {
        using var children=root.SnapshotChildren();
        foreach(var child in children) return child.GetInstanceID();
        return 0;
    }
    public override void _Ready()
    {
        try
        {
            int checks=0;
            void Check(bool yes,string message){checks++;if(!yes)throw new Exception(message);}
            var root=new U.GameObject("snapshot-root").transform;
            var other=new U.GameObject("other-root").transform;
            U.Transform Child(U.Transform parent,string name)
            {var child=new U.GameObject(name).transform;child.SetParent(parent,false);return child;}
            var a=Child(root,"a");var b=Child(root,"b");var c=Child(root,"c");var d=Child(root,"d");
            var publicSnapshot=root.GetEnumerator();
            var seen=new List<U.Transform>();
            using(var snapshot=root.SnapshotChildren())
            {
                foreach(var child in snapshot)
                {
                    seen.Add(child);
                    if(ReferenceEquals(child,a))
                    {
                        c.SetParent(other,false);b.SetAsLastSibling();
                        var added=Child(root,"new");added.SetSiblingIndex(1);
                        using var nested=root.SnapshotChildren();
                        var names=new List<string>();foreach(var current in nested)names.Add(current.name);
                        Check(string.Join(",",names)=="a,new,d,b","Nested snapshot sees current sibling order");
                        U.Object.DestroyImmediate(c.gameObject);
                    }
                }
            }
            Check(seen.Count==4&&ReferenceEquals(seen[0],a)&&ReferenceEquals(seen[1],b)&&ReferenceEquals(seen[2],c)&&ReferenceEquals(seen[3],d),"Outer snapshot survives reparent/add/reorder/destroy callbacks");
            Check(!c,"Destroyed child remains a reference only in the older snapshots");
            int index=0;while(publicSnapshot.MoveNext())Check(ReferenceEquals(publicSnapshot.Current,seen[index++]),"Public enumerator retains its own frozen order");
            Check(index==4,"Public enumeration count remains unchanged");
            using(var empty=other.SnapshotChildren())
            {int count=0;foreach(var child in empty)count++;Check(count==0,"Empty snapshot");}

            var tree=new U.GameObject("wide-tree").transform;
            for(int i=0;i<40;i++){var branch=Child(tree,"branch");Child(branch,"left");Child(branch,"right");}
            Check(Walk(tree)==121,"Nested pooled snapshots remain independent across bucket sizes");
            int first=tree.GetChild(0).GetInstanceID();
            for(int i=0;i<200;i++){Walk(tree);First(tree);First(other);}
            long begin=GC.GetAllocatedBytesForCurrentThread();int total=0;
            for(int i=0;i<1000;i++){total+=Walk(tree);total+=First(tree)==first?1:0;total+=First(other);}
            long allocated=GC.GetAllocatedBytesForCurrentThread()-begin;
            Check(total==122000,"Warmed full/early-return/empty traversals retain their results");
            Check(allocated==0,"Warmed snapshot traversal allocated "+allocated+" bytes");
            U.Object.DestroyImmediate(root.gameObject);U.Object.DestroyImmediate(other.gameObject);U.Object.DestroyImmediate(tree.gameObject);
            GD.Print($"CHILD_SNAPSHOT_CONTRACT_PASS {checks}");GetTree().Quit();
        }
        catch(Exception error){GD.PushError(error.ToString());GetTree().Quit(1);}
    }
}
