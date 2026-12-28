using System;
using System.Collections.Generic;
using Godot;
using U = UnityEngine;
namespace KatamariReroll.Host;

/// Original Title3 initializes an active-self character child beneath an inactive container.
public partial class HierarchyQueryContract : Node
{
    public override void _Ready()
    {
        try
        {
            int checks = 0; void Check(bool yes, string name) { checks++; if (!yes) throw new Exception(name); }
            var root = new U.GameObject("inactive container"); root.SetActive(false);
            var rootComponent = root.AddComponent<U.Light>();
            var child = new U.GameObject("active-self child"); child.transform.SetParent(root.transform, false);
            var childComponent = child.AddComponent<U.Camera>(); childComponent.enabled = false;
            var excluded = new U.GameObject("inactive branch"); excluded.transform.SetParent(root.transform, false); excluded.SetActive(false);
            var excludedComponent = excluded.AddComponent<U.Camera>();
            var grandchild = new U.GameObject("active descendant of inactive branch"); grandchild.transform.SetParent(excluded.transform, false); grandchild.AddComponent<U.Camera>();
            Check(root.GetComponentInChildren<U.Light>() == rootComponent, "Invocation root always searched");
            Check(root.GetComponentInChildren<U.Camera>() == childComponent, "Title3 active-self child found below inactive root");
            Check(root.GetComponentInChildren(typeof(U.Camera)) == childComponent, "Runtime type overload");
            Check(root.transform.GetComponentInChildren<U.Camera>() == childComponent, "Component forwarding");
            Check(root.GetComponentsInChildren<U.Camera>().Length == 1, "Inactive child branches excluded");
            Check(root.GetComponentsInChildren(typeof(U.Camera)).Length == 1, "Runtime type array filtering");
            var list = new List<U.Camera> { excludedComponent }; root.GetComponentsInChildren(false, list);
            Check(list.Count == 1 && list[0] == childComponent, "List results replaced with ordered matches");
            Check(root.GetComponentsInChildren<U.Camera>(true).Length == 3, "Explicit inactive inclusion");
            Check(U.Object.FindObjectsOfType<U.Camera>().Length == 0, "Global scene search still excludes inactive hierarchies");
            child.SetActive(false); Check(root.GetComponentInChildren<U.Camera>() == null, "Inactive direct children excluded");
            Check(child.GetComponentInChildren<U.Camera>() == childComponent, "Explicit inactive child root remains searchable");
            root.SetActive(true); Check(root.GetComponentsInChildren<U.Camera>().Length == 0, "Activation does not activate excluded child branches");
            GD.Print($"HierarchyQueryContract PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
