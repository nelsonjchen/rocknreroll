// SPDX-License-Identifier: MIT
using System;

namespace UnityEngine
{
    public enum LogType { Error, Assert, Warning, Log, Exception }

    public interface ILogger
    {
        bool logEnabled { get; set; }
        void Log(object message);
    }

    sealed class GodotLogger : ILogger
    {
        public bool logEnabled { get; set; } = true;
        public void Log(object message) => Debug.Log(message);
    }

    public static class Debug
    {
        public static bool isDebugBuild => Application.isDebugBuild;
        public static ILogger unityLogger { get; } = new GodotLogger();
        public static bool developerConsoleVisible { get; set; }

        static void Emit(LogType type, string message, string stackTrace = "")
        {
            if (!unityLogger.logEnabled) return;
            switch (type)
            {
                case LogType.Error:
                case LogType.Exception:
                case LogType.Assert:
                    Godot.GD.PrintErr(message);
                    break;
                case LogType.Warning:
                    Godot.GD.Print("WARNING: " + message);
                    break;
                default:
                    Godot.GD.Print(message);
                    break;
            }
            Application.RaiseLog(message, stackTrace, type);
        }

        public static void Log(object message) => Emit(LogType.Log, message?.ToString() ?? "Null");
        public static void Log(object message, Object context) => Log(message);
        public static void LogFormat(string format, params object[] args) => Log(string.Format(format, args));
        public static void LogFormat(Object context, string format, params object[] args) => Log(string.Format(format, args));
        public static void LogWarning(object message) => Emit(LogType.Warning, message?.ToString() ?? "Null");
        public static void LogWarning(object message, Object context) => LogWarning(message);
        public static void LogWarningFormat(string format, params object[] args) => LogWarning(string.Format(format, args));
        public static void LogError(object message) => Emit(LogType.Error, message?.ToString() ?? "Null");
        public static void LogError(object message, Object context) => LogError(message);
        public static void LogErrorFormat(string format, params object[] args) => LogError(string.Format(format, args));
        public static void LogErrorFormat(Object context, string format, params object[] args) => LogError(string.Format(format, args));
        public static void LogException(Exception exception) => Emit(LogType.Exception, exception.ToString(), exception.StackTrace ?? "");
        public static void LogException(Exception exception, Object context) => LogException(exception);

        public static void Assert(bool condition)
        {
            if (!condition) Emit(LogType.Assert, "Assertion failed");
        }

        public static void Assert(bool condition, object message)
        {
            if (!condition) Emit(LogType.Assert, message?.ToString() ?? "Assertion failed");
        }

        public static void Break() { }
        public static void ClearDeveloperConsole() { }

        public static void DrawLine(Vector3 start, Vector3 end) { }
        public static void DrawLine(Vector3 start, Vector3 end, Color color) { }
        public static void DrawLine(Vector3 start, Vector3 end, Color color, float duration) { }
        public static void DrawLine(Vector3 start, Vector3 end, Color color, float duration, bool depthTest) { }
        public static void DrawRay(Vector3 start, Vector3 dir) { }
        public static void DrawRay(Vector3 start, Vector3 dir, Color color) { }
        public static void DrawRay(Vector3 start, Vector3 dir, Color color, float duration) { }
        public static void DrawRay(Vector3 start, Vector3 dir, Color color, float duration, bool depthTest) { }
    }
}
