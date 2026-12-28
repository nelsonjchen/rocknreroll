// SPDX-License-Identifier: MIT
using System;

namespace UnityEngine
{
    /// Per-frame input state provided by the host from Godot input. Edge
    /// queries (Down/Up) are relative to the previous rendered frame.
    public interface IInputBackend
    {
        bool GetKey(KeyCode key);
        bool GetKeyDown(KeyCode key);
        bool GetKeyUp(KeyCode key);
        float GetAxis(string axisName, bool raw);
        bool GetButton(string buttonName);
        bool GetButtonDown(string buttonName);
        bool GetButtonUp(string buttonName);
        bool anyKey { get; }
        bool anyKeyDown { get; }
        Vector3 mousePosition { get; }
        Vector2 mouseScrollDelta { get; }
        string[] GetJoystickNames();
        string inputString { get; }
    }

    public enum TouchPhase { Began, Moved, Stationary, Ended, Canceled }

    public struct Touch
    {
        public int fingerId { get; set; }
        public Vector2 position { get; set; }
        public Vector2 deltaPosition { get; set; }
        public TouchPhase phase { get; set; }
    }

    public static class Input
    {
        public static IInputBackend backend;

        public static bool GetKey(KeyCode key) => backend?.GetKey(key) ?? false;
        public static bool GetKeyDown(KeyCode key) => backend?.GetKeyDown(key) ?? false;
        public static bool GetKeyUp(KeyCode key) => backend?.GetKeyUp(key) ?? false;
        public static bool GetKey(string name) => GetKey(ParseKey(name));
        public static bool GetKeyDown(string name) => GetKeyDown(ParseKey(name));
        public static bool GetKeyUp(string name) => GetKeyUp(ParseKey(name));
        public static float GetAxis(string axisName) => backend?.GetAxis(axisName, false) ?? 0f;
        public static float GetAxisRaw(string axisName) => backend?.GetAxis(axisName, true) ?? 0f;
        public static bool GetButton(string buttonName) => backend?.GetButton(buttonName) ?? false;
        public static bool GetButtonDown(string buttonName) => backend?.GetButtonDown(buttonName) ?? false;
        public static bool GetButtonUp(string buttonName) => backend?.GetButtonUp(buttonName) ?? false;
        public static bool GetMouseButton(int button) => GetKey(KeyCode.Mouse0 + button);
        public static bool GetMouseButtonDown(int button) => GetKeyDown(KeyCode.Mouse0 + button);
        public static bool GetMouseButtonUp(int button) => GetKeyUp(KeyCode.Mouse0 + button);
        public static bool anyKey => backend?.anyKey ?? false;
        public static bool anyKeyDown => backend?.anyKeyDown ?? false;
        public static Vector3 mousePosition => backend?.mousePosition ?? Vector3.zero;
        public static Vector2 mouseScrollDelta => backend?.mouseScrollDelta ?? Vector2.zero;
        public static string inputString => backend?.inputString ?? "";
        public static string[] GetJoystickNames() => backend?.GetJoystickNames() ?? Array.Empty<string>();
        public static bool mousePresent => true;
        public static bool touchSupported => false;
        public static int touchCount => 0;
        public static Touch GetTouch(int index) => default;
        public static bool multiTouchEnabled { get; set; }
        public static bool simulateMouseWithTouches { get; set; }
        public static IMECompositionMode imeCompositionMode { get; set; }
        public static string compositionString => "";
        public static Vector2 compositionCursorPos { get; set; }
        public static void ResetInputAxes() { }

        static KeyCode ParseKey(string name)
        {
            var compact = name.Replace(" ", "");
            return Enum.TryParse<KeyCode>(compact, true, out var key) ? key : KeyCode.None;
        }
    }

    public enum IMECompositionMode { Auto, On, Off }

    public enum CursorLockMode { None, Locked, Confined }

    public static class Cursor
    {
        public static bool visible
        {
            get => Godot.Input.MouseMode != Godot.Input.MouseModeEnum.Hidden;
            set => Godot.Input.MouseMode = value ? Godot.Input.MouseModeEnum.Visible : Godot.Input.MouseModeEnum.Hidden;
        }

        public static CursorLockMode lockState { get; set; }
        public static void SetCursor(Texture2D texture, Vector2 hotspot, CursorMode cursorMode) { }
    }

    public enum CursorMode { Auto, ForceSoftware }
}
