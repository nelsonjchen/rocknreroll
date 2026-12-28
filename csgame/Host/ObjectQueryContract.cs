using System;
using System.Collections.Generic;
using Godot;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Opt-in logic checks: indexed global queries must match a live hierarchy walk.
public partial class ObjectQueryContract : Node
{
    class Marker : U.MonoBehaviour { }
    sealed class DerivedMarker : Marker { }
    sealed class CallbackProbe : U.MonoBehaviour
    {
        internal static Action Observe;
        void Awake() => Observe?.Invoke();
        void OnEnable() => Observe?.Invoke();
        void OnDisable() => Observe?.Invoke();
        void OnDestroy() => Observe?.Invoke();
        void OnTransformParentChanged() => Observe?.Invoke();
    }
    sealed class DestroyMutationProbe : U.MonoBehaviour
    {
        internal static bool AddChild, Observed;
        internal static DerivedMarker Created;
        void OnDestroy()
        {
            var owner = gameObject;
            if (AddChild)
            {
                owner = new U.GameObject("late child");
                owner.transform.SetParent(transform.parent, false);
            }
            var marker = owner.AddComponent<DerivedMarker>();
            Created = marker;
            // Refill the cache from a destruction callback before this branch
            // is removed. Newly added components miss DestroyTree's snapshot.
            Observed = Array.IndexOf(U.Object.FindObjectsOfType<DerivedMarker>(), marker) >= 0;
        }
    }

    public override void _Ready()
    {
        try
        {
            int checks = 0, callbacks = 0;
            void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }
            void Compare(Type type)
            {
                var expected = new List<U.Object>();
                void Walk(U.GameObject go)
                {
                    if (go == null || !go.activeSelf) return;
                    if (type == typeof(U.GameObject)) expected.Add(go);
                    else foreach (var component in go.GetComponents<U.Component>())
                        if (type.IsInstanceOfType(component)) expected.Add(component);
                    for (int i = 0; i < go.transform.childCount; i++) Walk(go.transform.GetChild(i).gameObject);
                }
                for (int i = 0; i < SceneManager.sceneCount; i++)
                    foreach (var root in SceneManager.GetSceneAt(i).GetRootGameObjects()) Walk(root);
                var actual = U.Object.FindObjectsOfType(type);
                Check(actual.Length == expected.Count, type.Name + " count");
                for (int i = 0; i < actual.Length; i++) Check(ReferenceEquals(actual[i], expected[i]), type.Name + " order " + i);
                Check(ReferenceEquals(U.Object.FindObjectOfType(type), expected.Count > 0 ? expected[0] : null), type.Name + " first");
            }
            void CompareAll()
            {
                Compare(typeof(Marker)); Compare(typeof(DerivedMarker));
                Compare(typeof(U.Component)); Compare(typeof(U.GameObject)); Compare(typeof(U.Object));
            }
            CallbackProbe.Observe = () => { callbacks++; CompareAll(); };
            CompareAll(); // Cache negative type lookups before adding subclasses.
            var root = new U.GameObject("query root");
            root.AddComponent<CallbackProbe>();
            var first = root.AddComponent<DerivedMarker>();
            var child = new U.GameObject("query child"); child.transform.SetParent(root.transform, false);
            var second = child.AddComponent<Marker>(); child.AddComponent<CallbackProbe>();
            var sibling = new U.GameObject("query sibling"); sibling.transform.SetParent(root.transform, false);
            sibling.AddComponent<DerivedMarker>();
            CompareAll();
            second.enabled = false; CompareAll(); // Disabled components remain discoverable.
            root.SetActive(false); CompareAll(); root.SetActive(true); CompareAll();
            child.SetActive(false); CompareAll(); child.SetActive(true); CompareAll();
            sibling.transform.SetAsFirstSibling(); CompareAll();
            child.transform.SetAsFirstSibling(); CompareAll();
            child.transform.SetParent(null, true); CompareAll();
            child.transform.SetAsFirstSibling(); CompareAll();
            child.transform.SetParentRaw(root.transform); SceneManager.DetachRoot(child); CompareAll();
            child.transform.SetParent(null, false); CompareAll();
            var scene = SceneManager.CreateScene("query additive");
            SceneManager.MoveGameObjectToScene(child, scene); CompareAll();
            U.Object.DontDestroyOnLoad(child); CompareAll();
            var isolated = new U.GameObject("query prefab", false, registerInActiveScene: false);
            isolated.AddComponent<DerivedMarker>(); CompareAll(); // Asset/prefab objects remain outside loaded scenes.
            var array = U.Object.FindObjectsOfType<Marker>();
            array[0] = null; CompareAll(); // Public arrays cannot mutate the index.
            U.Object.Destroy(first); CompareAll(); // Deferred destruction retains current visibility.
            U.PlayerLoop.EndOfFrame(); CompareAll();
            U.Object.DestroyImmediate(second); CompareAll();
            U.Object.DestroyImmediate(root); CompareAll();
            SceneManager.MoveGameObjectToScene(child, scene); CompareAll();
            SceneManager.UnloadSceneAsync(scene); U.PlayerLoop.Frame(0); CompareAll();
            Check(callbacks > 5, "Queries exercised inside lifecycle/parent callbacks");
            CallbackProbe.Observe = null;

            // A repeated single-result query should inspect only candidates,
            // even when the unrelated scene population is large.
            var survivor = new U.GameObject("query survivor").AddComponent<Marker>();
            for (int i = 0; i < 2000; i++) _ = new U.GameObject("unrelated");
            Check(U.Object.FindObjectOfType<Marker>() == survivor, "Large scene candidate");

            void WarmMarkerQueryDoesNotAllocate(string message)
            {
                long begin = GC.GetAllocatedBytesForCurrentThread();
                var result = U.Object.FindObjectOfType<Marker>();
                long allocated = GC.GetAllocatedBytesForCurrentThread() - begin;
                Check(result == survivor && allocated == 0, message);
            }
            var effectParent = new U.GameObject("effect parent");
            var effect = new U.GameObject("transient effect");
            effect.transform.SetParent(effectParent.transform, false);
            var effectCamera = effect.AddComponent<U.Camera>();
            var effectLight = effect.AddComponent<U.Light>();
            CompareAll(); Compare(typeof(U.Camera)); Compare(typeof(U.Light));
            var unrelated = new U.GameObject("unrelated topology");
            WarmMarkerQueryDoesNotAllocate("Unrelated root addition retains warm marker query");
            unrelated.transform.SetParent(effectParent.transform, false);
            WarmMarkerQueryDoesNotAllocate("Unrelated parenting retains warm marker query");
            unrelated.transform.SetAsFirstSibling();
            WarmMarkerQueryDoesNotAllocate("Unrelated sibling order retains warm marker query");
            unrelated.transform.SetParent(null, false);
            WarmMarkerQueryDoesNotAllocate("Unrelated unparenting retains warm marker query");
            unrelated.transform.SetAsFirstSibling();
            WarmMarkerQueryDoesNotAllocate("Unrelated root order retains warm marker query");
            var topologyScene = SceneManager.CreateScene("topology destination");
            SceneManager.MoveGameObjectToScene(unrelated, topologyScene);
            WarmMarkerQueryDoesNotAllocate("Unrelated scene move retains warm marker query");
            unrelated.transform.SetParentRaw(effectParent.transform);
            SceneManager.DetachRoot(unrelated);
            WarmMarkerQueryDoesNotAllocate("Unrelated raw parenting retains warm marker query");
            CompareAll();
            // A matching descendant arriving from outside any loaded tree must
            // invalidate a negative query even though it has no cached entry.
            var prefab = new U.GameObject("topology prefab", false, registerInActiveScene: false);
            var prefabChild = new U.GameObject("topology prefab child", false, registerInActiveScene: false);
            prefabChild.transform.SetParentRaw(prefab.transform);
            var arriving = prefabChild.AddComponent<DerivedMarker>();
            CompareAll();
            prefab.transform.SetParent(effectParent.transform, false);
            CompareAll();
            Check(Array.IndexOf(U.Object.FindObjectsOfType<DerivedMarker>(), arriving) >= 0,
                "Matching prefab descendant enters a warmed negative query");
            U.Object.DestroyImmediate(prefab); CompareAll();
            effect.AddComponent<U.BoxCollider>();
            WarmMarkerQueryDoesNotAllocate("Unrelated component addition retains warm marker query");
            CompareAll(); Compare(typeof(U.Collider));
            U.Object.DestroyImmediate(effectLight);
            WarmMarkerQueryDoesNotAllocate("Unrelated component removal retains warm marker query");
            CompareAll(); Compare(typeof(U.Light));
            U.Object.DestroyImmediate(effect);
            WarmMarkerQueryDoesNotAllocate("Unrelated branch removal retains warm marker query");
            CompareAll(); Compare(typeof(U.Camera)); Compare(typeof(U.Collider));
            Check(U.Object.FindObjectsOfType<U.Camera>().Length == 0 && effectCamera == null,
                "Destroyed branch candidates are removed from warmed queries");
            // Adding a matching subclass must still invalidate a warm negative
            // derived query and the positive base/component/object queries.
            var transientMarker = effectParent.AddComponent<DerivedMarker>();
            CompareAll();
            U.Object.DestroyImmediate(transientMarker); CompareAll();
            foreach (bool addChild in new[] { false, true })
            {
                var branch = new U.GameObject("mutating destruction");
                branch.transform.SetParent(effectParent.transform, false);
                var trigger = branch;
                if (addChild)
                {
                    trigger = new U.GameObject("nested destruction callback");
                    trigger.transform.SetParent(branch.transform, false);
                }
                trigger.AddComponent<DestroyMutationProbe>();
                DestroyMutationProbe.AddChild = addChild;
                DestroyMutationProbe.Observed = false;
                U.Object.DestroyImmediate(branch);
                Check(DestroyMutationProbe.Observed, "Destruction callback repopulated matching cache");
                Check(Array.IndexOf(U.Object.FindObjectsOfType<DerivedMarker>(), DestroyMutationProbe.Created) < 0,
                    "Late callback additions beneath a removed branch are excluded");
                CompareAll(); // The late component/child is no longer in any loaded tree.
                DestroyMutationProbe.Created = null;
            }

            long bytes = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++) _ = U.Object.FindObjectOfType<Marker>();
            Check(GC.GetAllocatedBytesForCurrentThread() == bytes, "Warm single-result queries allocate nothing");
            GD.Print($"ObjectQueryContract PASS {checks} ({callbacks} callback observations)");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
