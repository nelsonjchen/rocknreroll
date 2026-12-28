// The resampling here follows other people's code, rewritten in C#:
// - SciPy's resample_poly, firwin and upfirdn. Copyright (c) 2001-2002 Enthought, Inc. 2003, SciPy Developers (BSD-3-Clause);
//   in it upfirdn, Copyright (c) 2009, Motorola, Inc (BSD-3-Clause), and
//   the i0 of the Cephes Math Library, Copyright 1984, 1987, 2000 by Stephen L. Moshier (BSD-3-Clause).
// - NumPy's pairwise summation. Copyright (c) 2005-2025, NumPy Developers (BSD-3-Clause).
// Their licenses are in csgame/Licenses/THIRD-PARTY-NOTICES.txt.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KatamariReroll.Import;

/// US pickup voices: the GameBank cues the US release re-recorded.
/// Each cue is PSX ADPCM in FILE_01.BIN's mission sound banks; it is decoded, played at the SPU pitch
/// the PS2 would use, resampled to 48 kHz (scipy's resample_poly, ported
/// exactly) and checked against the slot's canonical USA take. Writes
/// us/voices/bank_NN_voice_KKK_EVENT.wav and manifest.json for
/// Host/UsMode/VoiceReplacementTable. The cue locations ship as us-voices.json.
public sealed class UsVoices
{
    public Action<string> Log = Console.WriteLine;
    static readonly (int, int)[] Filters = { (0, 0), (60, 0), (115, -52), (98, -55), (122, -60) };

    // --- PSX ADPCM --------------------------------------------------------------

    internal static short[] DecodeAdpcm(ReadOnlySpan<byte> raw)
    {
        if (raw.Length % 16 != 0) throw new InvalidDataException("Truncated PSX ADPCM block");
        var result = new short[raw.Length / 16 * 28];
        int previous = 0, older = 0, cursor = 0;
        for (int offset = 0; offset < raw.Length; offset += 16)
        {
            int predictor = raw[offset] >> 4, shift = raw[offset] & 15;
            if (predictor >= Filters.Length || shift > 12 || raw[offset + 1] > 7) throw new InvalidDataException("Invalid PSX ADPCM block header");
            var (first, second) = Filters[predictor];
            for (int i = 2; i < 16; i++)
                foreach (int nibble in new[] { raw[offset + i] & 15, raw[offset + i] >> 4 })
                {
                    int signed = nibble < 8 ? nibble : nibble - 16;
                    int sample = ((signed << 12) >> shift) + ((previous * first + older * second + 32) >> 6);
                    sample = Math.Clamp(sample, -32768, 32767);
                    result[cursor++] = (short)sample;
                    older = previous; previous = sample;
                }
        }
        return result;
    }

    static (short[] Pcm, int Padding) DecodeVoice(byte[] raw)
    {
        if (raw.Length == 0 || raw.Length % 16 != 0) throw new InvalidDataException("Truncated voice allocation");
        int stop = -1;
        for (int offset = 0; offset < raw.Length; offset += 16) if ((raw[offset + 1] & 1) != 0) { stop = offset + 16; break; }
        if (stop < 0) throw new InvalidDataException("Voice cue has no ADPCM end flag");
        return (DecodeAdpcm(raw.AsSpan(0, stop)), raw.Length - stop);
    }

    static int MissionBank(int mission) => mission is >= 1 and <= 24 ? mission + 5 : mission == 25 ? 4 : -1;

    static (int Spu, JsonObject Json) Pitch(int rate, int bend)
    {
        if (bend is < 0 or >= 16384 || rate is < 8000 or > 48000) throw new InvalidDataException("Unsupported non-unity voice tuning; do not assume a playback rate");
        long rateQ16 = (long)(((ulong)((long)rate << 16) * 0x057619F1UL) >> 32) >> 10;
        int spu = (int)Math.Min(0x3FFF, (4096 * rateQ16) >> 16);
        return (spu, new JsonObject
        {
            ["source_vagi_hz"] = rate, ["request_bend_14bit"] = bend, ["rate_q16"] = rateQ16, ["equal_note_q12"] = 4096, ["spu_pitch_q12"] = spu,
            ["effective_hz"] = 48000.0 * spu / 4096,
            ["formula"] = "rate_q16=(((VagiHz<<16)*0x057619F1)>>32)>>10; SPU=(4096*rate_q16)>>16; Hz=48000*SPU/4096",
            ["limit"] = "Recovered initial equal-note/zero-tuning state; later modulation and dispatch are unchanged",
        });
    }

    // --- scipy.signal.resample_poly (window ('kaiser', 5.0), constant padding) ----

    // Cephes i0, x <= 8 (the Kaiser window's arguments are at most beta = 5).
    static readonly double[] I0A =
    {
        -4.41534164647933937950E-18, 3.33079451882223809783E-17, -2.43127984654795469359E-16, 1.71539128555513303061E-15,
        -1.16853328779934516808E-14, 7.67618549860493561688E-14, -4.85644678311192946090E-13, 2.95505266312963983461E-12,
        -1.72682629144155570723E-11, 9.67580903537323691224E-11, -5.18979560163526290666E-10, 2.65982372468238665035E-9,
        -1.30002500998624804212E-8, 6.04699502254191894932E-8, -2.67079385394061173391E-7, 1.11738753912010371815E-6,
        -4.41673835845875056359E-6, 1.64484480707288970893E-5, -5.75419501008210370398E-5, 1.88502885095841655729E-4,
        -5.76375574538582365885E-4, 1.63947561694133579842E-3, -4.32430999505057594430E-3, 1.05464603945949983183E-2,
        -2.37374148058994688156E-2, 4.93052842396707084878E-2, -9.49010970480476444210E-2, 1.71620901522208775349E-1,
        -3.04682672343198398683E-1, 6.76795274409476084995E-1,
    };

    static double I0(double x)
    {
        x = Math.Abs(x);
        if (x > 8.0) throw new ArgumentOutOfRangeException(nameof(x));
        double y = x / 2.0 - 2.0, b0 = I0A[0], b1 = 0, b2 = 0;
        for (int i = 1; i < I0A.Length; i++) { b2 = b1; b1 = b0; b0 = y * b1 - b2 + I0A[i]; }
        return Math.Exp(x) * (0.5 * (b0 - b2));
    }

    /// numpy's pairwise summation (float64 add.reduce over a contiguous array).
    static double PairwiseSum(double[] a, int start, int n)
    {
        if (n < 8)
        {
            double res = -0.0;
            for (int i = 0; i < n; i++) res += a[start + i];
            return res;
        }
        if (n <= 128)
        {
            var r = new double[8];
            for (int j = 0; j < 8; j++) r[j] = a[start + j];
            int i = 8;
            for (; i < n - n % 8; i += 8) for (int j = 0; j < 8; j++) r[j] += a[start + i + j];
            double res = ((r[0] + r[1]) + (r[2] + r[3])) + ((r[4] + r[5]) + (r[6] + r[7]));
            for (; i < n; i++) res += a[start + i];
            return res;
        }
        int n2 = n / 2;
        n2 -= n2 % 8;
        return PairwiseSum(a, start, n2) + PairwiseSum(a, start + n2, n - n2);
    }

    static readonly Dictionary<(int, int), double[]> filters = new();

    /// firwin(2*half+1, 1/max_rate, window=('kaiser', 5.0)) * up.
    static double[] Filter(int up, int down)
    {
        lock (filters)
        {
            if (filters.TryGetValue((up, down), out var cached)) return cached;
            int maxRate = Math.Max(up, down), half = 10 * maxRate, taps = 2 * half + 1;
            double cutoff = 1.0 / maxRate / 1.0, alpha = 0.5 * (taps - 1);
            var h = new double[taps];
            double windowAlpha = (taps - 1) / 2.0, beta = 5.0, i0Beta = I0(beta);
            for (int n = 0; n < taps; n++)
            {
                double m = n - alpha, x = cutoff * m;
                double y = Math.PI * (x == 0 ? 1.0e-20 : x);
                double sinc = Math.Sin(y) / y;
                double left = Math.PI * 1.0e-20;
                double zero = 0.0 * (Math.Sin(left) / left);
                double value = 0 + cutoff * sinc;
                value -= zero;
                double r = (n - windowAlpha) / windowAlpha;
                double w = I0(beta * Math.Sqrt(1 - r * r)) / i0Beta;
                h[n] = value * w;
            }
            double s = 0.0 + PairwiseSum(h, 0, taps);
            for (int n = 0; n < taps; n++) h[n] = h[n] / s * up;
            return filters[(up, down)] = h;
        }
    }

    static int OutputLength(int lenH, int inLen, int up, int down) => ((inLen - 1) * up + lenH - 1) / down + 1;

    static double[] ResamplePoly(double[] x, int up, int down)
    {
        int g = (int)BigInteger.GreatestCommonDivisor(up, down);
        up /= g; down /= g;
        if (up == 1 && down == 1) return (double[])x.Clone();
        int nIn = x.Length;
        long nOutL = (long)nIn * up;
        int nOut = (int)(nOutL / down + (nOutL % down != 0 ? 1 : 0));
        int maxRate = Math.Max(up, down), half = 10 * maxRate;
        var h0 = Filter(up, down);
        int prePad = down - half % down, postPad = 0, preRemove = (half + prePad) / down;
        while (OutputLength(h0.Length + prePad + postPad, nIn, up, down) < nOut + preRemove) postPad++;
        var h = new double[prePad + h0.Length + postPad];
        Array.Copy(h0, 0, h, prePad, h0.Length);
        var y = UpFirDn(h, x, up, down);
        var result = new double[nOut];
        Array.Copy(y, preRemove, result, 0, nOut);
        return result;
    }

    /// scipy.signal.upfirdn's _apply_impl (mode constant 0) for one channel.
    static double[] UpFirDn(double[] h, double[] x, int up, int down)
    {
        int padLen = h.Length + ((-h.Length % up) + up) % up;
        int perPhase = padLen / up;
        // _pad_h: reshape(-1, up).T[:, ::-1].ravel()
        var flip = new double[padLen];
        for (int phase = 0; phase < up; phase++)
            for (int k = 0; k < perPhase; k++)
            {
                int source = (perPhase - 1 - k) * up + phase;
                flip[phase * perPhase + k] = source < h.Length ? h[source] : 0;
            }
        int lenX = x.Length, lenOut = OutputLength(h.Length, lenX, up, down);
        var output = new double[lenOut];
        int t = 0, xIdx = 0, yIdx = 0;
        while (xIdx < lenX && yIdx < lenOut)
        {
            int hIdx = t * perPhase, xConv = xIdx - perPhase + 1;
            if (xConv < 0) { hIdx -= xConv; xConv = 0; }
            double acc = output[yIdx];
            for (; xConv < xIdx + 1; xConv++, hIdx++) acc = acc + x[xConv] * flip[hIdx];
            output[yIdx] = acc;
            yIdx++;
            t += down;
            xIdx += t / up;
            t %= up;
        }
        while (yIdx < lenOut)
        {
            int hIdx = t * perPhase, xConv = xIdx - perPhase + 1;
            double acc = output[yIdx];
            for (; xConv < xIdx + 1; xConv++, hIdx++)
                if (xConv >= 0 && xConv < lenX) acc = acc + x[xConv] * flip[hIdx];
            output[yIdx] = acc;
            yIdx++;
            t += down;
            xIdx += t / up;
            t %= up;
        }
        return output;
    }

    /// The cue at its SPU pitch, at 48 kHz: round-to-nearest PCM16, length rounded to nearest.
    static short[] VoiceResample(short[] pcm, int spuPitch)
    {
        // Fraction(48000 * 4096, 48000 * spu) in lowest terms.
        int g = (int)BigInteger.GreatestCommonDivisor(4096, spuPitch);
        int up = 4096 / g, down = spuPitch / g;
        var converted = ResamplePoly(pcm.Select(v => (double)v).ToArray(), up, down);
        // round(len * up / down), halves to even.
        long numerator = (long)pcm.Length * up;
        long count = numerator / down, remainder = numerator % down;
        if (remainder * 2 > down || (remainder * 2 == down && count % 2 == 1)) count++;
        var result = new short[count];
        for (int i = 0; i < count; i++) result[i] = (short)Math.Clamp(Math.Round(converted[i], MidpointRounding.ToEven), -32768, 32767);
        return result;
    }

    // --- take identity ------------------------------------------------------------

    static double Mean(double[] a) => PairwiseSum(a, 0, a.Length) / a.Length;
    static double Norm(double[] a) { double s = 0; foreach (var v in a) s += v * v; return Math.Sqrt(s); }

    /// Correlation of a with b at lags -200..200 (scipy.signal.correlate, mode full).
    static (double Score, int Lag) BestLag(double[] a, double[] b)
    {
        double denominator = Math.Max(Norm(a) * Norm(b), 1e-24), best = double.NegativeInfinity;
        int bestLag = 0;
        for (int lag = -(b.Length - 1); lag < a.Length; lag++)
        {
            if (Math.Abs(lag) > 200) continue;
            double dot = 0;
            for (int n = Math.Max(0, -lag); n < b.Length && n + lag < a.Length; n++) dot += a[n + lag] * b[n];
            double score = dot / denominator;
            if (score > best) { best = score; bestLag = lag; }
        }
        return (best, bestLag);
    }

    static JsonObject SameVoiceTake(short[] reference, short[] candidate)
    {
        var a = ResamplePoly(reference.Select(v => (double)v).ToArray(), 1, 12);
        var b = ResamplePoly(candidate.Select(v => (double)v).ToArray(), 1, 12);
        double ma = Mean(a), mb = Mean(b);
        for (int i = 0; i < a.Length; i++) a[i] -= ma;
        for (int i = 0; i < b.Length; i++) b[i] -= mb;
        var (rawNcc, rawLag) = BestLag(a, b);
        double durationRatio = (double)candidate.Length / reference.Length;
        // Remove only SPU pitch quantization's tiny duration drift, for the identity proof.
        var normalized = new double[a.Length];
        for (int i = 0; i < a.Length; i++)
        {
            double position = (double)((long)i * b.Length) / a.Length;
            if (position <= 0) normalized[i] = b[0];
            else if (position >= b.Length - 1) normalized[i] = b[^1];
            else
            {
                int k = (int)Math.Floor(position);
                double slope = b[k + 1] - b[k];
                normalized[i] = slope * (position - k) + b[k];
            }
        }
        double mn = Mean(normalized);
        for (int i = 0; i < normalized.Length; i++) normalized[i] -= mn;
        var (normalizedNcc, normalizedLag) = BestLag(a, normalized);
        double ncc = Math.Max(rawNcc, normalizedNcc);
        bool raw = rawNcc >= normalizedNcc;
        return new JsonObject
        {
            ["ncc"] = ncc, ["raw_clock_ncc"] = rawNcc, ["duration_normalized_ncc"] = normalizedNcc,
            ["selected_identity_proof"] = raw ? "raw_clock" : "duration_normalized_4k_interpolation",
            ["offset_seconds"] = (raw ? rawLag : normalizedLag) / 4000.0, ["duration_ratio"] = durationRatio,
            ["identity_only_duration_normalization"] = "reference/candidate length; delivered PCM is not normalized",
            ["accepted"] = ncc >= .85 && Math.Abs(durationRatio - 1) <= .005,
        };
    }

    // --- WAV --------------------------------------------------------------------

    static byte[] Wav(short[] pcm)
    {
        var data = new byte[pcm.Length * 2];
        Buffer.BlockCopy(pcm, 0, data, 0, data.Length);
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, System.Text.Encoding.ASCII, true))
        {
            w.Write("RIFF"u8); w.Write(36 + data.Length); w.Write("WAVE"u8);
            w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(48000); w.Write(96000); w.Write((short)2); w.Write((short)16);
            w.Write("data"u8); w.Write(data.Length); w.Write(data);
        }
        return stream.ToArray();
    }

    static byte[] PcmBytes(short[] pcm) { var b = new byte[pcm.Length * 2]; Buffer.BlockCopy(pcm, 0, b, 0, b.Length); return b; }

    // --- entry --------------------------------------------------------------------

    static JsonDocument Table()
    {
        using var stream = typeof(UsVoices).Assembly.GetManifestResourceStream("us-voices.json")
            ?? throw new InvalidOperationException("us-voices.json is not embedded");
        return JsonDocument.Parse(stream);
    }

    public JsonObject Run(UsDisc disc, string outDir)
    {
        Directory.CreateDirectory(outDir);
        using var table = Table();
        var root = table.RootElement;
        var elfHash = disc.Sha256("SLUS_210.08");
        if (elfHash != root.GetProperty("elf_sha256").GetString()) throw new InvalidDataException("Voice tuning metadata requires the verified USA executable");
        var fileHash = disc.Sha256("FILE_01.BIN");
        var banks = new SortedDictionary<int, JsonObject>();
        var withheld = new JsonObject();
        int imported = 0;
        using var file01 = disc.Open("FILE_01.BIN");
        foreach (var slotEntry in root.GetProperty("slots").EnumerateObject())
        {
            int slot = int.Parse(slotEntry.Name);
            var cue = slotEntry.Value;
            int kind = cue.GetProperty("kind").GetInt32(), bend = cue.GetProperty("request_bend_14bit").GetInt32();
            string evt = cue.GetProperty("event").GetString(), classification = cue.GetProperty("classification").GetString();
            if (slot != 120 + 2 * (kind - 1) + (evt == "hit" ? 1 : 0)) throw new InvalidDataException("Voice dispatch slot does not match the recovered variant");
            var canonical = cue.GetProperty("canonical");
            var canonicalRaw = UsDisc.ReadAt(file01, canonical.GetProperty("offset").GetInt64(), canonical.GetProperty("bytes").GetInt32());
            if (UsData.Sha(canonicalRaw) != canonical.GetProperty("sha256").GetString()) throw new InvalidDataException("Canonical USA cue hash mismatch");
            var (canonicalPcm, _) = DecodeVoice(canonicalRaw);
            if (UsData.Sha(PcmBytes(canonicalPcm)) != canonical.GetProperty("pcm_sha256").GetString()) throw new InvalidDataException("Canonical USA PCM hash mismatch");
            var reference = VoiceResample(canonicalPcm, Pitch(canonical.GetProperty("rate").GetInt32(), bend).Spu);
            foreach (var physical in cue.GetProperty("cues").EnumerateArray())
            {
                int bank = physical.GetProperty("bank").GetInt32();
                var missions = Enumerable.Range(1, 25).Where(m => MissionBank(m) == bank).ToArray();
                if (missions.Length == 0) continue;
                var key = $"{bank}:{slot}";
                try
                {
                    var (spu, pitch) = Pitch(physical.GetProperty("rate").GetInt32(), bend);
                    long offset = physical.GetProperty("offset").GetInt64();
                    var raw = UsDisc.ReadAt(file01, offset, physical.GetProperty("bytes").GetInt32());
                    if (UsData.Sha(raw) != physical.GetProperty("sha256").GetString()) throw new InvalidDataException("Bank cue hash mismatch");
                    var (pcm, padding) = DecodeVoice(raw);
                    var converted = VoiceResample(pcm, spu);
                    var match = SameVoiceTake(reference, converted);
                    if (!match["accepted"].GetValue<bool>()) throw new InvalidDataException("Bank take does not corroborate the classified USA reference: " + match.ToJsonString());
                    var name = $"bank_{bank:00}_voice_{kind:000}_{evt}.wav";
                    var wav = Wav(converted);
                    var path = Path.Combine(outDir, name);
                    File.WriteAllBytes(path + ".new", wav);
                    Platform.FileRetry.Move(path + ".new", path);
                    if (!banks.TryGetValue(bank, out var entries)) banks[bank] = entries = new JsonObject();
                    entries[slot.ToString()] = new JsonObject
                    {
                        ["file"] = name, ["bank_index"] = bank, ["missions"] = new JsonArray(missions.Select(m => (JsonNode)m).ToArray()), ["gamebank_slot"] = slot,
                        ["scream_kind"] = kind, ["event"] = evt, ["classification"] = classification,
                        ["source_offset"] = offset, ["source_bytes"] = raw.Length, ["source_sha256"] = UsData.Sha(raw),
                        ["source_pcm_sha256"] = UsData.Sha(PcmBytes(pcm)), ["source_samples"] = pcm.Length,
                        ["pitch"] = pitch, ["canonical_take_match"] = match, ["trailing_padding_bytes"] = padding,
                        ["sample_rate"] = 48000, ["channels"] = 1, ["samples"] = converted.Length, ["duration_seconds"] = converted.Length / 48000.0,
                        ["pcm_sha256"] = UsData.Sha(PcmBytes(converted)), ["output_sha256"] = UsData.Sha(wav),
                        ["encoder"] = "scipy polyphase, round-to-nearest PCM16; output sample count rounded to nearest", ["validation_version"] = 2,
                    };
                    imported++;
                }
                catch (InvalidDataException error) { withheld[key] = error.Message; }
            }
        }
        // Cues that us-voices.json holds back (unlike the reference copy, which those levels play: VoiceReplacementTable).
        foreach (var key in root.GetProperty("withheld").EnumerateArray())
            withheld[key.GetString()] = "Bank take does not corroborate the classified USA reference (research classification)";
        var banksJson = new JsonObject();
        foreach (var (bank, entries) in banks) banksJson[bank.ToString()] = entries;
        var manifest = new JsonObject
        {
            ["format_version"] = 2, ["source_sha256"] = fileHash, ["voice_cues_sha256"] = UsData.Sha(root.GetRawText()), ["elf_sha256"] = elfHash,
            ["disc_file_sha256"] = fileHash, ["banks"] = banksJson, ["withheld"] = withheld,
        };
        UsData.WriteJson(Path.Combine(outDir, "manifest.json"), manifest);
        Log($"US voices: {imported} bank cues, {withheld.Count} withheld");
        return manifest;
    }
}
