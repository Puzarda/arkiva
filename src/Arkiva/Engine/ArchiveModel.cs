using SevenZip;

namespace Arkiva.Engine;

public sealed class ArchiveEntry
{
    public int Index { get; init; }
    public string Path { get; init; } = "";
    public bool IsDir { get; init; }
    public ulong Size { get; init; }
    public DateTime Modified { get; init; }
    public uint Crc { get; init; }
    public string Method { get; init; } = "";
    public bool Encrypted { get; init; }
    public uint Attributes { get; init; }
}

/// <summary>A folder or file in the virtual tree of an archive.</summary>
public sealed class ArchiveNode
{
    public string Name { get; init; } = "";
    public string FullPath { get; init; } = "";
    public bool IsDir { get; set; }
    public ArchiveEntry? Entry { get; set; }
    public ArchiveNode? Parent { get; init; }
    public Dictionary<string, ArchiveNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);
    public ulong TotalSize { get; set; }
    public int FileCount { get; set; }
    public DateTime Modified { get; set; }

    /// <summary>All entry indexes in this node (and below, for folders).</summary>
    public IEnumerable<int> AllIndexes()
    {
        if (Entry != null) yield return Entry.Index;
        foreach (var c in Children.Values)
            foreach (var i in c.AllIndexes()) yield return i;
    }

    public IEnumerable<ArchiveNode> Descendants()
    {
        foreach (var c in Children.Values)
        {
            yield return c;
            foreach (var d in c.Descendants()) yield return d;
        }
    }
}

public sealed class ArchiveModel
{
    public string FilePath { get; init; } = "";
    public InArchiveFormat Format { get; init; }
    public string? Password { get; set; }
    public bool IsSolid { get; init; }
    public long PackedSize { get; init; }
    public IReadOnlyList<ArchiveEntry> Entries { get; init; } = Array.Empty<ArchiveEntry>();
    public ArchiveNode Root { get; } = new() { Name = "", FullPath = "", IsDir = true };
    public bool HasEncrypted => Entries.Any(e => e.Encrypted);
    public ulong UnpackedSize => (ulong)Entries.Where(e => !e.IsDir).Sum(e => (decimal)e.Size);

    /// <summary>The archive file that was opened by the user, when this is a nested archive extracted to temp.</summary>
    public ArchiveModel? ParentArchive { get; set; }
    public string? NestedName { get; set; }

    public string DisplayPath => ParentArchive == null ? FilePath : ParentArchive.DisplayPath + "\\" + NestedName;

    /// <summary>Formats 7-Zip can update in place.</summary>
    public bool CanModify => ParentArchive == null &&
        Format is InArchiveFormat.SevenZip or InArchiveFormat.Zip or InArchiveFormat.Tar or InArchiveFormat.Wim;

    public OutArchiveFormat? OutFormat => Format switch
    {
        InArchiveFormat.SevenZip => OutArchiveFormat.SevenZip,
        InArchiveFormat.Zip => OutArchiveFormat.Zip,
        InArchiveFormat.Tar => OutArchiveFormat.Tar,
        InArchiveFormat.Wim => OutArchiveFormat.Wim,
        _ => null,
    };

    internal void BuildTree()
    {
        foreach (var e in Entries)
        {
            var parts = e.Path.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            var node = Root;
            for (int i = 0; i < parts.Length; i++)
            {
                bool last = i == parts.Length - 1;
                if (!node.Children.TryGetValue(parts[i], out var child))
                {
                    child = new ArchiveNode
                    {
                        Name = parts[i],
                        FullPath = node.FullPath.Length == 0 ? parts[i] : node.FullPath + "\\" + parts[i],
                        IsDir = !last || e.IsDir,
                        Parent = node,
                    };
                    node.Children[parts[i]] = child;
                }
                if (last)
                {
                    child.Entry = e;
                    child.IsDir = e.IsDir || child.Children.Count > 0;
                    child.Modified = e.Modified;
                }
                else child.IsDir = true;
                node = child;
            }
        }
        Aggregate(Root);
    }

    static void Aggregate(ArchiveNode n)
    {
        if (!n.IsDir)
        {
            n.TotalSize = n.Entry?.Size ?? 0;
            n.FileCount = 1;
            return;
        }
        ulong size = 0; int count = 0; DateTime newest = n.Modified;
        foreach (var c in n.Children.Values)
        {
            Aggregate(c);
            size += c.TotalSize; count += c.FileCount;
            if (c.Modified > newest) newest = c.Modified;
        }
        n.TotalSize = size; n.FileCount = count;
        if (n.Modified == default) n.Modified = newest;
    }

    public ArchiveNode? Find(string folderPath)
    {
        if (string.IsNullOrEmpty(folderPath)) return Root;
        var node = Root;
        foreach (var p in folderPath.Split('\\', StringSplitOptions.RemoveEmptyEntries))
            if (!node.Children.TryGetValue(p, out node!)) return null;
        return node;
    }
}
