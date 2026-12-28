using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using UnityEngine;

namespace KatamariReroll.Data;

/// Converts dumped type-tree values into C# field values under Unity's
/// serialization rules. Object references resolve through the loader.
public sealed class FieldReader
{
    readonly UnityLoader loader;

    public FieldReader(UnityLoader loader) { this.loader = loader; }

    public void Fill(object target, JsonElement data, LoadContext context, List<TMPro.TMP_FontAsset.GlyphInfo> glyphs = null)
    {
        if (data.ValueKind != JsonValueKind.Object) return;
        foreach (var field in SerializedLayout.For(target.GetType()).fields)
        {
            if (!data.TryGetProperty(field.Name, out var value)) continue;
            try
            {
                if (glyphs != null && field.Name == nameof(TMPro.TMP_FontAsset.m_glyphInfoList))
                {
                    ((TMPro.TMP_FontAsset)target).m_glyphInfoList = glyphs;
                    continue;
                }
                // Only inline classes/structs fill into the current value;
                // skip the reflective read for every other field.
                var current = FillsInPlace(field.FieldType) ? field.GetValue(target) : null;
                field.SetValue(target, Convert(value, field.FieldType, current, context));
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning($"{target.GetType().Name}.{field.Name}: {e.Message}");
            }
        }
        if (target is ISerializationCallbackReceiver receiver) receiver.OnAfterDeserialize();
    }

    static readonly Dictionary<Type, bool> fillsInPlace = new();

    /// Whether Convert fills `type` as an inline serializable class or struct
    /// (the final branch), which starts from the field's current value.
    static bool FillsInPlace(Type type)
    {
        if (fillsInPlace.TryGetValue(type, out var inline)) return inline;
        inline = !(type == typeof(string) || type.IsEnum || type.IsPrimitive || type.IsArray
            || type == typeof(Vector2) || type == typeof(Vector3) || type == typeof(Vector4) || type == typeof(Quaternion)
            || type == typeof(Color) || type == typeof(Color32) || type == typeof(Rect) || type == typeof(Vector2Int)
            || type == typeof(Vector3Int) || type == typeof(Bounds) || type == typeof(LayerMask) || type == typeof(AnimationCurve)
            || type == typeof(Gradient) || type == typeof(Matrix4x4) || typeof(UnityEngine.Object).IsAssignableFrom(type)
            || type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>));
        fillsInPlace[type] = inline;
        return inline;
    }

    public static float Float(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Number) return e.GetSingle();
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("$float", out var special))
            return special.GetString() switch { "inf" => float.PositiveInfinity, "-inf" => float.NegativeInfinity, _ => float.NaN };
        if (e.ValueKind is JsonValueKind.True) return 1f;
        return 0f;
    }

    public static bool Bool(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.Number => e.GetDouble() != 0,
        _ => false,
    };

    public static float F(JsonElement parent, string name) => parent.TryGetProperty(name, out var v) ? Float(v) : 0f;

    public static Vector2 V2(JsonElement e) => new(F(e, "x"), F(e, "y"));
    public static Vector3 V3(JsonElement e) => new(F(e, "x"), F(e, "y"), F(e, "z"));
    public static Vector4 V4(JsonElement e) => new(F(e, "x"), F(e, "y"), F(e, "z"), F(e, "w"));
    public static Quaternion Q(JsonElement e) => new(F(e, "x"), F(e, "y"), F(e, "z"), F(e, "w"));
    public static Color C(JsonElement e) => new(F(e, "r"), F(e, "g"), F(e, "b"), F(e, "a"));
    public static Rect R(JsonElement e) => new(F(e, "x"), F(e, "y"), F(e, "width"), F(e, "height"));

    public static Color32 C32(JsonElement e)
    {
        if (e.TryGetProperty("rgba", out var packed))
        {
            var v = packed.GetUInt32();
            return new Color32((byte)(v & 0xFF), (byte)((v >> 8) & 0xFF), (byte)((v >> 16) & 0xFF), (byte)(v >> 24));
        }
        return new Color32((byte)F(e, "r"), (byte)F(e, "g"), (byte)F(e, "b"), (byte)F(e, "a"));
    }

    // Serialized curves use Unity's internal wrap modes: 0 ping-pong,
    // 1 repeat, 2 clamp.
    static WrapMode CurveWrap(JsonElement e, string name) =>
        (e.TryGetProperty(name, out var v) ? v.GetInt32() : 2) switch { 0 => WrapMode.PingPong, 1 => WrapMode.Loop, _ => WrapMode.ClampForever };

    public static AnimationCurve Curve(JsonElement e)
    {
        var keys = new List<Keyframe>();
        if (e.TryGetProperty("m_Curve", out var curve))
            foreach (var k in curve.EnumerateArray())
                keys.Add(new Keyframe(F(k, "time"), F(k, "value"), F(k, "inSlope"), F(k, "outSlope")));
        return new AnimationCurve(keys.ToArray()) { preWrapMode = CurveWrap(e, "m_PreInfinity"), postWrapMode = CurveWrap(e, "m_PostInfinity") };
    }

    public static Gradient GradientOf(JsonElement e)
    {
        var colors = new List<GradientColorKey>();
        var alphas = new List<GradientAlphaKey>();
        var colorCount = e.TryGetProperty("m_NumColorKeys", out var nc) ? nc.GetInt32() : 2;
        var alphaCount = e.TryGetProperty("m_NumAlphaKeys", out var na) ? na.GetInt32() : 2;
        for (var i = 0; i < 8; i++)
        {
            if (!e.TryGetProperty("key" + i, out var key)) continue;
            var c = C(key);
            if (i < colorCount) colors.Add(new GradientColorKey(new Color(c.r, c.g, c.b, 1f), F(e, "ctime" + i) / 65535f));
            if (i < alphaCount) alphas.Add(new GradientAlphaKey(c.a, F(e, "atime" + i) / 65535f));
        }
        var g = new Gradient();
        g.SetKeys(colors.ToArray(), alphas.ToArray());
        if (e.TryGetProperty("m_Mode", out var mode)) g.mode = (GradientMode)mode.GetInt32();
        return g;
    }

    public object Convert(JsonElement e, Type type, object current, LoadContext context)
    {
        if (type == typeof(string)) return e.ValueKind == JsonValueKind.String ? e.GetString() : "";
        if (type == typeof(bool)) return Bool(e);
        if (type == typeof(float)) return Float(e);
        if (type == typeof(double)) return (double)Float(e);
        if (type.IsEnum) return Enum.ToObject(type, e.ValueKind == JsonValueKind.Number ? e.GetInt64() : 0L);
        if (type.IsPrimitive)
        {
            if (e.ValueKind == JsonValueKind.True || e.ValueKind == JsonValueKind.False) return System.Convert.ChangeType(Bool(e) ? 1 : 0, type);
            if (type == typeof(char)) return (char)e.GetInt32();
            if (type == typeof(ulong)) return e.GetUInt64();
            if (type == typeof(long)) return e.GetInt64();
            if (type == typeof(uint)) return e.GetUInt32();
            return System.Convert.ChangeType(e.GetInt64(), type, CultureInfo.InvariantCulture);
        }
        if (type == typeof(Vector2)) return V2(e);
        if (type == typeof(Vector3)) return V3(e);
        if (type == typeof(Vector4)) return V4(e);
        if (type == typeof(Quaternion)) return Q(e);
        if (type == typeof(Color)) return C(e);
        if (type == typeof(Color32)) return C32(e);
        if (type == typeof(Rect)) return R(e);
        if (type == typeof(Vector2Int)) return new Vector2Int(e.GetProperty("m_X").GetInt32(), e.GetProperty("m_Y").GetInt32());
        if (type == typeof(Vector3Int)) return new Vector3Int(e.GetProperty("m_X").GetInt32(), e.GetProperty("m_Y").GetInt32(), e.GetProperty("m_Z").GetInt32());
        if (type == typeof(Bounds)) return new Bounds(V3(e.GetProperty("m_Center")), V3(e.GetProperty("m_Extent")) * 2f);
        if (type == typeof(LayerMask)) return (LayerMask)(int)e.GetProperty("m_Bits").GetUInt32();
        if (type == typeof(AnimationCurve)) return Curve(e);
        if (type == typeof(Gradient)) return GradientOf(e);
        if (type == typeof(Matrix4x4))
        {
            var m = new Matrix4x4();
            for (var r = 0; r < 4; r++)
            for (var c = 0; c < 4; c++)
                m[r, c] = F(e, $"e{r}{c}");
            return m;
        }
        if (typeof(UnityEngine.Object).IsAssignableFrom(type))
        {
            var resolved = loader.Resolve(context, e);
            return resolved != null && type.IsInstanceOfType(resolved) ? resolved : null;
        }
        if (type.IsArray)
        {
            var element = type.GetElementType();
            if (element == typeof(byte) && e.ValueKind == JsonValueKind.Object) return Bytes(e);
            if (e.ValueKind != JsonValueKind.Array) return Array.CreateInstance(element, 0);
            var array = Array.CreateInstance(element, e.GetArrayLength());
            var i = 0;
            foreach (var item in e.EnumerateArray()) array.SetValue(Convert(item, element, null, context), i++);
            return array;
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
        {
            var element = type.GetGenericArguments()[0];
            var list = (IList)Activator.CreateInstance(type);
            if (e.ValueKind == JsonValueKind.Array)
                foreach (var item in e.EnumerateArray()) list.Add(Convert(item, element, null, context));
            else if (element == typeof(byte) && e.ValueKind == JsonValueKind.Object)
                foreach (var b in Bytes(e)) list.Add(b);
            return list;
        }
        // Inline serializable class or struct.
        var instance = current ?? Activator.CreateInstance(type, true);
        Fill(instance, e, context);
        return instance;
    }

    static byte[] Bytes(JsonElement e) =>
        e.TryGetProperty("$bytes", out var hex) ? System.Convert.FromHexString(hex.GetString()) : Array.Empty<byte>();
}
