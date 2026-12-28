using System;
using Godot;
using U = UnityEngine;
using UnityEngine.SceneManagement;

namespace KatamariReroll.Host;

/// Opt-in checks for repeated component queries across membership callbacks.
public partial class ComponentLookupContract : Node
{
    interface IMarker { }
    class Marker : U.Component, IMarker { }
    class Other : U.Component { }
    class DestroyProbe : U.MonoBehaviour
    {
        [NonSerialized] public Action Destroying;
        void OnDestroy() => Destroying?.Invoke();
    }

    public override void _Ready()
    {
        try
        {
            int checks = 0;
            void Check(bool yes, string message) { checks++; if (!yes) throw new Exception(message); }
            var scene = SceneManager.CreateScene("component-lookup-contract");
            SceneManager.SetActiveScene(scene);
            var go = new U.GameObject("lookup-owner");
            void Matches<T>()
            {
                T expected = default;
                foreach (var component in go.components)
                    if (component is T value && !component.destroyed) { expected = value; break; }
                for (int repeat = 0; repeat < 3; repeat++)
                    Check(Equals(expected, go.GetComponent<T>()), "Ordered live lookup for " + typeof(T));
            }
            void All()
            {
                Matches<Marker>(); Matches<IMarker>(); Matches<Other>(); Matches<U.Component>();
                Matches<U.Transform>(); Matches<object>(); Matches<int>(); Matches<U.MeshFilter>();
            }
            All();
            var first = go.AddComponent<Marker>(); All();
            var second = go.AddComponent<Marker>(); All();
            var other = go.AddComponent<Other>(); All();
            go.SetActive(false); All(); go.SetActive(true); All();
            Check(ReferenceEquals(go.GetComponent<Marker>(), first), "First matching component wins");
            U.Object.DestroyImmediate(first); All();
            Check(ReferenceEquals(go.GetComponent<Marker>(), second), "Destroy exposes next matching component");
            U.Object.DestroyImmediate(second); All();
            Check(go.GetComponent<Marker>() == null, "Destroyed entries do not satisfy a cached hit");
            var replacement = go.AddComponent<Marker>(); All();
            Check(ReferenceEquals(go.GetComponent<Marker>(), replacement), "An append invalidates cached misses");
            var clone = U.Object.Instantiate(go);
            Check(!ReferenceEquals(clone.GetComponent<Marker>(), replacement)
                && ReferenceEquals(clone.GetComponent<Marker>()?.gameObject, clone), "Clone queries resolve clone components");

            var probe = go.AddComponent<DestroyProbe>();
            Marker late = null;
            probe.Destroying = () =>
            {
                Check(ReferenceEquals(go.GetComponent<DestroyProbe>(), probe), "OnDestroy can still find itself");
                U.Object.DestroyImmediate(replacement);
                Check(go.GetComponent<Marker>() == null, "Nested removal invalidates a cached hit");
                late = go.AddComponent<Marker>();
                Check(ReferenceEquals(go.GetComponent<Marker>(), late), "OnDestroy append is visible during callback");
            };
            U.Object.DestroyImmediate(go);
            Check(late != null && go.components.Count == 0, "Fixture appends after the destruction snapshot");
            Check(go.GetComponent<Marker>() == null, "Final tree clear discards late live cache entries");

            var hot = new U.GameObject("lookup-hot"); var filter = hot.AddComponent<U.MeshFilter>();
            for (int i = 0; i < 1000; i++) _ = hot.GetComponent<U.MeshFilter>();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10000; i++)
                if (!ReferenceEquals(hot.GetComponent<U.MeshFilter>(), filter)) throw new Exception("Warm lookup changed");
            Check(GC.GetAllocatedBytesForCurrentThread() == before, "Warm queries allocate nothing");
            U.Object.DestroyImmediate(hot); U.Object.DestroyImmediate(clone);
            GD.Print($"COMPONENT_LOOKUP_CONTRACT_PASS {checks}"); GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
