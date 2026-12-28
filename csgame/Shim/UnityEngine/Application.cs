// SPDX-License-Identifier: MIT
using System;
using System.IO;

namespace UnityEngine
{
    public enum RuntimePlatform
    {
        OSXEditor = 0, OSXPlayer = 1, WindowsPlayer = 2, WindowsEditor = 7, IPhonePlayer = 8,
        Android = 11, LinuxPlayer = 13, LinuxEditor = 16, WebGLPlayer = 17, PS4 = 25, XboxOne = 27, Switch = 32,
    }

    public enum SystemLanguage
    {
        Afrikaans, Arabic, Basque, Belarusian, Bulgarian, Catalan, Chinese, Czech, Danish, Dutch, English,
        Estonian, Faroese, Finnish, French, German, Greek, Hebrew, Hugarian, Icelandic, Indonesian, Italian,
        Japanese, Korean, Latvian, Lithuanian, Norwegian, Polish, Portuguese, Romanian, Russian, SerboCroatian,
        Slovak, Slovenian, Spanish, Swedish, Thai, Turkish, Ukrainian, Vietnamese, ChineseSimplified,
        ChineseTraditional, Unknown, Hungarian = 18,
    }

    public enum NetworkReachability { NotReachable, ReachableViaCarrierDataNetwork, ReachableViaLocalAreaNetwork }

    public static class Application
    {
        public delegate void LogCallback(string condition, string stackTrace, LogType type);

        public static event LogCallback logMessageReceived;
        public static event LogCallback logMessageReceivedThreaded;
        public static event Action quitting;

        internal static void RaiseLog(string condition, string stackTrace, LogType type)
        {
            logMessageReceived?.Invoke(condition, stackTrace, type);
            logMessageReceivedThreaded?.Invoke(condition, stackTrace, type);
        }

        /// Set by the host at startup: the retail `katamari_Data` folder and
        /// a writable per-user directory.
        internal static string DataRoot = "";
        internal static string UserRoot = "";

        public static string dataPath => DataRoot;
        public static string streamingAssetsPath => Path.Combine(DataRoot, "StreamingAssets");
        public static string persistentDataPath => UserRoot;
        public static string temporaryCachePath => Path.Combine(UserRoot, "cache");
        public static string productName => "katamari";
        public static string companyName => "BANDAI NAMCO Entertainment Inc.";
        public static string identifier => "com.bandainamcoent.katamari";
        public static string version => "1.0";
        public static string unityVersion => "2018.1.9f2";
        public static bool isEditor => false;
        public static bool isPlaying => true;
        public static bool isFocused => true;
        public static bool isMobilePlatform => false;
        public static bool isConsolePlatform => false;
        public static bool isDebugBuild => OS.IsDebugBuild;
        public static bool runInBackground { get; set; } = true;
        static int requestedFrameRate = -1;
        public static int targetFrameRate
        {
            get => requestedFrameRate;
            set
            {
                requestedFrameRate = value;
                KatamariReroll.Platform.WindowService.RefreshFrameLimit();
            }
        }
        public static RuntimePlatform platform => RuntimePlatform.WindowsPlayer;
        public static SystemLanguage systemLanguage => SystemLanguage.English;
        public static NetworkReachability internetReachability => NetworkReachability.NotReachable;
        public static int backgroundLoadingPriority { get; set; }

        public static void Quit()
        {
            quitting?.Invoke();
            Lifecycle.Quit();
            ((Godot.SceneTree)Godot.Engine.GetMainLoop()).Quit();
        }

        public static void Quit(int exitCode) => Quit();

        // Standalone release: no browser launches from the game.
        public static void OpenURL(string url) => Debug.Log($"OpenURL suppressed: {url}");

        static class OS
        {
            public static bool IsDebugBuild => Godot.OS.IsDebugBuild();
        }
    }
}
