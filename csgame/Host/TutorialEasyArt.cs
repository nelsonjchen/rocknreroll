using System;
using System.Collections.Generic;
using MyGame.InputStatus;
using UnityEngine;
using UnityEngine.UI;

namespace KatamariReroll.Host;

/// Changes only the pictures of the moves, for Simple controls; original tutorial logic and
/// completion indicators continue to be driven by the game. REROLL has one page of keys, for Usual
/// controls: with Simple, most of what it shows does nothing (contract: easy_keys). The fast turn names the
/// trigger of the pad in use, the one whose picture stands beside it (TutorialPads): L2, LT or ZL.
public sealed class TutorialEasyArt
{
    readonly GameObject page1, page2;
    readonly Transform sourceArrow;
    readonly Transform[] motion = new Transform[4];
    readonly GameObject[] newDiagrams = new GameObject[2];
    readonly GameObject[] oldDiagrams = new GameObject[2];
    readonly GameObject[] keyboardDiagrams = new GameObject[2];
    readonly GameObject[] keyDiagrams = new GameObject[2];
    /// The page of keys is also the one for Usual controls: what is there for each of the two.
    readonly List<GameObject> usualKeys = new(), simpleKeys = new();
    readonly Text turn;
    readonly string turnWords;
    int padSlot = -1;
    bool? lastPad;
    bool lastSimple;
    bool? lastPulse;

    static readonly string[][] Labels = {
        new[] { "左右を向く", "Turn", "Tourner", "Drehen", "Ruota", "Girar", "轉向" },
        new[] { "急回り", "Fast turn", "Rotation rapide", "Schnell drehen", "Rotazione rapida", "Girar rápido", "快速轉向" },
        new[] { "横に転がす", "Shift sideways", "Déplacement latéral", "Seitwärts", "Movimento laterale", "Hacia los lados", "側移" }
    };

    public TutorialEasyArt(GameObject page1, GameObject page2, GameObject keys, int language)
    {
        this.page1 = page1; this.page2 = page2;
        sourceArrow = page1.transform.Find("1/Image1");
        if (sourceArrow == null) return;
        for (int i = 1; i <= 4; i++)
        {
            var box = page1.transform.Find(i.ToString());
            var first = box?.Find("Image1"); var second = box?.Find("Image2");
            if (first == null || second == null) continue;
            second.gameObject.SetActive(false);
            SetPosition(first, 0, -30);
            AddText(box, "L", -54, -30, 32);
        }
        for (int i = 6; i <= 8; i++)
        {
            var box = page1.transform.Find(i.ToString());
            if (box == null) continue;
            for (int j = 0; j < box.childCount; j++)
            {
                var child = box.GetChild(j);
                if (child.name != "ImageBack" && child.name != "Text1") child.gameObject.SetActive(false);
            }
            var text = box.Find("Text1")?.GetComponent<Text>();
            if (text != null)
            {
                var localizer = text.GetComponent<UITextLocalizer>(); if (localizer != null) localizer.enabled = false;
                text.text = Labels[i - 6][Math.Clamp(language, 0, 6)];
                if (i == 7) (turn, turnWords) = (text, text.text);
            }
            if (i == 8)
            {
                // The left stick to the side. Its click turns the Prince round the katamari: that is box 7's move.
                AddArrow(box, -25, -40, 90);
                AddArrow(box, 25, -40, -90);
                AddText(box, "L", -65, -40, 28);
            }
            else
            {
                AddArrow(box, -25, -40, 0);
                AddArrow(box, 25, -40, 180);
                AddText(box, "R", -65, -40, 28);
            }
        }
        for (int i = 0; i < 2; i++)
        {
            var box = page2.transform.Find(i == 0 ? "1" : "3");
            if (box == null) continue;
            if (box.GetComponent<TutorialPadKeyboardCheck>() is { } check) check.enabled = false; // it shows REROLL's pictures
            oldDiagrams[i] = box.Find(i == 0 ? "window3" : "window1")?.gameObject;
            keyboardDiagrams[i] = box.Find(i == 0 ? "window3Keyboard" : "window1Keyboard")?.gameObject;
            var diagram = new GameObject("EasyDiagram", true);
            diagram.transform.SetParent(box, false); diagram.SetActive(false); newDiagrams[i] = diagram;
            motion[2*i] = AddArrow(diagram.transform, -40, -32, i == 0 ? -90 : 90);
            motion[2*i+1] = AddArrow(diagram.transform, 40, -32, i == 0 ? 90 : -90);
            AddText(diagram.transform, "L", -105, -32, 26);
            AddText(diagram.transform, "R", 105, -32, 26);
            AddText(diagram.transform, "×2", 0, -70, 26);
        }
        Keys(keys.transform, language);
    }

    void Keys(Transform page, int language)
    {
        var key = page.Find("1/Image1");
        if (key == null) return;
        void Box(int number, string words, params (KeyMap Key, float X, float Y)[] places)
        {
            var box = page.Find(number.ToString());
            if (box == null) return;
            var normal = box.Find("Text1");
            for (int i = 0; i < box.childCount; i++)
                if (box.GetChild(i) is var child && child.name != "ImageBack" && (child != normal || words != null) && child.gameObject.activeSelf) usualKeys.Add(child.gameObject);
            var easy = Diagram(box, places);
            simpleKeys.Add(easy.gameObject);
            if (words == null) return;
            var text = AddText(easy, words, 0, 40, normal.GetComponent<Text>().fontSize);
            if (text != null) ((RectTransform)text.transform).sizeDelta = ((RectTransform)normal).sizeDelta;
        }
        Transform Diagram(Transform box, (KeyMap Key, float X, float Y)[] places)
        {
            var diagram = new GameObject("EasyKeys", true);
            diagram.SetActive(false);
            diagram.transform.SetParent(box, false);
            foreach (var place in places)
            {
                var clone = UnityEngine.Object.Instantiate(key.gameObject, diagram.transform, false);
                clone.name = place.Key.ToString();
                clone.GetComponent<KeyImageCheck>().KeyMap = place.Key;
                SetPosition(clone.transform, place.X, place.Y);
            }
            return diagram.transform;
        }
        string Words(int move) => Labels[move][Math.Clamp(language, 0, 6)];
        Box(1, null, (KeyMap.StickLeftUp, 0, -30));
        Box(2, null, (KeyMap.StickLeftUp, -30, -40), (KeyMap.StickLeftRight, 30, -40));
        Box(3, null, (KeyMap.StickLeftUp, -30, -40), (KeyMap.StickLeftLeft, 30, -40));
        Box(4, null, (KeyMap.StickLeftDown, 0, -30));
        Box(6, Words(0), (KeyMap.StickRightUp, -30, -30), (KeyMap.StickRightDown, 30, -30));
        Box(7, Words(1), (KeyMap.L2, -75, -30), (KeyMap.StickRightUp, 15, -30), (KeyMap.StickRightDown, 75, -30));
        if (page.Find("7/EasyKeys") is { } fast) AddText(fast, "+", -30, -30, 32);
        Box(8, Words(2), (KeyMap.StickLeftLeft, -30, -30), (KeyMap.StickLeftRight, 30, -30));
        for (int i = 0; i < 2; i++)
        {
            if (page2.transform.Find(i == 0 ? "1" : "3") is not { } box) continue;
            var (left, right) = i == 0 ? (KeyMap.StickLeftRight, KeyMap.StickRightLeft) : (KeyMap.StickLeftLeft, KeyMap.StickRightRight);
            var diagram = Diagram(box, new[] { (left, -40f, -25f), (right, 40f, -25f) });
            AddText(diagram, "×2", 0, -70, 26);
            keyDiagrams[i] = diagram.gameObject;
        }
    }

    static void SetPosition(Transform item, float x, float y)
    {
        if (item is RectTransform rt) rt.anchoredPosition = new Vector2(x, y);
    }
    Transform AddArrow(Transform parent, float x, float y, float angle)
    {
        var clone = UnityEngine.Object.Instantiate(sourceArrow.gameObject, parent, false);
        clone.name = "EasyArrow"; clone.SetActive(true);
        SetPosition(clone.transform, x, y); clone.transform.localRotation = Quaternion.Euler(0, 0, angle);
        return clone.transform;
    }
    GameObject AddText(Transform parent, string value, float x, float y, int size)
    {
        var original = page1.transform.Find("1/Text1");
        if (original == null) return null;
        var clone = UnityEngine.Object.Instantiate(original.gameObject, parent, false);
        clone.name = "EasyLabel"; clone.SetActive(true);
        var localizer = clone.GetComponent<UITextLocalizer>(); if (localizer != null) localizer.enabled = false;
        var text = clone.GetComponent<Text>(); text.text = value; text.fontSize = size;
        var rect = clone.transform as RectTransform; if (rect != null) { rect.sizeDelta = new Vector2(90, 45); rect.anchoredPosition = new Vector2(x,y); }
        return clone;
    }
    void NameTrigger()
    {
        int slot = TutorialPads.Slot(Math.Max(padSlot, TutorialPads.Xbox));
        if (slot == padSlot || turn == null) return;
        padSlot = slot;
        turn.text = turnWords + "\n" + slot switch { TutorialPads.PlayStation => "L2", TutorialPads.SwitchPro => "ZL", _ => "LT" } + " + R";
    }
    /// `simple`: Control Type can be changed in Settings during the tutorial.
    public void Update(bool pad, bool simple)
    {
        if (simple != lastSimple)
        {
            lastSimple = simple;
            foreach (var item in usualKeys) item.SetActive(!simple);
            foreach (var item in simpleKeys) item.SetActive(simple);
        }
        if (pad != lastPad)
        {
            lastPad = pad;
            lastPulse = null;
            for (int i=0;i<2;i++)
            {
                if (oldDiagrams[i] != null) oldDiagrams[i].SetActive(false);
                if (keyboardDiagrams[i] != null) keyboardDiagrams[i].SetActive(false);
                if (newDiagrams[i] != null) newDiagrams[i].SetActive(pad);
                if (keyDiagrams[i] != null) keyDiagrams[i].SetActive(!pad);
            }
        }
        if (pad) NameTrigger();
        // Two taps, then a pause. The arrows point inward for Charge'n'Roll
        // and outward for Quick Turn, matching Easy's pinch and spread inputs.
        float cycle = Time.time % 1.4f;
        bool pulse = cycle < .17f || cycle >= .35f && cycle < .52f;
        if (lastPulse == pulse) return;
        lastPulse = pulse;
        foreach (var diagram in keyDiagrams)
            for (int i = 0; diagram != null && i < 2; i++) diagram.transform.GetChild(i).localScale = Vector3.one * (pulse ? 1.3f : 1);
        for (int i=0;i<4;i++) if (motion[i] != null)
        {
            float direction = (i == 0 || i == 3) ? 1 : -1;
            SetPosition(motion[i], (i % 2 == 0 ? -40 : 40) + (pulse ? direction * 9 : 0), -32);
        }
    }
}
