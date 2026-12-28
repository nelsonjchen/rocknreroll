using System;
using Godot;
using U=UnityEngine;
namespace KatamariReroll.Host.Physics;

// Instantiated original menu characters must retain their authored pick shape.
public partial class ColliderCloneContract : Node
{
    public override void _Ready()
    {
        try
        {
            int checks=0;
            void Check(bool value,string name){checks++;if(!value)throw new Exception(name);}
            U.Physics.active.Clear();U.Physics.backend=new HostPhysics.QueryWorld();
            var prototype=new U.GameObject("cousin-prototype");prototype.SetActive(false);
            var box=prototype.AddComponent<U.BoxCollider>();box.center=new U.Vector3(0,1.5f,0);box.size=new U.Vector3(1.2f,2.4056f,1.2f);
            box.isTrigger=true;box.contactOffset=.03f;box.sharedMaterial=new U.PhysicMaterial();
            var copy=U.Object.Instantiate(prototype);copy.transform.position=new U.Vector3(0,0,5);copy.SetActive(true);
            var clonedBox=copy.GetComponent<U.BoxCollider>();
            Check(clonedBox.center==box.center && clonedBox.size==box.size,"Cousin box clone preserves authored offset and size");
            Check(clonedBox.isTrigger && clonedBox.contactOffset==.03f && clonedBox.sharedMaterial==box.sharedMaterial,"Collider clone preserves trigger and shared material settings");
            var origin=new U.Vector3(0,2.145f,0);
            Check(U.Physics.Raycast(origin,U.Vector3.forward,out var hit,20,-1,U.QueryTriggerInteraction.Collide) && hit.collider==clonedBox && Math.Abs(hit.distance-4.4f)<.0001f,"Ray through original cousin marker hits cloned authored box");
            Check(!U.Physics.Raycast(origin,U.Vector3.forward,out _,20,-1,U.QueryTriggerInteraction.Ignore),"Cloned trigger respects ray trigger filter");
            clonedBox.center=U.Vector3.zero;Check(box.center.y==1.5f,"Clone shape edits do not mutate prototype");
            copy.SetActive(false);

            var sphere=prototype.AddComponent<U.SphereCollider>();sphere.center=new U.Vector3(.4f,1,0);sphere.radius=.75f;
            var sphereCopy=U.Object.Instantiate(sphere);sphereCopy.transform.position=new U.Vector3(10,0,5);sphereCopy.gameObject.SetActive(true);sphereCopy.GetComponent<U.BoxCollider>().enabled=false;
            Check(sphereCopy.center==sphere.center && sphereCopy.radius==.75f,"Sphere clone preserves center and radius");
            Check(U.Physics.Raycast(new U.Vector3(10.4f,1,0),U.Vector3.forward,out hit,20) && hit.collider==sphereCopy && Math.Abs(hit.distance-4.25f)<.0001f,"Cloned sphere query uses authored radius");
            sphereCopy.gameObject.SetActive(false);

            var capsule=prototype.AddComponent<U.CapsuleCollider>();capsule.center=new U.Vector3(0,2,0);capsule.radius=.4f;capsule.height=3;capsule.direction=0;
            var capsuleCopy=U.Object.Instantiate(capsule);capsuleCopy.transform.position=new U.Vector3(20,0,5);capsuleCopy.gameObject.SetActive(true);
            capsuleCopy.GetComponent<U.BoxCollider>().enabled=false;capsuleCopy.GetComponent<U.SphereCollider>().enabled=false;
            Check(capsuleCopy.center==capsule.center && capsuleCopy.radius==.4f && capsuleCopy.height==3 && capsuleCopy.direction==0,"Capsule clone preserves offset, radius, height and axis");
            Check(U.Physics.Raycast(new U.Vector3(21,2,0),U.Vector3.forward,out hit,20) && hit.collider==capsuleCopy && Math.Abs(hit.distance-4.6f)<.0001f,"Cloned horizontal capsule retains its off-center pick surface");
            capsuleCopy.gameObject.SetActive(false);

            var mesh=prototype.AddComponent<U.MeshCollider>();mesh.sharedMesh=new U.Mesh();mesh.convex=true;mesh.enabled=false;
            var meshCopy=U.Object.Instantiate(mesh);
            Check(meshCopy.sharedMesh==mesh.sharedMesh && meshCopy.convex && !meshCopy.enabled,"Mesh clone preserves shared mesh, convex flag and disabled state");
            GD.Print($"COLLIDER_CLONE_CONTRACT_PASS {checks}");GetTree().Quit();
        }
        catch(Exception e){GD.PushError(e.ToString());GetTree().Quit(1);}
    }
}
