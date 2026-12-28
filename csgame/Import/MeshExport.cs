// The reading of a mesh follows MeshHandler in UnityPy. Copyright (c) 2019-2026 K0lb3 (MIT; its text is in csgame/Licenses/THIRD-PARTY-NOTICES.txt).
using System;
using System.Collections.Generic;
using System.IO;

namespace KatamariReroll.Import;

/// Writes a Mesh's vertex streams and triangles as one side file, in the
/// layout UnitySideReader reads (UnityPy's MeshHandler for Unity
/// 2018: channels unpacked raw by format, then packed as float32/int32).
static class MeshExport
{
    sealed class Channel { public int Stream, Offset, Format, Dimension; }

    // VertexFormat2017 component size and kind: f float, h half, B/b byte, H/h16 short, I/i int.
    static (int size, char kind) Format(int format) => format switch
    {
        0 => (4, 'f'), 1 => (2, 'e'), 2 => (1, 'B'), 3 => (1, 'B'), 4 => (1, 'b'),
        5 => (2, 'H'), 6 => (2, 'h'), 7 => (1, 'B'), 8 => (1, 'b'), 9 => (2, 'H'), 10 => (2, 'h'),
        11 => (4, 'I'), 12 => (4, 'i'),
        _ => throw new InvalidDataException("Unknown vertex format " + format),
    };

    static double Component(byte[] data, int offset, char kind) => kind switch
    {
        'f' => BitConverter.ToSingle(data, offset),
        'e' => (double)BitConverter.ToHalf(data, offset),
        'B' => data[offset],
        'b' => (sbyte)data[offset],
        'H' => BitConverter.ToUInt16(data, offset),
        'h' => BitConverter.ToInt16(data, offset),
        'I' => BitConverter.ToUInt32(data, offset),
        'i' => BitConverter.ToInt32(data, offset),
        _ => 0,
    };

    public static TreeDict Write(TreeDict mesh, byte[] streamedVertexData, string sidePath)
    {
        var meta = Build(mesh, streamedVertexData, out var bytes);
        File.WriteAllBytes(sidePath, bytes);
        meta.Insert(0, new("data", Path.GetFileName(sidePath)));
        return meta;
    }

    /// The side payload (`bytes`) and its metadata, without the "data" entry
    /// that names a written file (the caller adds it, or a "ref" when the
    /// payload is read from REROLL's files at runtime).
    public static TreeDict Build(TreeDict mesh, byte[] streamedVertexData, out byte[] bytes)
    {
        var vertexData = mesh.Dict("m_VertexData");
        var channels = new List<Channel>();
        foreach (TreeDict c in vertexData.List("m_Channels"))
            channels.Add(new Channel { Stream = c.Int("stream"), Offset = c.Int("offset"), Format = c.Int("format"), Dimension = c.Int("dimension") });
        int vertexCount = vertexData.Int("m_VertexCount");
        byte[] data = streamedVertexData ?? (vertexData["m_DataSize"] as Typeless)?.Bytes ?? Array.Empty<byte>();

        // Streams follow one another, each 16-byte aligned (MeshHandler.get_streams).
        int streamCount = 0;
        foreach (var c in channels) streamCount = Math.Max(streamCount, c.Stream + 1);
        var streamOffset = new int[streamCount];
        var streamStride = new int[streamCount];
        int running = 0;
        for (int s = 0; s < streamCount; s++)
        {
            int stride = 0;
            foreach (var c in channels)
                if (c.Stream == s && c.Dimension > 0) stride += (c.Dimension & 0xF) * Format(c.Format).size;
            streamOffset[s] = running;
            streamStride[s] = stride;
            running += vertexCount * stride;
            running = (running + 15) & ~15;
        }

        // Skin influences come first (copy_from_mesh); vertex channels replace them.
        var rows = new Dictionary<int, double[][]>();
        if (mesh["m_Skin"] is List<object> skin && skin.Count > 0)
        {
            var weights = new double[skin.Count][];
            var joints = new double[skin.Count][];
            for (int i = 0; i < skin.Count; i++)
            {
                var b = (TreeDict)skin[i];
                weights[i] = new[] { D(b["weight[0]"]), D(b["weight[1]"]), D(b["weight[2]"]), D(b["weight[3]"]) };
                joints[i] = new[] { D(b["boneIndex[0]"]), D(b["boneIndex[1]"]), D(b["boneIndex[2]"]), D(b["boneIndex[3]"]) };
            }
            rows[12] = weights;
            rows[13] = joints;
        }
        if (vertexCount > 0 && data.Length > 0)
        {
            for (int chn = 0; chn < channels.Count; chn++)
            {
                var c = channels[chn];
                if (c.Dimension == 0) continue;
                var (size, kind) = Format(c.Format);
                int dimension = c.Dimension & 0xF;
                var list = new double[vertexCount][];
                int at = streamOffset[c.Stream] + c.Offset;
                for (int v = 0; v < vertexCount; v++, at += streamStride[c.Stream])
                {
                    var row = new double[dimension];
                    for (int k = 0; k < dimension; k++) row[k] = Component(data, at + k * size, kind);
                    list[v] = row;
                }
                rows[chn] = list;
            }
        }

        var chunks = new MemoryStream();
        var writer = new BinaryWriter(chunks);
        var streams = new TreeDict();
        void Add(string name, int channel, int width, char type = 'f')
        {
            if (!rows.TryGetValue(channel, out var r) || r.Length == 0) return;
            long offset = chunks.Length;
            foreach (var row in r)
                for (int k = 0; k < Math.Min(width, row.Length); k++)
                {
                    if (type == 'i') writer.Write(checked((int)row[k]));
                    else writer.Write((float)row[k]);
                }
            streams.Add(new(name, new TreeDict { new("offset", offset), new("count", (long)r.Length), new("width", (long)width), new("type", type.ToString()) }));
        }
        Add("position", 0, 3);
        Add("normal", 1, 3);
        Add("tangent", 2, 4);
        Add("color", 3, 4);
        Add("uv0", 4, 2);
        Add("uv1", 5, 2);
        if (rows.TryGetValue(12, out var w) && w.Length > 0 && rows.TryGetValue(13, out var j) && j.Length > 0)
        {
            Add("weights", 12, 4);
            Add("joints", 13, 4, 'i');
        }

        // Index buffer and submeshes (MeshHandler.get_triangles).
        bool use16 = mesh.Int("m_IndexFormat") == 0;
        var indexBytes = (mesh["m_IndexBuffer"] as ByteList)?.Bytes ?? Array.Empty<byte>();
        int indexSize = use16 ? 2 : 4;
        int indexCountTotal = indexBytes.Length / indexSize;
        uint Index(int i) => use16 ? BitConverter.ToUInt16(indexBytes, i * 2) : BitConverter.ToUInt32(indexBytes, i * 4);
        var submeshes = new List<object>();
        foreach (TreeDict sub in mesh.List("m_SubMeshes"))
        {
            var tris = new List<uint>();
            if (indexCountTotal > 0)
            {
                int first = (int)(sub.Long("firstByte") / 2);
                if (!use16) first /= 2;
                int count = sub.Int("indexCount");
                int topology = sub.Int("topology");
                if (topology == 0)
                {
                    for (int i = first; i < first + count; i += 3)
                        for (int k = i; k < Math.Min(i + 3, indexCountTotal); k++) tris.Add(Index(k));
                }
                else if (topology == 1)
                {
                    for (int i = first; i < first + count - 2; i++)
                    {
                        uint a = Index(i), b = Index(i + 1), c = Index(i + 2);
                        if (a == b || a == c || b == c) continue;
                        if (((i - first) & 1) != 0) { tris.Add(b); tris.Add(a); tris.Add(c); }
                        else { tris.Add(a); tris.Add(b); tris.Add(c); }
                    }
                }
                else if (topology == 2)
                {
                    for (int i = first; i < first + count; i += 4)
                    {
                        uint a = Index(i), b = Index(i + 1), c = Index(i + 2), d = Index(i + 3);
                        tris.Add(a); tris.Add(b); tris.Add(c); tris.Add(a); tris.Add(c); tris.Add(d);
                    }
                }
                else throw new InvalidDataException("Failed getting triangles. Submesh topology is lines or points.");
            }
            else if (sub.Int("indexCount") != 0)
                throw new InvalidDataException("Failed getting triangles. The submeshes have indices, but the mesh has none.");
            submeshes.Add(new TreeDict { new("offset", chunks.Length), new("count", (long)tris.Count) });
            foreach (var t in tris) writer.Write(t);
        }
        writer.Flush();
        bytes = chunks.ToArray();

        var bindposes = new List<object>();
        if (mesh["m_BindPose"] is List<object> poses)
            foreach (TreeDict m in poses)
            {
                var flat = new List<object>(16);
                for (int c = 0; c < 4; c++)
                    for (int r = 0; r < 4; r++) flat.Add(m[$"e{r}{c}"]);
                bindposes.Add(flat);
            }
        var hashes = mesh["m_BoneNameHashes"] is List<object> h ? h : new List<object>();
        return new TreeDict
        {
            new("streams", streams), new("submeshes", submeshes),
            new("bindposes", bindposes), new("boneNameHashes", hashes),
            new("rootBoneNameHash", mesh["m_RootBoneNameHash"] ?? 0L),
        };
    }

    static double D(object v) => v switch { float f => f, double d => d, long l => l, _ => Convert.ToDouble(v) };
}
