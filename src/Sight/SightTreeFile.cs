using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace AntiWallHack.Sight;

/// <summary>Which map file a tree was made from, as the VIS tables note it: its size and its 64-bit FNV-1a hash.</summary>
public readonly record struct SightSource(long Size, ulong Hash)
{
    private const ulong Seed = 14695981039346656037UL;

    /// <summary>Marks a file. Reads all of it.</summary>
    public static SightSource Of(string path, CancellationToken cancellation = default)
    {
        using var file = File.OpenRead(path);
        var buffer = new byte[1 << 16];
        ulong hash = Seed;

        for (int count; (count = file.Read(buffer)) != 0;)
        {
            cancellation.ThrowIfCancellationRequested();
            hash = Add(buffer.AsSpan(0, count), hash);
        }

        return new SightSource(file.Length, hash);
    }

    internal static ulong Add(ReadOnlySpan<byte> bytes, ulong hash = Seed)
    {
        foreach (byte value in bytes)
            hash = unchecked((hash ^ value) * 1099511628211UL);

        return hash;
    }

    // The same step eight bytes at a time: a check against damage, over hundreds of megabytes.
    internal static ulong AddWords(ReadOnlySpan<ulong> words, ulong hash = Seed)
    {
        foreach (ulong value in words)
            hash = unchecked(((hash ^ value) * 1099511628211UL) ^ (hash >> 47));

        return hash;
    }
}

/// <summary>
/// A tree as a file, so that a game server neither parses a map nor builds a tree: it maps the file into memory, and all
/// servers of one machine share the one copy. A file that was made from another version of the map, is damaged, or points
/// anywhere outside itself is refused with an exception, and then nobody is hidden by it.
/// </summary>
/// <remarks>A mapped file must never be written over in place, only replaced by a new one under the same name.</remarks>
public sealed unsafe partial class SightTree
{
    /// <summary>What a tree's file is called: the map's name and this.</summary>
    public const string Extension = ".awsight";

    /// <summary>What stands behind the name of a file that is still being written.</summary>
    public const string Draft = ".part";

    // The last sign counts the versions. A new one is due whenever a tree of the old kind would answer wrongly or could not be
    // read: 2 is the first whose walls are of the collision group Default only, 3 the first whose grown walls take their plane
    // from the three corners that span the most.
    private const ulong Magic = 0x3354484749535741; // "AWSIGHT3"
    private const int HeadBytes = 4096;

    private MemoryMappedFile? mapping;
    private MemoryMappedViewAccessor? view;

    [StructLayout(LayoutKind.Sequential)]
    private struct Head
    {
        public ulong Magic;
        public long SourceSize;
        public ulong SourceHash, Checksum;
        public int Faces, Walls, Nodes, Blocks;
    }

    /// <summary>Writes the tree beside its final place and then moves it there.</summary>
    public void Save(string path, SightSource source)
    {
        string draft = path + Draft;

        using (var file = File.Create(draft))
        {
            var head = new byte[HeadBytes];
            MemoryMarshal.Write(head, new Head
            {
                Magic = Magic, SourceSize = source.Size, SourceHash = source.Hash, Checksum = Checksum(),
                Faces = Faces, Walls = Walls, Nodes = nodeCount, Blocks = blockCount,
            });
            file.Write(head);

            for (long at = 0; at < Bytes; at += 1 << 20)
                file.Write(new ReadOnlySpan<byte>(memory + at, (int)Math.Min(1 << 20, Bytes - at)));

            // On the disk before it has its name: a machine that loses its power keeps no half tree.
            file.Flush(flushToDisk: true);
        }

        File.Move(draft, path, overwrite: true);
    }

    /// <summary>Maps a saved tree, after checking that it belongs to this very map file and is whole.</summary>
    public static SightTree Open(string path, SightSource source, CancellationToken cancellation = default) => new(path, source, cancellation);

    private SightTree(string path, SightSource source, CancellationToken cancellation)
    {
        long length = new FileInfo(path).Length;

        if (length < HeadBytes)
            throw new InvalidDataException("its file is too short");

        try
        {
            mapping = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
            view = mapping.CreateViewAccessor(0, length, MemoryMappedFileAccess.Read);
            byte* start = null;
            view.SafeMemoryMappedViewHandle.AcquirePointer(ref start);
            var head = *(Head*)start;

            if (head.Magic != Magic)
                throw new InvalidDataException("its file is of another kind or version");

            if (head.SourceSize != source.Size || head.SourceHash != source.Hash)
                throw new InvalidDataException("the map has changed since it was made");

            (Faces, Walls, nodeCount, blockCount) = (head.Faces, head.Walls, head.Nodes, head.Blocks);

            if (Faces <= 0 || Walls <= 0 || nodeCount <= 0 || blockCount <= 0 || length != HeadBytes + Bytes)
                throw new InvalidDataException("its file has the wrong length");

            memory = start + HeadBytes;
            nodes = (float*)memory;
            blocks = nodes + (long)nodeCount * NodeFloats;
            wallOf = (int*)(blocks + (long)blockCount * BlockFloats);
            walls = (float*)(wallOf + (long)blockCount * BlockLanes);

            // This also brings every page in before the game thread asks for one.
            if (Checksum(cancellation) != head.Checksum || !Sound())
                throw new InvalidDataException("its file is damaged");
        }
        catch
        {
            memory = null;
            Unmap();
            GC.SuppressFinalize(this);
            throw;
        }
    }

    // Over the four counts and everything after the head.
    private ulong Checksum(CancellationToken cancellation = default)
    {
        ulong hash = SightSource.AddWords([(ulong)Faces, (ulong)Walls, (ulong)nodeCount, (ulong)blockCount]);

        for (long at = 0; at < Bytes; at += 1 << 20)
        {
            cancellation.ThrowIfCancellationRequested();
            hash = SightSource.AddWords(new ReadOnlySpan<ulong>(memory + at, (int)(Math.Min(1 << 20, Bytes - at) / 8)), hash);
        }

        return hash;
    }

    // Whether every link stays inside the tree and leads onwards, so that no walk can leave the memory or go in circles.
    private bool Sound()
    {
        for (int n = 0; n < nodeCount; n++)
        {
            float* node = nodes + (long)n * NodeFloats;

            for (int i = 0; i < 8; i++)
            {
                int link = ((int*)node)[LinkFloats + i];
                bool fits = link == Empty ? node[i] > node[8 + i] : link >= 0 ? link > n && link < nodeCount : ~link < blockCount;

                if (!fits)
                    return false;
            }
        }

        for (long lane = 0; lane < (long)blockCount * BlockLanes; lane++)
            if (wallOf[lane] < -1 || wallOf[lane] >= Walls)
                return false;

        return true;
    }

    private void Unmap()
    {
        if (view != null)
        {
            view.SafeMemoryMappedViewHandle.ReleasePointer();
            view.Dispose();
        }

        mapping?.Dispose();
        (view, mapping) = (null, null);
    }
}
