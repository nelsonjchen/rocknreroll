using System;
using System.Collections;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host;

public class CancellingCoroutineOwner : U.MonoBehaviour
{
    public int entered, after;
    public IEnumerator Run(bool deactivate, bool yieldsAfterStop)
    {
        yield return null;
        entered++;
        if (deactivate) gameObject.SetActive(false); else StopAllCoroutines();
        if (yieldsAfterStop) { yield return null; after++; }
    }
    public IEnumerator Nested()
    {
        yield return Run(false, false);
        after++;
    }
    public IEnumerator Await(U.Coroutine child)
    {
        yield return child;
        after++;
    }
}

public partial class CoroutineCancellationContract : Node
{
    public override void _Ready()
    {
        try
        {
            int checks = 0;
            void Check(bool yes, string label) { checks++; if (!yes) throw new Exception(label); }
            foreach (bool deactivate in new[] { false, true })
            foreach (bool yieldsAfterStop in new[] { false, true })
            {
                var owner = new U.GameObject("cancelling owner").AddComponent<CancellingCoroutineOwner>();
                var routine = owner.StartCoroutine(owner.Run(deactivate, yieldsAfterStop));
                U.PlayerLoop.Frame(1f / 60); U.PlayerLoop.Frame(1f / 60);
                Check(routine.done && owner.entered == 1 && owner.after == 0, "Self cancellation survives MoveNext returning true or false");
            }
            var nested = new U.GameObject("nested owner").AddComponent<CancellingCoroutineOwner>();
            var child = nested.StartCoroutine(nested.Nested());
            var waiter = new U.GameObject("other owner").AddComponent<CancellingCoroutineOwner>();
            waiter.StartCoroutine(waiter.Await(child));
            U.PlayerLoop.Frame(1f / 60); U.PlayerLoop.Frame(1f / 60);
            Check(child.done && nested.entered == 1 && nested.after == 0, "Nested stop clears parent stack without resuming parent");
            Check(waiter.after == 1, "Another owner waiting for cancelled coroutine resumes once");
            GD.Print($"CoroutineCancellationContract PASS {checks}"); GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
