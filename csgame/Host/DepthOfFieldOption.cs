using System;
using MyGame;
using U = UnityEngine;
using UnityEngine.SceneManagement;

namespace KatamariReroll.Host;

/// REROLL's Quality screen still carries a "Depth of Field" row (setting 6,
/// text UI_SYS_215, saved in quality.setting, on by default) that REROLL
/// shipped hidden at the bottom of the list, below Vignette. The port
/// restores the effect (Render/DepthOfField), so it shows the row again and
/// links it into the screen's vertical focus wrap:
/// Vignette -> Depth of Field -> Resolution. Renderers without depth of
/// field (Compatibility) keep REROLL's hidden row.
public static class DepthOfFieldOption
{
    const int Row = 6;

    public static void Install() => SceneManager.sceneLoaded += Loaded;

    static void Loaded(Scene scene, LoadSceneMode mode)
    {
        if (scene.name != "Quality" || !Render.DepthOfField.Supported || OptionsPage.Active) return;
        var manager = Array.Find(scene.GetRootGameObjects(), go => go.name == "Manager");
        var panel = manager ? manager.GetComponentInChildren<UguiUtility>(true) : null;
        if (panel == null)
            foreach (var root in scene.GetRootGameObjects())
                if ((panel = root.GetComponentInChildren<UguiUtility>(true)) != null) break;
        if (panel == null) return;
        var label = panel.transform.FindDeep("TextItem" + Row);
        var value = panel.transform.FindDeep("TextItemExp" + Row);
        var left = panel.transform.FindDeep("Button" + Row + "L");
        var right = panel.transform.FindDeep("Button" + Row + "R");
        var above = panel.transform.FindDeep("TextItem7")?.GetComponent<UguiFocus>();
        var valueAbove = panel.transform.FindDeep("TextItemExp7")?.GetComponent<U.UI.Text>();
        var top = panel.transform.FindDeep("TextItem0")?.GetComponent<UguiFocus>();
        var focus = label?.GetComponent<UguiFocus>();
        if (value == null || left == null || right == null || above == null || valueAbove == null || top == null || focus == null) return;
        foreach (var part in new[] { label, value, left, right }) part.gameObject.SetActive(true);
        // REROLL never gave this row the EFIGS size fix the other rows have
        // (32 pt); match Vignette's label and value so the row lines up.
        // Their Start applies that size, so copy after the first frame.
        panel.StartCoroutine(MatchSize(label.GetComponent<U.UI.Text>(), above.GetComponent<U.UI.Text>()));
        panel.StartCoroutine(MatchSize(value.GetComponent<U.UI.Text>(), valueAbove));
        above.DownKeyMove = focus;
        focus.UpKeyMove = above;
        focus.DownKeyMove = top;
        top.UpKeyMove = focus;
    }

    static System.Collections.IEnumerator MatchSize(U.UI.Text text, U.UI.Text reference)
    {
        yield return null;
        if (text == null || reference == null) yield break;
        text.fontSize = reference.fontSize;
        text.lineSpacing = reference.lineSpacing;
    }

    static U.Transform FindDeep(this U.Transform parent, string name)
    {
        foreach (var child in parent.GetComponentsInChildren<U.Transform>(true))
            if (child.name == name) return child;
        return null;
    }
}
