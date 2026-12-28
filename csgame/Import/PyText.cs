// Matcher follows SequenceMatcher in Python's difflib. Copyright (c) 2001-2024 Python Software Foundation; All Rights Reserved
// (PSF License Version 2, in csgame/Licenses/THIRD-PARTY-NOTICES.txt).
// Changes: rewritten in C#, for strings only, without the junk handling and the functions that the import doesn't need.
using System;
using System.Collections.Generic;
using System.Text;

namespace KatamariReroll.Import;

/// Python string semantics the US text import depends on: difflib's
/// SequenceMatcher (no junk, autojunk off) and str.isspace/strip/splitlines.
/// Strings are compared per UTF-16 unit; callers reject surrogates so these
/// are code points, as in Python.
public static class PyText
{
    public static bool IsSpace(char c) => char.IsWhiteSpace(c) || c is >= '\x1c' and <= '\x1f';

    public static string Strip(string s)
    {
        int a = 0, b = s.Length;
        while (a < b && IsSpace(s[a])) a++;
        while (b > a && IsSpace(s[b - 1])) b--;
        return s.Substring(a, b - a);
    }

    public static string RStrip(string s)
    {
        int b = s.Length;
        while (b > 0 && IsSpace(s[b - 1])) b--;
        return s.Substring(0, b);
    }

    static bool LineBreak(char c) => c is '\n' or '\r' or '\v' or '\f' or '\x1c' or '\x1d' or '\x1e' or '\x85' or (char)0x2028 or (char)0x2029;

    public static List<string> SplitLines(string s)
    {
        var lines = new List<string>();
        int start = 0, i = 0;
        while (i < s.Length)
        {
            if (LineBreak(s[i]))
            {
                lines.Add(s.Substring(start, i - start));
                i += s[i] == '\r' && i + 1 < s.Length && s[i + 1] == '\n' ? 2 : 1;
                start = i;
            }
            else i++;
        }
        if (start < s.Length) lines.Add(s.Substring(start));
        return lines;
    }

    /// str.count: non-overlapping occurrences (callers never pass "").
    public static int Count(string s, string part)
    {
        int n = 0;
        for (int i = s.IndexOf(part, StringComparison.Ordinal); i >= 0; i = s.IndexOf(part, i + part.Length, StringComparison.Ordinal)) n++;
        return n;
    }

    public static void RequireBmp(string s)
    {
        foreach (var c in s) if (char.IsSurrogate(c)) throw new InvalidOperationException("Text outside the Basic Multilingual Plane");
    }

    /// difflib.SequenceMatcher(None, a, b, autojunk=False).
    public sealed class Matcher
    {
        readonly string a, b;
        readonly Dictionary<char, List<int>> b2j = new();
        List<(int I, int J, int K)> blocks;

        public Matcher(string a, string b)
        {
            this.a = a; this.b = b;
            for (int j = 0; j < b.Length; j++)
            {
                if (!b2j.TryGetValue(b[j], out var list)) b2j[b[j]] = list = new List<int>();
                list.Add(j);
            }
        }

        (int, int, int) Longest(int alo, int ahi, int blo, int bhi)
        {
            int besti = alo, bestj = blo, bestsize = 0;
            var j2len = new Dictionary<int, int>();
            for (int i = alo; i < ahi; i++)
            {
                var next = new Dictionary<int, int>();
                if (b2j.TryGetValue(a[i], out var js))
                    foreach (var j in js)
                    {
                        if (j < blo) continue;
                        if (j >= bhi) break;
                        int k = next[j] = (j2len.TryGetValue(j - 1, out var v) ? v : 0) + 1;
                        if (k > bestsize) { besti = i - k + 1; bestj = j - k + 1; bestsize = k; }
                    }
                j2len = next;
            }
            while (besti > alo && bestj > blo && a[besti - 1] == b[bestj - 1]) { besti--; bestj--; bestsize++; }
            while (besti + bestsize < ahi && bestj + bestsize < bhi && a[besti + bestsize] == b[bestj + bestsize]) bestsize++;
            return (besti, bestj, bestsize);
        }

        public List<(int I, int J, int K)> MatchingBlocks()
        {
            if (blocks != null) return blocks;
            int la = a.Length, lb = b.Length;
            var queue = new Stack<(int, int, int, int)>();
            queue.Push((0, la, 0, lb));
            var found = new List<(int I, int J, int K)>();
            while (queue.Count > 0)
            {
                var (alo, ahi, blo, bhi) = queue.Pop();
                var (i, j, k) = Longest(alo, ahi, blo, bhi);
                if (k == 0) continue;
                found.Add((i, j, k));
                if (alo < i && blo < j) queue.Push((alo, i, blo, j));
                if (i + k < ahi && j + k < bhi) queue.Push((i + k, ahi, j + k, bhi));
            }
            found.Sort();
            blocks = new List<(int, int, int)>();
            int i1 = 0, j1 = 0, k1 = 0;
            foreach (var (i2, j2, k2) in found)
            {
                if (i1 + k1 == i2 && j1 + k1 == j2) k1 += k2;
                else
                {
                    if (k1 != 0) blocks.Add((i1, j1, k1));
                    i1 = i2; j1 = j2; k1 = k2;
                }
            }
            if (k1 != 0) blocks.Add((i1, j1, k1));
            blocks.Add((la, lb, 0));
            return blocks;
        }

        public double Ratio()
        {
            int matches = 0;
            foreach (var block in MatchingBlocks()) matches += block.K;
            int length = a.Length + b.Length;
            return length != 0 ? 2.0 * matches / length : 1.0;
        }

        public List<(string Tag, int I1, int I2, int J1, int J2)> Opcodes()
        {
            int i = 0, j = 0;
            var answer = new List<(string, int, int, int, int)>();
            foreach (var (ai, bj, size) in MatchingBlocks())
            {
                string tag = i < ai && j < bj ? "replace" : i < ai ? "delete" : j < bj ? "insert" : null;
                if (tag != null) answer.Add((tag, i, ai, j, bj));
                i = ai + size; j = bj + size;
                if (size != 0) answer.Add(("equal", ai, i, bj, j));
            }
            return answer;
        }
    }
}
