// TreeReader follows read_value in UnityPy. Copyright (c) 2019-2026 K0lb3 (MIT; its text is in csgame/Licenses/THIRD-PARTY-NOTICES.txt).
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace KatamariReroll.Import;

/// One type-tree node: a field's type, name and alignment, with children.
public sealed class TypeNode
{
    public string Type;
    public string Name;
    public int ByteSize;
    public bool Aligned;
    public readonly List<TypeNode> Children = new();

    public const int AlignBytes = 0x4000;

    /// Builds a tree from Unity's flat (level, type, name, size, flags) list.
    public static TypeNode FromFlat(IReadOnlyList<(int level, string type, string name, int size, int flags)> flat)
    {
        TypeNode root = null;
        var stack = new List<TypeNode>();
        foreach (var (level, type, name, size, flags) in flat)
        {
            var node = new TypeNode { Type = type, Name = name, ByteSize = size, Aligned = (flags & AlignBytes) != 0 };
            if (level == 0) { root = node; stack.Clear(); stack.Add(node); continue; }
            while (stack.Count > level) stack.RemoveAt(stack.Count - 1);
            stack[level - 1].Children.Add(node);
            stack.Add(node);
        }
        return root;
    }

    public TypeNode Child(string name)
    {
        foreach (var c in Children) if (c.Name == name) return c;
        return null;
    }
}

/// A read value. Dictionaries keep field order; byte arrays stay raw for
/// side-file writers and are written to JSON the way the Python dump did.
public sealed class TreeDict : List<KeyValuePair<string, object>>
{
    public object this[string key]
    {
        get { foreach (var kv in this) if (kv.Key == key) return kv.Value; return null; }
    }
    public bool Remove(string key)
    {
        for (int i = 0; i < Count; i++) if (this[i].Key == key) { RemoveAt(i); return true; }
        return false;
    }
    public long Long(string key) => Convert.ToInt64(this[key]);
    public int Int(string key) => Convert.ToInt32(this[key]);
    public TreeDict Dict(string key) => this[key] as TreeDict;
    public List<object> List(string key) => this[key] as List<object>;
    public string Str(string key) => this[key]?.ToString();
}

/// TypelessData payload (Python bytes).
public sealed class Typeless { public byte[] Bytes; }

/// A vector of UInt8 or SInt8 kept raw (Python wrote it as a list of ints).
public sealed class ByteList { public byte[] Bytes; public bool Signed; }

/// Reads object bytes through a type tree, following UnityPy's read_value
/// (as_dict) so the JSON has the layout UnityPy gives.
public ref struct TreeReader
{
    readonly ReadOnlySpan<byte> data;
    public int Position;

    public TreeReader(ReadOnlySpan<byte> data) { this.data = data; Position = 0; }

    public int Length => data.Length;

    void Align() => Position = (Position + 3) & ~3;

    int ReadInt32() { var v = BitConverter.ToInt32(data.Slice(Position, 4)); Position += 4; return v; }

    public object Read(TypeNode node)
    {
        bool align = node.Aligned;
        object value;
        switch (node.Type)
        {
            case "SInt8": value = (long)(sbyte)data[Position]; Position += 1; break;
            case "UInt8": case "char": value = (long)data[Position]; Position += 1; break;
            case "short": case "SInt16": value = (long)BitConverter.ToInt16(data.Slice(Position, 2)); Position += 2; break;
            case "unsigned short": case "UInt16": value = (long)BitConverter.ToUInt16(data.Slice(Position, 2)); Position += 2; break;
            case "int": case "SInt32": value = (long)ReadInt32(); break;
            case "unsigned int": case "UInt32": case "Type*": value = (long)BitConverter.ToUInt32(data.Slice(Position, 4)); Position += 4; break;
            case "long long": case "SInt64": value = BitConverter.ToInt64(data.Slice(Position, 8)); Position += 8; break;
            case "unsigned long long": case "UInt64": case "FileSize": value = BitConverter.ToUInt64(data.Slice(Position, 8)); Position += 8; break;
            case "float": value = BitConverter.ToSingle(data.Slice(Position, 4)); Position += 4; break;
            case "double": value = BitConverter.ToDouble(data.Slice(Position, 8)); Position += 8; break;
            case "bool": value = data[Position] != 0; Position += 1; break;
            case "string":
            {
                int length = ReadInt32();
                if (length > 0 && length <= data.Length - Position)
                {
                    value = new RawString(data.Slice(Position, length).ToArray());
                    Position += length;
                    Align();
                }
                else value = new RawString(Array.Empty<byte>());
                break;
            }
            case "TypelessData":
            {
                int length = ReadInt32();
                value = new Typeless { Bytes = data.Slice(Position, length).ToArray() };
                Position += length;
                break;
            }
            case "pair":
                value = new List<object> { Read(node.Children[0]), Read(node.Children[1]) };
                break;
            default:
                if (node.Children.Count > 0 && node.Children[0].Type == "Array")
                {
                    var array = node.Children[0];
                    if (array.Aligned) align = true;
                    int size = ReadInt32();
                    if (size < 0) throw new InvalidOperationException("Negative length read from TypeTree");
                    var element = array.Children[1];
                    if (element.Children.Count == 0 && (element.Type is "UInt8" or "char" or "SInt8"))
                    {
                        value = new ByteList { Bytes = data.Slice(Position, size).ToArray(), Signed = element.Type == "SInt8" };
                        Position += size;
                        if (element.Aligned) Align();
                    }
                    else
                    {
                        var list = new List<object>(Math.Min(size, 1 << 16));
                        for (int i = 0; i < size; i++) list.Add(Read(element));
                        value = list;
                    }
                }
                else
                {
                    var dict = new TreeDict();
                    foreach (var child in node.Children) dict.Add(new(child.Name, Read(child)));
                    value = dict;
                }
                break;
        }
        if (align) Align();
        return value;
    }
}

/// A string kept as its UTF-8 bytes, so binary TextAssets survive exactly.
public sealed class RawString
{
    public readonly byte[] Bytes;
    public RawString(byte[] bytes) { Bytes = bytes; }
    public override string ToString() => Encoding.UTF8.GetString(Bytes);
}

/// Writes read values as the Python dump's JSON (json_safe rules).
public static class TreeJson
{
    public static void Write(Utf8JsonWriter w, object value)
    {
        switch (value)
        {
            case null: w.WriteNullValue(); break;
            case TreeDict d:
                w.WriteStartObject();
                foreach (var kv in d) { w.WritePropertyName(kv.Key); Write(w, kv.Value); }
                w.WriteEndObject();
                break;
            case List<object> list:
                w.WriteStartArray();
                foreach (var item in list) Write(w, item);
                w.WriteEndArray();
                break;
            case RawString s: w.WriteStringValue(s.ToString()); break;
            case string s: w.WriteStringValue(s); break;
            case bool b: w.WriteBooleanValue(b); break;
            case long l: w.WriteNumberValue(l); break;
            case int i: w.WriteNumberValue(i); break;
            case ulong u: w.WriteNumberValue(u); break;
            case float f: WriteDouble(w, f); break;
            case double dd: WriteDouble(w, dd); break;
            case Typeless t:
                w.WriteStartObject();
                if (t.Bytes.Length <= 4096) w.WriteString("$bytes", Convert.ToHexString(t.Bytes).ToLowerInvariant());
                else w.WriteNumber("$bytes_omitted", t.Bytes.Length);
                w.WriteEndObject();
                break;
            case ByteList bl:
                w.WriteStartArray();
                foreach (var b in bl.Bytes) w.WriteNumberValue(bl.Signed ? (sbyte)b : b);
                w.WriteEndArray();
                break;
            default: throw new InvalidOperationException("Unknown tree value " + value.GetType());
        }
    }

    static void WriteDouble(Utf8JsonWriter w, double v)
    {
        if (double.IsNaN(v) || double.IsInfinity(v))
        {
            w.WriteStartObject();
            w.WriteString("$float", double.IsNaN(v) ? "nan" : v > 0 ? "inf" : "-inf");
            w.WriteEndObject();
        }
        else w.WriteNumberValue(v);
    }
}
