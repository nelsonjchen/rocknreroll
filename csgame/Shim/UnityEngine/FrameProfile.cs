// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;

namespace UnityEngine
{
    /// Opt-in (`--profile-frames`, debug/test only) main-thread time split for
    /// devices without a native profiler attached: player-loop phases, the most
    /// expensive script types per message, and host sections. Off by default;
    /// when off, each hook is one static bool test.
    public static class FrameProfile
    {
        public static bool Enabled;
        /// `--profile-draws`: also split each renderer's update (adds overhead per object).
        public static bool Draws;
        internal static bool TraceMounts;
        internal static bool MountTraceActive { get; private set; }
        static readonly List<string> mountedScenes = new();
        static readonly Dictionary<string, int> mountCounts = new();
        static readonly Dictionary<string, long> mountTicks = new();
        internal static long MountMark => MountTraceActive ? Now : 0;

        internal static void BeginMount(string scene)
        {
            if (!TraceMounts || !Enabled) return;
            MountTraceActive = true;
            mountedScenes.Add(scene);
        }

        internal static void MountCount(string name, int count = 1)
        {
            mountCounts[name] = mountCounts.GetValueOrDefault(name) + count;
        }

        internal static void MountSection(string name, long start)
        {
            if (start != 0) mountTicks[name] = mountTicks.GetValueOrDefault(name) + Now - start;
        }

        internal static string EndMount()
        {
            if (!MountTraceActive) return null;
            MountTraceActive = false;
            var text = new StringBuilder(string.Join(',', mountedScenes));
            double ms = 1000.0 / Stopwatch.Frequency;
            foreach (var (name, ticks) in mountTicks) text.Append($" {name}={ticks * ms:0.00}ms");
            foreach (var (name, count) in mountCounts) text.Append($" {name}={count}");
            mountedScenes.Clear();
            mountCounts.Clear();
            mountTicks.Clear();
            return text.ToString();
        }
        static readonly Dictionary<string, long> sections = new();
        static readonly Dictionary<string, int> sectionCalls = new();
        static readonly Dictionary<(Type, string), (long ticks, int calls)> scripts = new();
        public static long Now => Stopwatch.GetTimestamp();
        public static void Section(string name, long start)
        {
            long elapsed = Stopwatch.GetTimestamp() - start;
            sections[name] = sections.TryGetValue(name, out var total) ? total + elapsed : elapsed;
            if (Draws) sectionCalls[name] = sectionCalls.TryGetValue(name, out var calls) ? calls + 1 : 1;
        }
        internal static void Script(Type type, string message, long start)
        {
            long elapsed = Stopwatch.GetTimestamp() - start;
            var key = (type, message);
            var (ticks, calls) = scripts.TryGetValue(key, out var value) ? value : (0, 0);
            scripts[key] = (ticks + elapsed, calls + 1);
        }
        static readonly Dictionary<string, long> sectionMark = new();
        static readonly Dictionary<(Type, string), long> scriptMark = new();
        static readonly List<(string name, long ticks)> sinceMark = new();
        /// The sections and scripts that took longest since the previous call
        /// (one frame when called every frame): attribution for a hitch frame.
        /// Pass top 0 to only move the mark.
        public static string SinceMark(int top)
        {
            sinceMark.Clear();
            foreach (var (name, ticks) in sections)
            {
                long delta = ticks - (sectionMark.TryGetValue(name, out var mark) && mark <= ticks ? mark : 0);
                if (top > 0 && delta > 0) sinceMark.Add((name, delta));
                sectionMark[name] = ticks;
            }
            foreach (var (key, value) in scripts)
            {
                long delta = value.ticks - (scriptMark.TryGetValue(key, out var mark) && mark <= value.ticks ? mark : 0);
                if (top > 0 && delta > 0) sinceMark.Add(($"{key.Item1.Name}.{key.Item2}", delta));
                scriptMark[key] = value.ticks;
            }
            if (top <= 0) return "";
            double ms = 1000.0 / Stopwatch.Frequency;
            return string.Join(' ', sinceMark.OrderByDescending(p => p.ticks).Take(top).Select(p => $"{p.name}={p.ticks * ms:0.0}"));
        }
        /// Per-frame averages since the last report, then reset.
        public static string Report(int frames, int top = 10)
        {
            double perFrame = 1000.0 / Stopwatch.Frequency / Math.Max(frames, 1);
            var text = new StringBuilder();
            text.Append(string.Join(' ', sections.OrderByDescending(p => p.Value).Select(p => $"{p.Key}={p.Value * perFrame:0.00}"
                + (Draws && sectionCalls.TryGetValue(p.Key, out var calls) && calls > frames ? $"x{calls / (double)Math.Max(frames, 1):0}" : ""))));
            text.Append(" | scripts ");
            text.Append(string.Join(' ', scripts.OrderByDescending(p => p.Value.ticks).Take(top)
                .Select(p => $"{p.Key.Item1.Name}.{p.Key.Item2}={p.Value.ticks * perFrame:0.00}x{p.Value.calls / (double)Math.Max(frames, 1):0.#}")));
            sections.Clear(); sectionCalls.Clear(); scripts.Clear(); sectionMark.Clear(); scriptMark.Clear();
            return text.ToString();
        }
    }
}
