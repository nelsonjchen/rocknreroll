// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;

namespace UnityEngine.EventSystems
{
    public enum MoveDirection { Left, Up, Right, Down, None }

    public interface IEventSystemHandler { }
    public interface IPointerEnterHandler : IEventSystemHandler { void OnPointerEnter(PointerEventData eventData); }
    public interface IPointerExitHandler : IEventSystemHandler { void OnPointerExit(PointerEventData eventData); }
    public interface IPointerDownHandler : IEventSystemHandler { void OnPointerDown(PointerEventData eventData); }
    public interface IPointerUpHandler : IEventSystemHandler { void OnPointerUp(PointerEventData eventData); }
    public interface IPointerClickHandler : IEventSystemHandler { void OnPointerClick(PointerEventData eventData); }
    public interface IBeginDragHandler : IEventSystemHandler { void OnBeginDrag(PointerEventData eventData); }
    public interface IDragHandler : IEventSystemHandler { void OnDrag(PointerEventData eventData); }
    public interface IEndDragHandler : IEventSystemHandler { void OnEndDrag(PointerEventData eventData); }
    public interface IScrollHandler : IEventSystemHandler { void OnScroll(PointerEventData eventData); }
    public interface ISelectHandler : IEventSystemHandler { void OnSelect(BaseEventData eventData); }
    public interface IDeselectHandler : IEventSystemHandler { void OnDeselect(BaseEventData eventData); }
    public interface IUpdateSelectedHandler : IEventSystemHandler { void OnUpdateSelected(BaseEventData eventData); }
    public interface IMoveHandler : IEventSystemHandler { void OnMove(AxisEventData eventData); }
    public interface ISubmitHandler : IEventSystemHandler { void OnSubmit(BaseEventData eventData); }
    public interface ICancelHandler : IEventSystemHandler { void OnCancel(BaseEventData eventData); }

    public abstract class AbstractEventData
    {
        protected bool m_Used;
        public virtual bool used => m_Used;
        public virtual void Reset() => m_Used = false;
        public virtual void Use() => m_Used = true;
    }

    public class BaseEventData : AbstractEventData
    {
        readonly EventSystem eventSystem;
        public BaseEventData(EventSystem eventSystem) { this.eventSystem = eventSystem; }
        public GameObject selectedObject { get => eventSystem?.currentSelectedGameObject; set => eventSystem?.SetSelectedGameObject(value, this); }
        public BaseInputModule currentInputModule => eventSystem?.currentInputModule;
    }

    public class AxisEventData : BaseEventData
    {
        public AxisEventData(EventSystem eventSystem) : base(eventSystem) { }
        public Vector2 moveVector { get; set; }
        public MoveDirection moveDir { get; set; }
    }

    public struct RaycastResult
    {
        public GameObject gameObject { get; set; }
        public float distance;
        public int depth;
        public Vector2 screenPosition;
        public bool isValid => gameObject != null;
    }

    public class PointerEventData : BaseEventData
    {
        public enum InputButton { Left, Right, Middle }
        public enum FramePressState { Pressed, Released, PressedAndReleased, NotChanged }

        public PointerEventData(EventSystem eventSystem) : base(eventSystem) { }

        public GameObject pointerEnter { get; set; }
        public GameObject pointerPress { get; set; }
        public GameObject rawPointerPress { get; set; }
        public GameObject pointerDrag { get; set; }
        public GameObject lastPress => lastPressInternal;
        internal GameObject lastPressInternal;
        public RaycastResult pointerCurrentRaycast { get; set; }
        public RaycastResult pointerPressRaycast { get; set; }
        public List<GameObject> hovered = new();
        public bool eligibleForClick { get; set; }
        public int pointerId { get; set; }
        public Vector2 position { get; set; }
        public Vector2 delta { get; set; }
        public Vector2 pressPosition { get; set; }
        public float clickTime { get; set; }
        public int clickCount { get; set; }
        public Vector2 scrollDelta { get; set; }
        public bool useDragThreshold { get; set; }
        public bool dragging { get; set; }
        public InputButton button { get; set; }
        public Camera enterEventCamera => null;
        public Camera pressEventCamera => null;
        public bool IsPointerMoving() => delta.sqrMagnitude > 0f;
        public bool IsScrolling() => scrollDelta.sqrMagnitude > 0f;
    }

    public abstract class UIBehaviour : MonoBehaviour
    {
        protected virtual void Awake() { }
        protected virtual void OnEnable() { }
        protected virtual void Start() { }
        protected virtual void OnDisable() { }
        protected virtual void OnDestroy() { }
        protected virtual void OnRectTransformDimensionsChange() { }
        protected virtual void OnTransformParentChanged() { }
        protected virtual void OnCanvasGroupChanged() { }
        protected virtual void OnValidate() { }
        protected virtual void Reset() { }
        public virtual bool IsActive() => isActiveAndEnabled;
        public bool IsDestroyed() => this == null;
    }

    public static class ExecuteEvents
    {
        public delegate void EventFunction<T>(T handler, BaseEventData eventData);

        public static EventFunction<IPointerEnterHandler> pointerEnterHandler { get; } = (h, e) => h.OnPointerEnter((PointerEventData)e);
        public static EventFunction<IPointerExitHandler> pointerExitHandler { get; } = (h, e) => h.OnPointerExit((PointerEventData)e);
        public static EventFunction<IPointerDownHandler> pointerDownHandler { get; } = (h, e) => h.OnPointerDown((PointerEventData)e);
        public static EventFunction<IPointerUpHandler> pointerUpHandler { get; } = (h, e) => h.OnPointerUp((PointerEventData)e);
        public static EventFunction<IPointerClickHandler> pointerClickHandler { get; } = (h, e) => h.OnPointerClick((PointerEventData)e);
        public static EventFunction<IDragHandler> dragHandler { get; } = (h, e) => h.OnDrag((PointerEventData)e);
        public static EventFunction<ISelectHandler> selectHandler { get; } = (h, e) => h.OnSelect(e);
        public static EventFunction<IDeselectHandler> deselectHandler { get; } = (h, e) => h.OnDeselect(e);
        public static EventFunction<IUpdateSelectedHandler> updateSelectedHandler { get; } = (h, e) => h.OnUpdateSelected(e);
        public static EventFunction<IMoveHandler> moveHandler { get; } = (h, e) => h.OnMove((AxisEventData)e);
        public static EventFunction<ISubmitHandler> submitHandler { get; } = (h, e) => h.OnSubmit(e);
        public static EventFunction<ICancelHandler> cancelHandler { get; } = (h, e) => h.OnCancel(e);

        public static bool Execute<T>(GameObject target, BaseEventData eventData, EventFunction<T> functor) where T : IEventSystemHandler
        {
            if (target == null || !target.activeInHierarchy) return false;
            var handled = false;
            foreach (var c in target.GetComponents<T>())
            {
                if (c is Behaviour b && !b.isActiveAndEnabled) continue;
                try
                {
                    functor(c, eventData);
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
                handled = true;
            }
            return handled;
        }

        public static GameObject ExecuteHierarchy<T>(GameObject root, BaseEventData eventData, EventFunction<T> callbackFunction) where T : IEventSystemHandler
        {
            for (var t = root != null ? root.transform : null; t != null; t = t.parent)
                if (Execute(t.gameObject, eventData, callbackFunction)) return t.gameObject;
            return null;
        }

        public static GameObject GetEventHandler<T>(GameObject root) where T : IEventSystemHandler
        {
            for (var t = root != null ? root.transform : null; t != null; t = t.parent)
                if (t.gameObject.GetComponent<T>() != null) return t.gameObject;
            return null;
        }

        public static bool CanHandleEvent<T>(GameObject go) where T : IEventSystemHandler => go != null && go.GetComponent<T>() != null;
    }

    public abstract class BaseInputModule : UIBehaviour
    {
        protected EventSystem eventSystem => GetComponent<EventSystem>();
        public virtual void Process() { }
        public virtual bool ShouldActivateModule() => enabled && gameObject.activeInHierarchy;
        public virtual bool IsModuleSupported() => true;
        public virtual void ActivateModule() { }
        public virtual void DeactivateModule() { }
        public virtual void UpdateModule() { }
        public virtual bool IsPointerOverGameObject(int pointerId) => false;
    }

    /// Keyboard/gamepad navigation for uGUI selectables: horizontal/vertical
    /// axes move selection, submit and cancel buttons fire handlers.
    public partial class StandaloneInputModule : BaseInputModule
    {
        [SerializeField] string m_HorizontalAxis = "Horizontal";
        [SerializeField] string m_VerticalAxis = "Vertical";
        [SerializeField] string m_SubmitButton = "Submit";
        [SerializeField] string m_CancelButton = "Cancel";
        [SerializeField] float m_InputActionsPerSecond = 10f;
        [SerializeField] float m_RepeatDelay = 0.5f;
        [SerializeField] bool m_ForceModuleActive;

        public string horizontalAxis { get => m_HorizontalAxis; set => m_HorizontalAxis = value; }
        public string verticalAxis { get => m_VerticalAxis; set => m_VerticalAxis = value; }
        public string submitButton { get => m_SubmitButton; set => m_SubmitButton = value; }
        public string cancelButton { get => m_CancelButton; set => m_CancelButton = value; }
        public float inputActionsPerSecond { get => m_InputActionsPerSecond; set => m_InputActionsPerSecond = value; }
        public float repeatDelay { get => m_RepeatDelay; set => m_RepeatDelay = value; }
        public bool forceModuleActive { get => m_ForceModuleActive; set => m_ForceModuleActive = value; }

        float nextMoveTime;
        MoveDirection lastDirection = MoveDirection.None;

        public override void Process()
        {
            var system = eventSystem;
            if (system == null) return;
            ProcessMouse(system);
            var selected = system.currentSelectedGameObject;
            if (selected != null)
            {
                var data = new BaseEventData(system);
                ExecuteEvents.Execute(selected, data, ExecuteEvents.updateSelectedHandler);
                if (Input.GetButtonDown(m_SubmitButton)) ExecuteEvents.Execute(selected, data, ExecuteEvents.submitHandler);
                if (Input.GetButtonDown(m_CancelButton)) ExecuteEvents.Execute(selected, data, ExecuteEvents.cancelHandler);
            }
            if (!system.sendNavigationEvents || selected == null) return;
            var move = new Vector2(Input.GetAxisRaw(m_HorizontalAxis), Input.GetAxisRaw(m_VerticalAxis));
            var direction = MoveDirection.None;
            if (Mathf.Abs(move.x) > 0.5f || Mathf.Abs(move.y) > 0.5f)
                direction = Mathf.Abs(move.x) > Mathf.Abs(move.y) ? (move.x > 0f ? MoveDirection.Right : MoveDirection.Left) : (move.y > 0f ? MoveDirection.Up : MoveDirection.Down);
            if (direction == MoveDirection.None)
            {
                lastDirection = MoveDirection.None;
                return;
            }
            var now = Time.unscaledTime;
            if (direction == lastDirection && now < nextMoveTime) return;
            nextMoveTime = now + (direction == lastDirection ? 1f / m_InputActionsPerSecond : m_RepeatDelay);
            lastDirection = direction;
            var axis = new AxisEventData(system) { moveVector = move, moveDir = direction };
            ExecuteEvents.Execute(selected, axis, ExecuteEvents.moveHandler);
        }
    }

    /// The mouse. A still one costs nothing per frame.
    public partial class StandaloneInputModule
    {
        PointerEventData mouse;
        Vector2 lastMousePosition = new(float.NaN, float.NaN);

        const float RepeatClickSeconds = 0.3f;

        void ProcessMouse(EventSystem system)
        {
            Vector2 position = Input.mousePosition;
            bool down = Input.GetMouseButtonDown(0), up = Input.GetMouseButtonUp(0);
            bool moved = position != lastMousePosition;
            if (!moved && !down && !up) return;

            mouse ??= new PointerEventData(system) { button = PointerEventData.InputButton.Left, pointerId = -1 };
            mouse.delta = float.IsNaN(lastMousePosition.x) ? Vector2.zero : position - lastMousePosition;
            mouse.position = position;
            lastMousePosition = position;
            mouse.pointerCurrentRaycast = system.RaycastTop(position);
            var hit = mouse.pointerCurrentRaycast.gameObject;

            Hover(hit);
            if (down) Press(system, hit);
            else if (moved && mouse.pointerDrag != null) ExecuteEvents.Execute(mouse.pointerDrag, mouse, ExecuteEvents.dragHandler);
            if (up) Release(hit);
        }

        /// Tells the objects that the pointer left, then those it came to. What holds both hears nothing.
        void Hover(GameObject hit)
        {
            var old = mouse.pointerEnter;
            if (hit == old) return;
            Transform from = old != null ? old.transform : null, to = hit != null ? hit.transform : null;
            var shared = from;
            while (shared != null && (to == null || !to.IsChildOf(shared))) shared = shared.parent;

            // Handlers may change the tree, so each step up is taken only after the event.
            for (var left = from; left != null && left != shared; left = left.parent)
            {
                var go = left.gameObject;
                ExecuteEvents.Execute(go, mouse, ExecuteEvents.pointerExitHandler);
                mouse.hovered.Remove(go);
            }
            mouse.pointerEnter = hit;
            for (var entered = to; entered != null && entered != shared; entered = entered.parent)
            {
                var go = entered.gameObject;
                ExecuteEvents.Execute(go, mouse, ExecuteEvents.pointerEnterHandler);
                mouse.hovered.Add(go);
            }
        }

        void Press(EventSystem system, GameObject hit)
        {
            mouse.eligibleForClick = true;
            mouse.pressPosition = mouse.position;
            mouse.pointerPressRaycast = mouse.pointerCurrentRaycast;
            if (ExecuteEvents.GetEventHandler<ISelectHandler>(hit) != system.currentSelectedGameObject) system.SetSelectedGameObject(null, mouse);

            var pressed = ExecuteEvents.ExecuteHierarchy(hit, mouse, ExecuteEvents.pointerDownHandler);
            if (pressed == null) pressed = ExecuteEvents.GetEventHandler<IPointerClickHandler>(hit);
            float now = Time.unscaledTime;
            bool again = pressed == mouse.lastPress && now - mouse.clickTime < RepeatClickSeconds;
            mouse.clickCount = again ? mouse.clickCount + 1 : 1;
            mouse.clickTime = now;
            mouse.pointerPress = pressed;
            mouse.rawPointerPress = hit;
            mouse.pointerDrag = ExecuteEvents.GetEventHandler<IDragHandler>(hit);
        }

        void Release(GameObject hit)
        {
            ExecuteEvents.Execute(mouse.pointerPress, mouse, ExecuteEvents.pointerUpHandler);
            var pressed = mouse.pointerPress; // read after the event: a handler may have let go of it
            if (pressed != null && mouse.eligibleForClick && ExecuteEvents.GetEventHandler<IPointerClickHandler>(hit) == pressed)
                ExecuteEvents.Execute(pressed, mouse, ExecuteEvents.pointerClickHandler);
            mouse.eligibleForClick = false;
            mouse.lastPressInternal = pressed;
            mouse.pointerPress = mouse.rawPointerPress = mouse.pointerDrag = null;
        }

    }

    public class EventSystem : UIBehaviour
    {
        static readonly List<EventSystem> systems = new();

        public static EventSystem current { get; set; }

        [SerializeField] GameObject m_FirstSelected;
        [SerializeField] bool m_sendNavigationEvents = true;
        [SerializeField] int m_DragThreshold = 10;

        GameObject selected;
        bool selectionGuard;

        public GameObject firstSelectedGameObject { get => m_FirstSelected; set => m_FirstSelected = value; }
        public bool sendNavigationEvents { get => m_sendNavigationEvents; set => m_sendNavigationEvents = value; }
        public int pixelDragThreshold { get => m_DragThreshold; set => m_DragThreshold = value; }
        public GameObject currentSelectedGameObject => selected;
        [Obsolete] public GameObject lastSelectedGameObject => selected;
        public bool alreadySelecting => selectionGuard;
        public BaseInputModule currentInputModule => GetComponent<BaseInputModule>();
        public bool isFocused => true;

        protected override void OnEnable()
        {
            systems.Add(this);
            if (current == null) current = this;
        }

        protected override void OnDisable()
        {
            systems.Remove(this);
            if (current == this) current = systems.Count > 0 ? systems[0] : null;
        }

        protected override void Start()
        {
            if (m_FirstSelected != null && selected == null) SetSelectedGameObject(m_FirstSelected);
        }

        protected virtual void Update()
        {
            if (current != this) return;
            var module = currentInputModule;
            if (module != null && module.ShouldActivateModule()) module.Process();
        }

        public void SetSelectedGameObject(GameObject selected) => SetSelectedGameObject(selected, new BaseEventData(this));

        public void SetSelectedGameObject(GameObject selected, BaseEventData pointer)
        {
            if (selectionGuard)
            {
                Debug.LogError($"Cannot select {(selected != null ? selected.name : "nothing")}: the selection is already changing.");
                return;
            }
            if (selected == this.selected) return;
            selectionGuard = true;
            try
            {
                ExecuteEvents.Execute(this.selected, pointer, ExecuteEvents.deselectHandler);
                this.selected = selected;
                ExecuteEvents.Execute(selected, pointer, ExecuteEvents.selectHandler);
            }
            finally { selectionGuard = false; }
        }

        public bool IsPointerOverGameObject() => IsPointerOverGameObject(-1);
        public bool IsPointerOverGameObject(int pointerId) => RaycastTop(Input.mousePosition).isValid;

        public void RaycastAll(PointerEventData eventData, List<RaycastResult> raycastResults)
        {
            raycastResults.Clear();
            UI.GraphicRaycaster.RaycastAll(eventData.position, raycastResults);
        }

        internal RaycastResult RaycastTop(Vector2 screenPosition)
        {
            var results = new List<RaycastResult>();
            UI.GraphicRaycaster.RaycastAll(screenPosition, results);
            return results.Count > 0 ? results[0] : default;
        }
        public void UpdateModules() { }
    }
}
