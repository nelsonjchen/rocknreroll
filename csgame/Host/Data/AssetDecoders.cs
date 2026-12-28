using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text.Json;
using UnityEngine;
using EngineValues = KatamariReroll.Host.Render.EngineValues;
using ReducedArt = KatamariReroll.Host.Render.ReducedArt;
using UsMode = KatamariReroll.Host.UsMode;

namespace KatamariReroll.Data;

/// Raw Unity texture data to Godot images. Rows stay in Unity order (bottom
/// row first), so Unity UVs address the same texels without flipping.
static class TextureLoader
{
    public static Texture2D Empty(int width, int height) => Texture2D.FromGodot("", null).WithSize(width, height);

    // Alpha8 is stored as white luminance plus the original alpha, even for
    // atlas texels outside glyph rectangles. Decode and upload the whole
    // immutable image on the read-ahead worker; no scene objects are touched.
    internal static Godot.Texture2D PrepareAlphaAtlas(SerializedFileData file, JsonElement record)
    {
        var path = file.SidePath(record, out var side);
        if (path == null || side.GetProperty("format").GetInt32() != 1) return null;
        int width = side.GetProperty("width").GetInt32(), height = side.GetProperty("height").GetInt32();
        if (width <= 0 || height <= 0 || SideFiles.Read(path) is not { } bytes) return null;
        var image = IsFieldAtlas(record) ? FieldImage(bytes, width, height) : AlphaImage(bytes, width, height);
        if (UsMode.TextureOverrides.Replace(file, record, image) is not { } replacement) return Upload(image);
        image.Dispose();
        return Upload(replacement);
    }

    /// At or above this many texels a texture's decode and upload take whole
    /// milliseconds (a 4096x2048 RGBA chain is 44.7 MB: 35-47 ms on one frame).
    internal const int WorkerTexels = 1024 * 1024;

    // The same decode and upload Load does, run on the scene's read-ahead
    // worker for large textures, so a staged scene's mount frame does not
    // spend tens of milliseconds copying them.
    internal static Godot.Texture2D PrepareLarge(SerializedFileData file, JsonElement record)
    {
        var path = file.SidePath(record, out var side);
        if (path == null || side.ValueKind != JsonValueKind.Object
            || !side.TryGetProperty("width", out var w) || !side.TryGetProperty("height", out var h)) return null;
        int width = w.GetInt32(), height = h.GetInt32();
        if (width <= 0 || height <= 0 || (long)width * height < WorkerTexels || SideFiles.Read(path) is not { } bytes) return null;
        var format = side.GetProperty("format").GetInt32();
        var mips = side.TryGetProperty("mips", out var m) ? m.GetInt32() : 1;
        // The wide King is painted from this one's pixels here, so it is always a texture of its own.
        bool king = width == 1610 && height == 886 && SerializedFileData.Data(record).GetProperty("m_Name").ValueEquals("king_result");
        if (!king && !UsMode.TextureOverrides.Has(file, record))
            return SharedTextures.Get(ShapeOf(record, width, height, format, mips, bytes), path, bytes, () => Upload(Decode(bytes, width, height, format, mips)));
        var image = Decode(bytes, width, height, format, mips);
        image = UsMode.TextureOverrides.Replace(file, record, image) ?? image;
        if (image == null) return null;
        var texture = Godot.ImageTexture.CreateFromImage(image);
        if (king) Host.WideArt.PrepareKing(texture, image);
        return texture;
    }

    static SharedTextures.Shape ShapeOf(JsonElement record, int width, int height, int format, int mips, byte[] bytes) =>
        new(SerializedFileData.Data(record).GetProperty("m_Name").GetString(), width, height, format, mips, bytes.Length);

    internal static Godot.ImageTexture Upload(Godot.Image image)
    {
        try { return image == null ? null : Godot.ImageTexture.CreateFromImage(image); }
        finally { EngineValues.DisposeOnMain(image); }
    }

    /// The tutorial's and the pause menu's controller pictures, 65 MB for five controllers in every position,
    /// of which a player sees one controller's few. Each is read and made when it is first drawn.
    static readonly string[] controllers = { "joy-con_", "procon", "ps4", "xbox" };
    internal static bool MadeWhenShown(SerializedFileData file, JsonElement record) =>
        SerializedFileData.Data(record).TryGetProperty("m_Name", out var name) && name.GetString() is { } called
        && Array.Exists(controllers, c => called.StartsWith(c, StringComparison.Ordinal)) && !UsMode.TextureOverrides.Has(file, record);

    /// TextMesh Pro's atlases hold one number per texel, a distance, and only its shader reads
    /// them (NativeCanvas). One byte a texel is enough: the retail font's 4096x8192 atlas took 64 MB
    /// as white with alpha, and as much again in Godot's upload buffer. Other Alpha8 textures keep that form.
    static bool IsFieldAtlas(JsonElement record) =>
        SerializedFileData.Data(record).TryGetProperty("m_Name", out var name) && name.GetString().EndsWith(" SDF Atlas", StringComparison.Ordinal);

    static Godot.Image FieldImage(byte[] bytes, int width, int height)
    {
        if (bytes.Length != checked(width * height)) Array.Resize(ref bytes, width * height);
        return Godot.Image.CreateFromData(width, height, false, Godot.Image.Format.R8, bytes);
    }

    static unsafe Godot.Image AlphaImage(byte[] bytes, int width, int height)
    {
        int pixels = checked(width * height);
        int size = checked(pixels * 2);
        int available = Math.Min(pixels, bytes.Length);
        // Godot copies the span into its image storage. Keep the transient
        // expansion off the managed large-object heap.
        void* scratch = NativeMemory.Alloc((nuint)size);
        try
        {
            var la = new Span<byte>(scratch, size);
            WhiteWithAlpha(bytes.AsSpan(0, available), MemoryMarshal.Cast<byte, ushort>(la));
            la[(available * 2)..].Clear();
            return Godot.Image.CreateFromData(width, height, false, Godot.Image.Format.La8, la);
        }
        finally { NativeMemory.Free(scratch); }
    }

    // Apart from Load: a function made there keeps everything that its others use too, the whole picture's bytes among it.
    static ReducedArt Smaller(string path, int width, int height, int format) => format == 1 || !ReducedArt.Fits(width, height) ? null
        : new(() => SideFiles.Read(path) is { } bytes ? Decode(bytes, width, height, format, 1) : null);
    static Func<Godot.Texture2D> Later(string path, int width, int height, int format, int mips) =>
        () => SideFiles.Read(path) is { } bytes ? Upload(Decode(bytes, width, height, format, mips)) : null;

    /// A picture whose file can't be read now is empty, and gets its pixels later (UnreadFiles).
    public static Texture2D Load(SerializedFileData file, JsonElement record, JsonElement d, Godot.Texture2D prepared = null)
    {
        try { return Load(file, record, d, prepared, true); }
        catch (Exception e) when (UnreadFiles.Unreadable(e))
        {
            Debug.LogWarning($"Picture {d.GetProperty("m_Name").GetString()} in {file.Name}: {e.Message}");
            var empty = Load(file, record, d, null, false);
            Later(empty, file, record.Clone());
            return empty;
        }
    }

    static void Later(Texture2D empty, SerializedFileData file, JsonElement record) => UnreadFiles.Add(empty, file.SidePath(record, out _), unread =>
    {
        var (texture, read) = ((Texture2D)unread, Load(file, record, SerializedFileData.Data(record), null, true));
        (texture.Reduced, texture.FieldInRed, texture.godotTexture) = (read.Reduced, read.FieldInRed, read.godotTexture);
    });

    static Texture2D Load(SerializedFileData file, JsonElement record, JsonElement d, Godot.Texture2D prepared, bool read)
    {
        var path = file.SidePath(record, out var side);
        var width = side.ValueKind == JsonValueKind.Object && side.TryGetProperty("width", out var w) ? w.GetInt32() : 0;
        var height = side.ValueKind == JsonValueKind.Object && side.TryGetProperty("height", out var h) ? h.GetInt32() : 0;
        Godot.Texture2D texture = prepared;
        ReducedArt reduced = null;
        bool later = prepared == null && path != null && width > 0 && height > 0 && MadeWhenShown(file, record);
        var bytesRead = read && !later && prepared == null && path != null && width > 0 && height > 0 ? SideFiles.Read(path) : null;
        if (bytesRead != null)
        {
            var format = side.GetProperty("format").GetInt32();
            var mips = side.TryGetProperty("mips", out var m) ? m.GetInt32() : 1;
            Godot.Image Pixels() => format == 1 && IsFieldAtlas(record) ? FieldImage(bytesRead, width, height) : Decode(bytesRead, width, height, format, mips);
            Godot.Image replacement = null;
            if (UsMode.TextureOverrides.Has(file, record))
            {
                using var image = Pixels();
                replacement = UsMode.TextureOverrides.Replace(file, record, image);
            }
            texture = replacement != null ? Upload(replacement)
                : SharedTextures.Get(ShapeOf(record, width, height, format, mips, bytesRead), path, bytesRead, () => Upload(Pixels()));
            // Any picture small enough may be a UI one; its pixels are read again only if one is drawn small.
            if (texture != null && replacement == null) reduced = Smaller(path, width, height, format);
        }
        var result = Texture2D.FromGodot(d.GetProperty("m_Name").GetString(), texture).WithSize(width, height);
        if (later)
        {
            int format = side.GetProperty("format").GetInt32(), mips = side.TryGetProperty("mips", out var m) ? m.GetInt32() : 1;
            result.makeLater = Later(path, width, height, format, mips);
            reduced = Smaller(path, width, height, format);
        }
        result.FieldInRed = side.ValueKind == JsonValueKind.Object && side.TryGetProperty("format", out var stored) && stored.GetInt32() == 1
            && texture is Godot.ImageTexture made && made.GetFormat() == Godot.Image.Format.R8;
        if (d.TryGetProperty("m_TextureSettings", out var settings))
        {
            result.filterMode = (FilterMode)settings.GetProperty("m_FilterMode").GetInt32();
            result.wrapMode = (TextureWrapMode)settings.GetProperty("m_WrapU").GetInt32();
            result.anisoLevel = settings.GetProperty("m_Aniso").GetInt32();
            if (result.filterMode != FilterMode.Point) result.Reduced = reduced;
            if (settings.TryGetProperty("m_MipBias", out var mipBias)) result.mipMapBias = mipBias.GetSingle();
        }
        return result;
    }

    public static Cubemap LoadCube(SerializedFileData file, JsonElement record, JsonElement d)
    {
        var result=new Cubemap { name=d.GetProperty("m_Name").GetString(), width=d.GetProperty("m_Width").GetInt32(), height=d.GetProperty("m_Height").GetInt32() };
        try { FillCube(result,file,record,d); }
        catch (Exception e) when (UnreadFiles.Unreadable(e))
        {
            Debug.LogWarning($"Cubemap {result.name} in {file.Name}: {e.Message}");
            var kept=record.Clone();
            UnreadFiles.Add(result,file.SidePath(record,out _),late=>FillCube((Cubemap)late,file,kept,SerializedFileData.Data(kept)));
        }
        return result;
    }

    static void FillCube(Cubemap result, SerializedFileData file, JsonElement record, JsonElement d)
    {
        var path=file.SidePath(record,out var side);
        var bytes=SideFiles.Read(path);
        int format, mips, faceBytes;
        if (bytes != null)
        {
            format = side.GetProperty("format").GetInt32();
            mips = side.GetProperty("mips").GetInt32();
            faceBytes = side.GetProperty("face_bytes").GetInt32();
        }
        else
        {
            if (!d.TryGetProperty("m_TextureFormat", out var textureFormat) ||
                !d.TryGetProperty("m_MipCount", out var mipCount) ||
                !d.TryGetProperty("m_CompleteImageSize", out var imageSize)) return;
            format = textureFormat.GetInt32();
            mips = mipCount.GetInt32();
            faceBytes = imageSize.GetInt32();
            bytes = ReadLooseCube(file, d, format, mips, faceBytes, result.width, result.height);
        }
        if(bytes==null) return;
        if(faceBytes<=0 || bytes.Length!=6L*faceBytes) throw new InvalidDataException("Cubemap needs six complete face chains");
        var faces=new Godot.Collections.Array<Godot.Image>();
        for(int i=0;i<6;i++)
        {
            var face=new byte[faceBytes];Buffer.BlockCopy(bytes,i*faceBytes,face,0,faceBytes);
            var image=Decode(face,result.width,result.height,format,mips);
            if(image==null) return;
            faces.Add(image);
        }
        var cube=new Godot.Cubemap();
        var created=cube.CreateFromImages(faces);EngineValues.Own((Godot.Collections.Array)faces).Dispose();
        if(created!=Godot.Error.Ok) {cube.Dispose();return;}
        result.godotCubemap=cube;
    }

    // Older imports kept the generated scene cubemap's stream descriptor
    // without a sidecar. The original loose file still has all six mip chains.
    static byte[] ReadLooseCube(SerializedFileData file, JsonElement data, int format, int mips,
        int faceBytes, int width, int height)
    {
        if (format != 24 || !file.Name.StartsWith("level", StringComparison.Ordinal)
            || !int.TryParse(file.Name.AsSpan(5), out _) || !data.TryGetProperty("m_StreamData", out var stream)
            || !stream.TryGetProperty("path", out var name) || name.GetString() != file.Name + ".resS"
            || width <= 0 || width != height || mips <= 0
            || faceBytes != DataSize(width, height, Godot.Image.Format.BptcRgbfu, mips > 1))
            return null;
        long offset = stream.GetProperty("offset").GetInt64();
        long size = stream.GetProperty("size").GetInt64();
        if (offset < 0 || size != 6L * faceBytes || size > int.MaxValue) return null;
        var path = Path.Combine(Application.DataRoot, name.GetString());
        if (!File.Exists(path)) return null;
        using var source = File.OpenRead(path);
        if (offset > source.Length - size) return null;
        source.Position = offset;
        var bytes = new byte[(int)size];
        source.ReadExactly(bytes);
        return bytes;
    }

    static Godot.Image Decode(byte[] data, int width, int height, int unityFormat, int mips)
    {
        Godot.Image.Format format;
        switch (unityFormat)
        {
            case 1: // Alpha8: white with alpha.
                return AlphaImage(data, width, height);
            case 3: format = Godot.Image.Format.Rgb8; break;
            case 4: format = Godot.Image.Format.Rgba8; break;
            case 5: // ARGB32 -> RGBA: rotate each pixel's bytes (little-endian words).
                data = Swizzle(data, static v => (v >> 8) | (v << 24));
                format = Godot.Image.Format.Rgba8;
                break;
            case 14: // BGRA32 -> RGBA: swap the red and blue bytes.
                data = Swizzle(data, static v => (v & 0xFF00FF00u) | ((v & 0xFFu) << 16) | ((v >> 16) & 0xFFu));
                format = Godot.Image.Format.Rgba8;
                break;
            case 7: format = Godot.Image.Format.Rgb565; break;
            case 10: format = Godot.Image.Format.Dxt1; break;
            case 12: format = Godot.Image.Format.Dxt5; break;
            case 13: format = Godot.Image.Format.Rgba4444; break;
            case 17: format = Godot.Image.Format.Rgbah; break;
            case 20: format = Godot.Image.Format.Rgbaf; break;
            case 24: format = Godot.Image.Format.BptcRgbfu; break;
            case 25: format = Godot.Image.Format.BptcRgba; break;
            case 63: format = Godot.Image.Format.R8; break;
            default:
                Debug.LogWarning($"Unsupported texture format {unityFormat}");
                return null;
        }
        return Fit(data, width, height, format, mips > 1);
    }

    // La8 texels (255, alpha) as little-endian words, sixteen at a time.
    static void WhiteWithAlpha(ReadOnlySpan<byte> alpha, Span<ushort> texels)
    {
        if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Texture expansion assumes little-endian words");
        int i = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            var white = Vector128.Create((ushort)0xFF);
            for (; i + 16 <= alpha.Length; i += 16)
            {
                var (low, high) = Vector128.Widen(Vector128.Create(alpha.Slice(i, 16)));
                (Vector128.ShiftLeft(low, 8) | white).CopyTo(texels.Slice(i, 8));
                (Vector128.ShiftLeft(high, 8) | white).CopyTo(texels.Slice(i + 8, 8));
            }
        }
        for (; i < alpha.Length; i++) texels[i] = (ushort)(0xFF | alpha[i] << 8);
    }

    static byte[] Swizzle(byte[] src, Func<uint, uint> convert)
    {
        var dst = new byte[src.Length / 4 * 4];
        var from = MemoryMarshal.Cast<byte, uint>(src.AsSpan(0, dst.Length));
        var to = MemoryMarshal.Cast<byte, uint>(dst.AsSpan());
        if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("Texture swizzles assume little-endian words");
        for (int i = 0; i < from.Length; i++) to[i] = convert(from[i]);
        return dst;
    }

    // Godot's byte count for a format/size/chain, computed once per shape.
    // Probing with a throwaway image avoids reimplementing Godot's block and
    // mip rounding; the cache avoids repeating the probe for every texture.
    // The read-ahead worker and the game's thread both decode textures.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<(int, int, Godot.Image.Format, bool), int> dataSizes = new();
    internal static int DataSize(int width, int height, Godot.Image.Format format, bool mipmaps)
    {
        var key = (width, height, format, mipmaps);
        if (!dataSizes.TryGetValue(key, out var size))
        {
            using var probe = Godot.Image.CreateEmpty(width, height, mipmaps, format);
            dataSizes[key] = size = (int)probe.GetDataSize();
        }
        return size;
    }

    /// Godot wants the exact byte count for the requested chain. Unity's
    /// chain matches Godot's for full chains; otherwise use the base level.
    static Godot.Image Fit(byte[] data, int width, int height, Godot.Image.Format format, bool mipmaps)
    {
        if (mipmaps)
        {
            var expected = DataSize(width, height, format, true);
            if (data.Length >= expected) return Godot.Image.CreateFromData(width, height, true, format, Slice(data, expected));
        }
        var baseSize = DataSize(width, height, format, false);
        if (data.Length < baseSize)
        {
            Debug.LogWarning($"Texture data short: {data.Length} < {baseSize} ({format} {width}x{height})");
            return null;
        }
        return Godot.Image.CreateFromData(width, height, false, format, Slice(data, baseSize));
    }

    static byte[] Slice(byte[] data, int length)
    {
        if (data.Length == length) return data;
        var copy = new byte[length];
        Buffer.BlockCopy(data, 0, copy, 0, length);
        return copy;
    }
}

/// Unity-side vertex arrays for scripts that read Mesh.vertices etc.
static class MeshArrays
{
    public static void Load(Mesh mesh)
    {
        if (mesh.source is not MeshSource source) return;
        var bytes = SideFiles.Read(source.Path);
        if (bytes != null) Fill(mesh, source, bytes);
    }

    /// Fills the Unity-side arrays from already-read side data.
    public static void Fill(Mesh mesh, MeshSource source, byte[] bytes)
    {
        if (source.Position is { } p) mesh.vertices = Vectors3(bytes, p);
        if (source.Normal is { } n) mesh.normals = Vectors3(bytes, n);
        if (source.UV is { } uv) mesh.uv = Vectors2(bytes, uv);
        if (source.Color is { } c)
        {
            var floats = Floats(bytes, c);
            var colors = new Color[floats.Length / 4];
            for (var i = 0; i < colors.Length; i++) colors[i] = new Color(floats[i * 4], floats[i * 4 + 1], floats[i * 4 + 2], floats[i * 4 + 3]);
            mesh.colors = colors;
        }
        int indexCount = 0;
        foreach (var sub in source.Submeshes) indexCount += sub.Count;
        var triangles = new int[indexCount];
        int next = 0;
        foreach (var sub in source.Submeshes)
        {
            MemoryMarshal.Cast<byte, int>(bytes.AsSpan(sub.Offset, sub.Count * 4)).CopyTo(triangles.AsSpan(next));
            next += sub.Count;
        }
        mesh.triangles = triangles;
    }

    public static ReadOnlySpan<float> Floats(byte[] bytes, MeshSource.Stream stream)
    {
        var count = stream.Count * stream.Width;
        return MemoryMarshal.Cast<byte, float>(bytes.AsSpan(stream.Offset, count * 4));
    }

    static Vector3[] Vectors3(byte[] bytes, MeshSource.Stream stream)
    {
        var f = Floats(bytes, stream);
        var result = new Vector3[f.Length / 3];
        for (var i = 0; i < result.Length; i++) result[i] = new Vector3(f[i * 3], f[i * 3 + 1], f[i * 3 + 2]);
        return result;
    }

    static Vector2[] Vectors2(byte[] bytes, MeshSource.Stream stream)
    {
        var f = Floats(bytes, stream);
        var result = new Vector2[f.Length / 2];
        for (var i = 0; i < result.Length; i++) result[i] = new Vector2(f[i * 2], f[i * 2 + 1]);
        return result;
    }
}

/// ParticleSystem module data to the shim's main/emission state.
static class ParticleLoader
{
    // A mission's 90 emitters are copies of about six. One copy of each's data is held, by them alone.
    static readonly Dictionary<ulong, WeakReference<object>> shared = new();

    /// A system's or its renderer's data (a JsonElement), without what the host never reads: the object it is
    /// on, and the modules that are off, which are three quarters of it.
    internal static object Shared(JsonElement d)
    {
        var text = new ArrayBufferWriter<byte>(16 << 10);
        text.Write("{"u8);
        foreach (var property in d.EnumerateObject())
        {
            if (property.NameEquals("m_GameObject") || Off(property)) continue;
            text.Write(text.WrittenCount > 1 ? ",\""u8 : "\""u8);
            text.Write(JsonMarshal.GetRawUtf8PropertyName(property));
            text.Write("\":"u8);
            text.Write(JsonMarshal.GetRawUtf8Value(property.Value));
        }
        text.Write("}"u8);
        ulong key = 14695981039346656037;
        foreach (byte b in text.WrittenSpan) key = (key ^ b) * 1099511628211;
        if (shared.TryGetValue(key, out var weak) && weak.TryGetTarget(out var held) &&
            JsonMarshal.GetRawUtf8Value((JsonElement)held).SequenceEqual(text.WrittenSpan)) return held;
        var reader = new Utf8JsonReader(text.WrittenSpan);
        object data = JsonElement.ParseValue(ref reader);
        shared[key] = new(data);
        return data;
    }

    // Read whether they are on or not: the initial values, and the bursts.
    static bool Off(JsonProperty module) =>
        module.Name.EndsWith("Module", StringComparison.Ordinal) && !module.NameEquals("InitialModule") && !module.NameEquals("EmissionModule")
        && module.Value.ValueKind == JsonValueKind.Object && module.Value.TryGetProperty("enabled", out var enabled) && enabled.ValueKind == JsonValueKind.False;

    public static void Fill(ParticleSystem ps, JsonElement d, UnityLoader loader, LoadContext context)
    {
        ps.source = Shared(d);
        var main = ps.main;
        main.duration = FieldReader.F(d, "lengthInSec");
        main.simulationSpeed = FieldReader.F(d, "simulationSpeed");
        main.loop = Flag(d, "looping");
        main.prewarm = Flag(d, "prewarm");
        main.playOnAwake = Flag(d, "playOnAwake");
        main.useUnscaledTime = Flag(d, "useUnscaledTime");
        main.stopAction = (ParticleSystemStopAction)Int(d, "stopAction");
        main.scalingMode = (ParticleSystemScalingMode)Int(d, "scalingMode");
        main.simulationSpace = (ParticleSystemSimulationSpace)Int(d, "moveWithTransform");
        if (main.simulationSpace == ParticleSystemSimulationSpace.Custom && d.TryGetProperty("moveWithCustomTransform", out var space))
            main.customSimulationSpace = loader.Resolve(context, space) as Transform;
        if (d.TryGetProperty("startDelay", out var delay)) main.startDelay = Curve(delay);
        if (d.TryGetProperty("InitialModule", out var initial))
        {
            main.startLifetime = Curve(initial.GetProperty("startLifetime"));
            main.startSpeed = Curve(initial.GetProperty("startSpeed"));
            main.startSize = Curve(initial.GetProperty("startSize"));
            main.startRotation = Curve(initial.GetProperty("startRotation"));
            main.gravityModifier = Curve(initial.GetProperty("gravityModifier"));
            main.startColor = GradientOf(initial.GetProperty("startColor"));
            main.maxParticles = Int(initial, "maxNumParticles", 1000);
        }
        if (d.TryGetProperty("EmissionModule", out var emissionData))
        {
            var emission = ps.emission;
            emission.enabled = Flag(emissionData, "enabled", true);
            if (emissionData.TryGetProperty("rateOverTime", out var rate)) emission.rateOverTime = Curve(rate);
            if (emissionData.TryGetProperty("rateOverDistance", out var distance)) emission.rateOverDistance = Curve(distance);
        }
    }

    static int Int(JsonElement d, string name, int fallback = 0) =>
        d.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? (int)v.GetInt64() : fallback;

    static bool Flag(JsonElement d, string name, bool fallback = false) =>
        d.TryGetProperty(name, out var v) ? FieldReader.Bool(v) : fallback;

    // minMaxState: 0 constant, 1 curve, 2 two curves, 3 two constants.
    static MinMaxCurve Curve(JsonElement e)
    {
        var scalar = FieldReader.F(e, "scalar");
        return Int(e, "minMaxState") switch
        {
            1 => new MinMaxCurve(scalar, FieldReader.Curve(e.GetProperty("maxCurve"))),
            2 => new MinMaxCurve { mode = ParticleSystemCurveMode.TwoCurves, curveMultiplier = scalar, curveMin = FieldReader.Curve(e.GetProperty("minCurve")), curveMax = FieldReader.Curve(e.GetProperty("maxCurve")) },
            3 => new MinMaxCurve(FieldReader.F(e, "minScalar"), scalar),
            _ => new MinMaxCurve(scalar),
        };
    }

    // minMaxState: 0 color, 1 gradient, 2 two colors, 3 two gradients, 4 random color.
    internal static MinMaxGradient GradientOf(JsonElement e) => Int(e, "minMaxState") switch
    {
        1 => new MinMaxGradient(FieldReader.GradientOf(e.GetProperty("maxGradient"))),
        4 => new MinMaxGradient { mode = ParticleSystemGradientMode.RandomColor, gradientMax = FieldReader.GradientOf(e.GetProperty("maxGradient")) },
        2 => new MinMaxGradient(FieldReader.C(e.GetProperty("minColor")), FieldReader.C(e.GetProperty("maxColor"))),
        3 => new MinMaxGradient { mode = ParticleSystemGradientMode.TwoGradients, gradientMin = FieldReader.GradientOf(e.GetProperty("minGradient")), gradientMax = FieldReader.GradientOf(e.GetProperty("maxGradient")) },
        _ => new MinMaxGradient(FieldReader.C(e.GetProperty("maxColor"))),
    };
}
