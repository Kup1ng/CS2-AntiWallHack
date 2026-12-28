using System.Diagnostics;
using System.Runtime;
using AntiWallHack.Sight;
using ByDexter.Shared.Source2;

namespace AntiWallHack.Baking;

/// <summary>
/// One run of the tool: every map of the game's folder whose tree is missing or was made from another version of the map
/// gets a new one, the smallest map first. One line for each map, and one with the counts at the end. A map that fails
/// stops no other, and a tree appears under its name only when it is whole.
/// </summary>
public sealed class BakeRun(string game, string output, TextWriter say)
{
    private int baked, kept, skipped, failed;

    /// <summary>Bakes the named maps, or with null all that people play on. Always 0: it came to its end.</summary>
    public int Run(IReadOnlyCollection<string>? names)
    {
        foreach (string draft in Directory.GetFiles(output, "*" + SightTree.Draft))
            File.Delete(draft);

        var missing = names?.ToHashSet(StringComparer.Ordinal) ?? [];

        foreach (var file in new DirectoryInfo(Path.Combine(game, "maps")).GetFiles("*.vpk").OrderBy(f => f.Length).ThenBy(f => f.Name, StringComparer.Ordinal))
        {
            string name = Path.GetFileNameWithoutExtension(file.Name);

            missing.Remove(name);

            if (names?.Contains(name) ?? true)
                Bake(name, file, names != null);
        }

        foreach (string name in missing)
            Tell(name, "failed there is no such map", ref failed);

        say.WriteLine($"done {baked} {kept} {skipped} {failed}");
        return 0;
    }

    private void Bake(string name, FileInfo file, bool asked)
    {
        try
        {
            if (!asked && Rules.NotPlayed(name) is { } reason)
            {
                Tell(name, "skipped " + reason, ref skipped);
                return;
            }

            long start = Stopwatch.GetTimestamp();
            string path = Path.Combine(output, name + SightTree.Extension);
            // Opening an archive with VisBaker's reader marks its file as the VIS tables and the trees note it.
            new VpkArchive(file.FullName).Dispose();
            var (size, hash) = VpkArchive.Fingerprints[Path.GetFullPath(file.FullName)];
            var source = new SightSource(size, hash);

            if (File.Exists(path) && Fits(path, source))
            {
                Tell(name, "kept", ref kept);
                return;
            }

            if (Read(name, file.FullName) is not { } faces)
            {
                Tell(name, "skipped no collision", ref skipped);
                return;
            }

            using (var tree = new SightTree(faces))
            {
                if (new FileInfo(file.FullName) is var now && (now.Length != size || now.LastWriteTimeUtc != file.LastWriteTimeUtc))
                    throw new IOException("the map file changed meanwhile");

                tree.Save(path, source);
            }

            Tell(name, $"ok {new FileInfo(path).Length} {Stopwatch.GetElapsedTime(start).TotalSeconds:F1}", ref baked);
        }
        catch (Exception error)
        {
            Tell(name, "failed " + error.Message.ReplaceLineEndings(" "), ref failed);
        }
        finally
        {
            // A map leaves up to two gigabytes behind; the next one needs the room.
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }
    }

    private void Tell(string name, string what, ref int count)
    {
        count++;
        say.WriteLine($"map {name} {what}");
        say.Flush();
    }

    private static bool Fits(string path, SightSource source)
    {
        try
        {
            SightTree.Open(path, source).Dispose();
            return true;
        }
        catch (Exception)
        {
            // Of an older version of the map or of this tool, or damaged: it is made again.
            return false;
        }
    }

    // In a method of its own, so that nothing of the map file is held while the tree is built.
    private static FaceList? Read(string name, string archive)
    {
        if (MapPhysics.Read(archive, name) is not { } physics)
            return null;

        var faces = new FaceList();
        MapWalls.Read(physics, faces);
        return faces.Faces.Count == 0 ? null : faces;
    }
}
