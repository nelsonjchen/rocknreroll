using System;
using System.Collections.Generic;
using System.IO;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace KatamariReroll.Import;

/// One opened REROLL data file (a serialized file, or every serialized file
/// in a bundle) for reading objects by path id with the importer's type trees.
public sealed class UnityFile : IDisposable
{
    readonly AssetsManager manager = new();
    readonly ClassLayouts classes;
    readonly List<AssetsFileInstance> files = new();
    readonly BundleFileInstance bundle;
    readonly string directory;

    public readonly string Path;

    public UnityFile(string path, ClassLayouts classes)
    {
        Path = path;
        this.classes = classes;
        directory = System.IO.Path.GetDirectoryName(path);
        var head = new byte[8];
        using (var probe = File.OpenRead(path)) probe.ReadExactly(head);
        if (System.Text.Encoding.ASCII.GetString(head, 0, 7) == "UnityFS")
        {
            bundle = manager.LoadBundleFile(path, true);
            for (int i = 0; i < bundle.file.BlockAndDirInfo.DirectoryInfos.Count; i++)
                if (bundle.file.IsAssetsFile(i)) files.Add(manager.LoadAssetsFileFromBundle(bundle, i, false));
        }
        else files.Add(manager.LoadAssetsFile(path, false));
    }

    public IEnumerable<(AssetsFileInstance file, AssetFileInfo info)> Objects()
    {
        foreach (var f in files)
            foreach (var info in f.file.AssetInfos) yield return (f, info);
    }

    public (AssetsFileInstance file, AssetFileInfo info) Find(long pathId)
    {
        foreach (var f in files)
            if (f.file.GetAssetInfo(pathId) is { } info) return (f, info);
        throw new KeyNotFoundException($"{System.IO.Path.GetFileName(Path)}:{pathId}");
    }

    public string External(int fileId) => files[0].file.Metadata.Externals[fileId - 1].PathName;

    public byte[] Raw(AssetsFileInstance file, AssetFileInfo info)
    {
        var reader = file.file.Reader;
        lock (reader)
        {
            reader.Position = info.GetAbsoluteByteOffset(file.file);
            return reader.ReadBytes((int)info.ByteSize);
        }
    }

    /// Reads an object with its file's tree, or the engine class layout
    /// (MonoBehaviours: only the common base fields).
    public TreeDict Read(AssetsFileInstance file, AssetFileInfo info)
    {
        TypeNode tree = null;
        if (file.file.Metadata.TypeTreeEnabled)
        {
            var type = file.file.Metadata.TypeTreeTypes[info.TypeIdOrIndex];
            if (type.Nodes is { Count: > 0 })
            {
                var flat = new List<(int, string, string, int, int)>();
                foreach (var n in type.Nodes)
                    flat.Add((n.Level, n.GetTypeString(type.StringBufferBytes, TypeTreeType.COMMON_STRING_TABLE), n.GetNameString(type.StringBufferBytes, TypeTreeType.COMMON_STRING_TABLE), n.ByteSize, (int)n.MetaFlags));
                tree = TypeNode.FromFlat(flat);
            }
        }
        tree ??= classes.Get(info.TypeId) ?? throw new InvalidDataException("No layout for class " + info.TypeId);
        return (TreeDict)new TreeReader(Raw(file, info)).Read(tree);
    }

    public TreeDict Read(long pathId) { var (f, i) = Find(pathId); return Read(f, i); }

    /// Bytes of a resource stream (a .resS/.resource file beside the data, or inside the bundle).
    public byte[] Resource(string source, long offset, long size)
    {
        var name = source[(source.LastIndexOf('/') + 1)..];
        if (bundle != null)
        {
            int index = bundle.file.GetFileIndex(name);
            if (index < 0) throw new FileNotFoundException(source);
            bundle.file.GetFileRange(index, out long start, out _);
            var reader = bundle.file.DataReader;
            lock (reader) { reader.Position = start + offset; return reader.ReadBytes((int)size); }
        }
        using var stream = File.OpenRead(ResourceFile(source));
        stream.Position = offset;
        var bytes = new byte[size];
        stream.ReadExactly(bytes);
        return bytes;
    }

    /// The file on disk that Resource reads from.
    public string ResourceFile(string source) => bundle != null ? Path : System.IO.Path.Combine(directory, source[(source.LastIndexOf('/') + 1)..]);

    public void Dispose()
    {
        manager.UnloadAllAssetsFiles(true);
        manager.UnloadAllBundleFiles();
    }
}
