using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using UnityEngine.EventSystems;
using U = UnityEngine;
using UI = UnityEngine.UI;

namespace KatamariReroll.Tests;

/// The mouse on the interface: sliders, scrollbars, pointer events and the selection, against recorded results
/// (Tests/Baseline.cs) and their rules.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/kit_pointer_contract.tscn
public partial class KitPointerContract : Node
{
    readonly Baseline baseline = new("kit_pointer");
    readonly Random random = new(20261225);

    sealed class Mouse : U.IInputBackend
    {
        public U.Vector2 At;
        public bool Down, Up;
        public bool GetKey(U.KeyCode key) => key == U.KeyCode.Mouse0 && Down;
        public bool GetKeyDown(U.KeyCode key) => key == U.KeyCode.Mouse0 && Down;
        public bool GetKeyUp(U.KeyCode key) => key == U.KeyCode.Mouse0 && Up;
        public float GetAxis(string axisName, bool raw) => 0;
        public bool GetButton(string buttonName) => false;
        public bool GetButtonDown(string buttonName) => false;
        public bool GetButtonUp(string buttonName) => false;
        public bool anyKey => Down;
        public bool anyKeyDown => Down;
        public U.Vector3 mousePosition => At;
        public U.Vector2 mouseScrollDelta => U.Vector2.zero;
        public string[] GetJoystickNames() => Array.Empty<string>();
        public string inputString => "";
    }

    static U.RectTransform Rect(string name, U.Transform parent, U.Vector2 at, U.Vector2 size)
    {
        var made = new U.GameObject(name, true);
        if (parent != null) made.transform.SetParent(parent, false);
        var rect = (U.RectTransform)made.transform;
        rect.sizeDelta = size;
        rect.anchoredPosition = at;
        return rect;
    }

    /// A canvas whose own units are the screen's pixels, with its origin at the bottom left.
    static U.RectTransform Screen()
    {
        var root = Rect("screen", null, U.Vector2.zero, new U.Vector2(1280, 720));
        root.pivot = U.Vector2.zero;
        root.gameObject.AddComponent<U.Canvas>();
        root.gameObject.AddComponent<UI.GraphicRaycaster>();
        root.localPosition = U.Vector3.zero;
        return root;
    }

    public override void _Ready()
    {
        int code = 1;
        var before = U.Input.backend;
        try
        {
            Sliders();
            Scrollbars();
            Pointer();
            code = baseline.Finish();
        }
        catch (Exception e) { GD.PrintErr("kit_pointer: FAIL " + e); }
        U.Input.backend = before;
        GetTree().Quit(code);
    }

    static float[] Anchors(U.RectTransform rect) => rect == null ? Array.Empty<float>() : new[] { rect.anchorMin.x, rect.anchorMin.y, rect.anchorMax.x, rect.anchorMax.y };

    void Sliders()
    {
        void Case(string name, UI.Slider.Direction direction, Action<UI.Slider> set = null, bool handle = true, bool fill = true, float length = 300, bool camera = false)
        {
            var root = Screen();
            U.Camera eye = null;
            if (camera)
            {
                eye = new U.GameObject("eye").AddComponent<U.Camera>();
                eye.transform.position = new U.Vector3(640, 360, -400); eye.fieldOfView = 70; eye.farClipPlane = 1000;
                var canvas = root.gameObject.GetComponent<U.Canvas>(); canvas.renderMode = U.RenderMode.WorldSpace; canvas.worldCamera = eye;
            }
            bool upright = direction is UI.Slider.Direction.BottomToTop or UI.Slider.Direction.TopToBottom;
            U.Vector2 Along(float along, float across) => upright ? new U.Vector2(across, along) : new U.Vector2(along, across);
            var holder = Rect("slider", root, U.Vector2.zero, Along(length + 40, 50));
            var slider = holder.gameObject.AddComponent<UI.Slider>();
            var bar = Rect("bar", holder, Along(7, -3), Along(length, 20));
            bar.pivot = new U.Vector2(.3f, .8f);
            var filled = Rect("fill", handle ? holder : bar, U.Vector2.zero, U.Vector2.zero);
            var grip = Rect("grip", bar, U.Vector2.zero, new U.Vector2(24, 24));
            slider.direction = direction;
            if (fill) slider.fillRect = filled;
            if (handle) slider.handleRect = grip;
            slider.value = .4f;
            set?.Invoke(slider);
            var heard = new List<float>();
            slider.onValueChanged.AddListener(heard.Add);
            var data = new PointerEventData(null);
            void Record(string step)
            {
                baseline.Near($"slider {name} {step}", "1e-6", new[] { slider.value, slider.normalizedValue }.Concat(Anchors(handle ? grip : filled)).ToArray());
                baseline.Exact($"slider {name} {step} events", heard.Count.ToString());
                baseline.Near($"slider {name} {step} told", "1e-6", heard.ToArray());
                baseline.Check(heard.Count == 0 || heard[^1] == slider.value, $"slider {name} {step}: the last event carries the value");
                heard.Clear();
            }
            // Places along the bar, as a share of its length, and across it.
            U.Vector2 Point(float share, float across = 0)
            {
                var r = bar.rect; int axis = upright ? 1 : 0;
                U.Vector2 local = r.center; local[axis] = r.position[axis] + share * r.size[axis]; local[1 - axis] += across;
                U.Vector3 world = bar.TransformPoint(local);
                return camera ? eye.WorldToScreenPoint(world) : world;
            }
            void Down(U.Vector2 at) { data.position = at; slider.OnPointerDown(data); }
            void Drag(U.Vector2 at) { data.position = at; slider.OnDrag(data); }
            Record("at first");
            float held = slider.value;
            if (handle)
            {
                U.Vector3 middle = grip.TransformPoint(grip.rect.center);
                U.Vector2 seen = camera ? eye.WorldToScreenPoint(middle) : middle;
                Down(seen + Along(5, 4)); Record("press on the handle");
                baseline.Check(slider.value == held, $"slider {name}: a press on the handle leaves the value");
                Drag(seen + Along(5, 4)); Record("drag by nothing");
                Drag(seen + Along(47, 90)); Record("drag by 42");
                Drag(seen + Along(5, 4)); Record("drag back");
            }
            Down(Point(.8f)); Record("press at .8"); Drag(Point(.81f, 500)); Record("drag to .81"); Drag(Point(.81f)); Record("drag across only");
            Down(Point(.1f, 3)); Record("press at .1"); Drag(Point(-3)); Record("drag before the start"); Drag(Point(9)); Record("drag past the end"); Drag(Point(.5f)); Record("drag to the middle");
            for (int i = 0; i < 6; i++) { if (i % 2 == 0) Down(Point((float)random.NextDouble())); else Drag(Point((float)random.NextDouble() * 1.4f - .2f)); Record("random " + i); }
            U.Object.DestroyImmediate(root.gameObject);
            if (eye != null) U.Object.DestroyImmediate(eye.gameObject);
        }
        foreach (var direction in Enum.GetValues<UI.Slider.Direction>())
        {
            Case($"{direction}", direction);
            Case($"{direction} fill only", direction, handle: false);
            Case($"{direction} whole numbers", direction, s => { s.minValue = -2; s.maxValue = 7; s.wholeNumbers = true; s.value = 3; });
        }
        var plain = UI.Slider.Direction.LeftToRight;
        Case("range", plain, s => { s.minValue = 20; s.maxValue = 60; s.value = 33; });
        Case("empty range", plain, s => { s.minValue = 1; s.maxValue = 1; });
        Case("no length", plain, length: 0);
        Case("less than no length", plain, length: -10);
        Case("no bar", plain, handle: false, fill: false);
        Case("not interactable", plain, s => s.interactable = false);
        Case("not enabled", plain, s => s.enabled = false);
        Case("in a blocked group", plain, s => s.transform.parent.gameObject.AddComponent<U.CanvasGroup>().interactable = false);
        Case("scaled", plain, s => s.transform.localScale = new U.Vector3(1.7f, .6f, 1));
        Case("turned", plain, s => s.transform.localRotation = U.Quaternion.Euler(0, 0, 30));
        Case("in front of a camera", plain, camera: true);
        Case("upright, in front of a camera", UI.Slider.Direction.TopToBottom, camera: true);
    }

    void Scrollbars()
    {
        foreach (var direction in Enum.GetValues<UI.Scrollbar.Direction>())
            foreach (int steps in new[] { 0, 1, 2, 5 })
            {
                string name = $"scrollbar {direction} of {steps} steps";
                var bar = Rect("bar", null, U.Vector2.zero, new U.Vector2(200, 20));
                var handle = Rect("handle", bar, U.Vector2.zero, U.Vector2.zero);
                var scrollbar = bar.gameObject.AddComponent<UI.Scrollbar>();
                var heard = new List<float>();
                scrollbar.onValueChanged.AddListener(heard.Add);
                void Record(string step)
                {
                    baseline.Near($"{name} {step}", "1e-6", new[] { scrollbar.value, scrollbar.size }.Concat(Anchors(handle)).ToArray());
                    baseline.Exact($"{name} {step} events", heard.Count.ToString());
                    baseline.Near($"{name} {step} told", "1e-6", heard.ToArray());
                    heard.Clear();
                }
                Record("new");
                scrollbar.direction = direction; Record("direction");
                scrollbar.handleRect = handle; Record("handle");
                scrollbar.numberOfSteps = steps; Record("steps");
                foreach (float value in new[] { .3f, .3f, .31f, .5f, .5f, .62f, .75f, 1, 1, 1.4f, 0, -2, .1f, .125f, .24f, .25f, .26f, .9f })
                { scrollbar.value = value; Record($"set {rowsOf[name] = rowsOf.GetValueOrDefault(name) + 1} to {value}"); }
                foreach (float size in new[] { 0, .5f, 1, 3, -1, .2f }) { scrollbar.size = size; Record($"size {size}"); }
                scrollbar.SetValueWithoutNotify(.42f); Record("set quietly"); scrollbar.SetValueWithoutNotify(.42f); Record("set quietly again");
                scrollbar.value = .42f; Record("set to the quiet value");
                scrollbar.value = .77f; Record("before other steps"); scrollbar.numberOfSteps = 3; Record("three steps"); scrollbar.numberOfSteps = 3; Record("three steps again"); scrollbar.numberOfSteps = 0; Record("no steps");
                // The handle returns when the bar is enabled.
                handle.anchorMin = new U.Vector2(.3f, .3f); handle.anchorMax = new U.Vector2(.4f, .4f);
                scrollbar.enabled = false; Record("disabled"); scrollbar.enabled = true; Record("enabled");
                handle.SetParent(null, false); scrollbar.value = .15f; Record("handle without a parent");
                U.Object.DestroyImmediate(handle.gameObject); scrollbar.handleRect = null; scrollbar.value = .95f; handle = null; Record("no handle");
                U.Object.DestroyImmediate(bar.gameObject);
            }
        for (int i = 0; i < 40; i++)
        {
            var bar = Rect("bar", null, U.Vector2.zero, new U.Vector2(200, 20));
            var handle = Rect("handle", bar, U.Vector2.zero, U.Vector2.zero);
            var scrollbar = bar.gameObject.AddComponent<UI.Scrollbar>();
            scrollbar.handleRect = handle; scrollbar.direction = (UI.Scrollbar.Direction)random.Next(4); scrollbar.numberOfSteps = random.Next(12); scrollbar.size = (float)random.NextDouble(); scrollbar.value = (float)random.NextDouble();
            baseline.Near("scrollbar random " + i, "1e-6", Anchors(handle).Append(scrollbar.value).ToArray());
            U.Object.DestroyImmediate(bar.gameObject);
        }
    }
    readonly Dictionary<string, int> rowsOf = new();

    // Pointer events.

    static readonly List<string> log = new();
    static readonly Dictionary<string, Action<BaseEventData>> when = new(); // "event object" -> done inside that handler
    static EventSystem system;

    static string Name(U.GameObject go) => ReferenceEquals(go, null) ? "-" : go == null ? "gone" : go.name;
    static string State(PointerEventData e) =>
        $"at {e.position.x},{e.position.y} by {e.delta.x},{e.delta.y} hit {Name(e.pointerCurrentRaycast.gameObject)} over {Name(e.pointerEnter)} in [{string.Join(' ', e.hovered.Select(Name))}] press {Name(e.pointerPress)} raw {Name(e.rawPointerPress)} drag {Name(e.pointerDrag)} last {Name(e.lastPress)} from {e.pressPosition.x},{e.pressPosition.y} on {Name(e.pointerPressRaycast.gameObject)} clicks {e.clickCount} at {Baseline.Number(e.clickTime)} may {(e.eligibleForClick ? 1 : 0)} button {e.button} id {e.pointerId} dragging {(e.dragging ? 1 : 0)}";

    static void Heard(string what, U.Component on, BaseEventData data)
    {
        string key = $"{what} {on.gameObject.name}";
        log.Add($"{key} | {(data is PointerEventData pointer ? State(pointer) : "no pointer")} selected {Name(system.currentSelectedGameObject)}");
        if (when.TryGetValue(key, out var act)) act(data);
    }

    sealed class Hovers : U.MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        public void OnPointerEnter(PointerEventData e) => Heard("enter", this, e);
        public void OnPointerExit(PointerEventData e) => Heard("exit", this, e);
    }
    sealed class Presses : U.MonoBehaviour, IPointerDownHandler, IPointerUpHandler
    {
        public void OnPointerDown(PointerEventData e) => Heard("down", this, e);
        public void OnPointerUp(PointerEventData e) => Heard("up", this, e);
    }
    sealed class Clicks : U.MonoBehaviour, IPointerClickHandler { public void OnPointerClick(PointerEventData e) => Heard("click", this, e); }
    sealed class Drags : U.MonoBehaviour, IDragHandler { public void OnDrag(PointerEventData e) => Heard("drag", this, e); }
    sealed class Selects : U.MonoBehaviour, ISelectHandler, IDeselectHandler
    {
        public void OnSelect(BaseEventData e) => Heard("select", this, e);
        public void OnDeselect(BaseEventData e) => Heard("deselect", this, e);
    }

    void Pointer()
    {
        var mouse = new Mouse();
        U.Input.backend = mouse;
        string story = null;
        int step = 0;
        StandaloneInputModule module = null;
        U.RectTransform root = null;
        U.GameObject host = null;
        Dictionary<string, U.GameObject> made = null;

        // The scene of every story. All lie inside the window; later ones lie on top.
        //   window (hovers, selects)  100..700 x 100..500
        //     panel (hovers, drags)     150..450 x 150..450
        //       button (all but drags)    200..300 x 200..300;  its label (nothing of its own) 220..280 x 220..280
        //       link (clicks only)        320..400 x 200..300
        //     bar (drags, presses)      500..650 x 150..200
        //   alone (hovers, presses, clicks, selects)  800..900 x 100..200, outside the window
        void Story(string name)
        {
            story = name; step = 0; log.Clear(); when.Clear();
            U.PlayerLoop.unscaledTime = 100;
            root = Screen(); made = new();
            U.RectTransform Box(string label, U.Transform parent, float x, float y, float wide, float high, params Type[] handlers)
            {
                var box = Rect(label, parent, U.Vector2.zero, new U.Vector2(wide, high));
                box.pivot = U.Vector2.zero;
                box.position = new U.Vector3(x, y, 0);
                box.gameObject.AddComponent<UI.Image>();
                foreach (var handler in handlers) box.gameObject.AddComponent(handler);
                made[label] = box.gameObject;
                return box;
            }
            var window = Box("window", root, 100, 100, 600, 400, typeof(Hovers), typeof(Selects));
            var panel = Box("panel", window, 150, 150, 300, 300, typeof(Hovers), typeof(Drags));
            var button = Box("button", panel, 200, 200, 100, 100, typeof(Hovers), typeof(Presses), typeof(Clicks), typeof(Selects));
            Box("label", button, 220, 220, 60, 60);
            Box("link", panel, 320, 200, 80, 100, typeof(Clicks));
            Box("bar", window, 500, 150, 150, 50, typeof(Drags), typeof(Presses));
            Box("alone", root, 800, 100, 100, 100, typeof(Hovers), typeof(Presses), typeof(Clicks), typeof(Selects));
            host = new U.GameObject("events");
            system = host.AddComponent<EventSystem>();
            module = host.AddComponent<StandaloneInputModule>();
            EventSystem.current = system;
        }
        void End()
        {
            U.Object.DestroyImmediate(host); U.Object.DestroyImmediate(root.gameObject);
            EventSystem.current = null;
        }
        string Frame(float x, float y, bool down = false, bool up = false, float seconds = .05f)
        {
            U.PlayerLoop.unscaledTime += seconds;
            mouse.At = new U.Vector2(x, y); mouse.Down = down; mouse.Up = up;
            log.Clear();
            module.Process();
            return $"selected {Name(system.currentSelectedGameObject)}" + string.Concat(log.Select(line => " ;; " + line));
        }
        void Do(string what, float x, float y, bool down = false, bool up = false, float seconds = .05f) =>
            baseline.Exact($"pointer {story}: {++step} {what}", Frame(x, y, down, up, seconds));

        Story("hover");
        Do("nowhere", 20, 20); Do("still", 20, 20); Do("window", 110, 110); Do("still in the window", 110, 110); Do("panel", 160, 160); Do("button", 205, 205);
        Do("its label", 250, 250); Do("beside the label", 290, 290); Do("link", 330, 250); Do("bar", 520, 170); Do("alone", 850, 150); Do("label from outside", 250, 250); Do("nowhere", 20, 20);
        End();

        // Nothing is looked for while the mouse is still, so what went away under it goes on being the hit.
        Story("still");
        Do("button", 205, 205); made["button"].SetActive(false); Do("still, the button is hidden", 205, 205); Do("moved by one", 206, 205);
        made["button"].SetActive(true); Do("still, the button is back", 206, 205); Do("down there", 206, 205, down: true); Do("up there", 206, 205, up: true);
        End();

        Story("press");
        Do("label", 250, 250); Do("down", 250, 250, down: true); Do("held", 250, 250); Do("moved while held", 260, 251); Do("up", 260, 251, up: true); Do("after", 261, 251);
        Do("down on the link", 330, 250, down: true); Do("up on the link", 330, 250, up: true);
        Do("down on the bar", 520, 170, down: true); Do("dragged", 530, 171); Do("dragged off it", 850, 150); Do("up elsewhere", 850, 150, up: true); Do("after", 840, 150);
        Do("down on the window", 110, 110, down: true); Do("dragged", 120, 110); Do("up", 120, 110, up: true);
        Do("down nowhere", 20, 20, down: true); Do("up on alone", 850, 150, up: true);
        Do("down on alone, moving there", 820, 150, down: true); Do("up beside it", 20, 25, up: true);
        End();

        Story("both in one frame");
        Do("button", 250, 250, down: true, up: true); Do("again", 250, 250, down: true, up: true); Do("link", 330, 250, down: true, up: true); Do("bar", 520, 170, down: true, up: true); Do("nowhere", 20, 20, down: true, up: true);
        End();

        Story("click count");
        foreach (var (gap, what) in new[] { (.05f, "first"), (.1f, "0.1 s later"), (.29f, "0.29 s later"), (.31f, "0.31 s later"), (.02f, "at once") })
        { Do(what + " down", 250, 250, down: true, seconds: gap); Do(what + " up", 250, 250, up: true, seconds: 0); }
        Do("the link down", 330, 250, down: true); Do("the link up", 330, 250, up: true); Do("button down", 250, 250, down: true); Do("button up", 250, 250, up: true);
        Do("down, and off", 250, 250, down: true); Do("up beside it", 160, 160, up: true); Do("down once more", 250, 250, down: true); Do("up without a down", 250, 250, up: true); Do("up again", 250, 250, up: true);
        Do("down", 250, 250, down: true, seconds: 1); Do("down without an up", 250, 250, down: true); Do("up", 250, 250, up: true);
        End();

        // Handlers that change the interface under the pointer.
        void Changes(string name, string at, Action act)
        {
            Story(name);
            when[at] = _ => act();
            Do("panel", 160, 160); Do("button", 250, 250); Do("down", 250, 250, down: true); Do("moved", 255, 250); Do("up", 255, 250, up: true); Do("link", 330, 250); Do("down on the link", 330, 250, down: true); Do("up on the link", 330, 250, up: true); Do("alone", 850, 150); Do("nowhere", 20, 20);
            End();
        }
        Changes("enter hides the button", "enter button", () => made["button"].SetActive(false));
        Changes("enter destroys the button", "enter button", () => U.Object.DestroyImmediate(made["button"]));
        Changes("exit destroys the panel", "exit panel", () => U.Object.DestroyImmediate(made["panel"]));
        Changes("down hides the button", "down button", () => made["button"].SetActive(false));
        Changes("down destroys the button", "down button", () => U.Object.DestroyImmediate(made["button"]));
        Changes("up destroys the button", "up button", () => U.Object.DestroyImmediate(made["button"]));
        Changes("click destroys the button", "click button", () => U.Object.DestroyImmediate(made["button"]));
        Changes("click hides the panel", "click button", () => made["panel"].SetActive(false));
        Changes("drag destroys the panel", "drag panel", () => U.Object.DestroyImmediate(made["panel"]));
        Changes("deselect destroys the button", "deselect button", () => U.Object.DestroyImmediate(made["button"]));
        Changes("down selects the window", "down button", () => system.SetSelectedGameObject(made["window"]));

        // The selection. The words of the error are the only thing that may change.
        Story("selection");
        int errors = 0;
        void Count(string message, string trace, U.LogType type) { if (type == U.LogType.Error) errors++; }
        U.Application.logMessageReceived += Count;
        void Select(string what, U.GameObject go, bool pointer = false)
        {
            log.Clear(); errors = 0;
            if (pointer) system.SetSelectedGameObject(go, new PointerEventData(system)); else system.SetSelectedGameObject(go);
            baseline.Exact($"pointer selection: {++step} {what}", $"selected {Name(system.currentSelectedGameObject)}, busy {system.alreadySelecting}, errors {errors}" + string.Concat(log.Select(line => " ;; " + line)));
        }
        Select("button", made["button"]); Select("button again", made["button"]); Select("alone", made["alone"], pointer: true); Select("nothing", null); Select("nothing again", null); Select("the link, which has no handler", made["link"]);
        when["deselect button"] = _ => system.SetSelectedGameObject(made["window"]);
        Select("button", made["button"]); Select("alone, while button asks for the window", made["alone"]);
        when["select button"] = _ => system.SetSelectedGameObject(null);
        Select("button, which asks for nothing", made["button"]);
        when.Clear(); when["select window"] = _ => throw new Exception("a handler's own failure");
        Select("window, whose handler fails", made["window"]); Select("button after it", made["button"]);
        made["alone"].SetActive(false); Select("alone, hidden", made["alone"]); Select("button from hidden", made["button"]);
        U.Object.DestroyImmediate(made["button"]); Select("window from a destroyed one", made["window"]);
        U.Application.logMessageReceived -= Count;
        End();

        // A long walk of moves, presses and pauses. One line keeps what each hundred frames did.
        Story("walk");
        var frames = new List<string>();
        bool held = false;
        float x = 20, y = 20;
        var places = new (float X, float Y)[] { (20, 20), (110, 110), (160, 160), (205, 205), (250, 250), (330, 250), (520, 170), (850, 150) };
        for (int i = 1; i <= 1500; i++)
        {
            int dice = random.Next(10);
            if (dice < 4) (x, y) = places[random.Next(places.Length)]; else if (dice < 7) { x += random.Next(-9, 10); y += random.Next(-9, 10); }
            bool down = !held && random.Next(4) == 0, up = (held || down) && random.Next(3) == 0;
            held = (held || down) && !up;
            string line = Frame(x, y, down, up, random.Next(1, 12) * .03f);
            frames.Add(line); baseline.Detail($"walk {i}: {line}");
            if (i % 100 == 0) { baseline.Exact($"pointer walk: frames to {i}", $"{frames.Count(f => f.Contains(";;"))} with events, {frames.Sum(f => f.Split(";;").Length - 1)} events, {Baseline.Hash(string.Join('\n', frames))}"); frames.Clear(); }
        }
        End();
    }
}
