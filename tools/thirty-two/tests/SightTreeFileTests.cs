using System.Numerics;
using AntiWallHack.Sight;

namespace AntiWallHack.ThirtyTwo.Tests;

public sealed class SightTreeFileTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("awsight").FullName;
    private readonly SightSource source = new(1234, 5678);

    private string Saved(out SightTree tree)
    {
        string path = Path.Combine(folder, "map.awsight");
        tree = new SightTree(World.Clutter(200, 21).Faces);
        tree.Save(path, source);
        return path;
    }

    [Fact]
    public void A_mapped_tree_answers_as_the_built_one_and_two_can_share_a_file()
    {
        string path = Saved(out var built);
        using var one = SightTree.Open(path, source);
        using var two = SightTree.Open(path, source);
        Assert.Equal((built.Faces, built.Walls, built.Bytes), (one.Faces, one.Walls, one.Bytes));
        var random = new Random(2);

        for (int i = 0; i < 10000; i++)
        {
            Vector3 from = new(2000 * random.NextSingle() - 1000, 2000 * random.NextSingle() - 1000, 2000 * random.NextSingle() - 1000), to = new(2000 * random.NextSingle() - 1000, 2000 * random.NextSingle() - 1000, 2000 * random.NextSingle() - 1000);
            int face = built.Blocker(from, to);
            Assert.Equal(face, one.Blocker(from, to));
            Assert.Equal(face, two.Blocker(from, to));

            if (face >= 0)
                Assert.Equal(built.Wall(face), one.Wall(face));
        }

        built.Dispose();
    }

    [Fact]
    public void A_file_of_another_version_of_the_map_is_refused()
    {
        string path = Saved(out var built);
        built.Dispose();
        Assert.Contains("changed", Assert.Throws<InvalidDataException>(() => SightTree.Open(path, source with { Hash = 1 })).Message);
        Assert.Throws<InvalidDataException>(() => SightTree.Open(path, source with { Size = 1 }));
    }

    [Fact]
    public void A_damaged_or_cut_file_is_refused_wherever_the_damage_is()
    {
        string path = Saved(out var built);
        built.Dispose();
        byte[] whole = File.ReadAllBytes(path);
        var random = new Random(9);

        for (int i = 0; i < 300; i++)
        {
            byte[] bad = [.. whole];
            // The rest of the first page holds nothing and is not looked at.
            int at = i < 48 ? i : 4096 + random.Next(whole.Length - 4096);
            bad[at] ^= (byte)(1 << random.Next(8));
            string other = Path.Combine(folder, $"bad{i}");
            File.WriteAllBytes(other, bad);
            Assert.Throws<InvalidDataException>(() => SightTree.Open(other, source));
        }

        File.WriteAllBytes(path + "cut", whole[..^4096]);
        Assert.Throws<InvalidDataException>(() => SightTree.Open(path + "cut", source));
        File.WriteAllBytes(path + "nothing", []);
        Assert.Throws<InvalidDataException>(() => SightTree.Open(path + "nothing", source));
    }

    [Fact]
    public void The_mark_of_a_file_follows_its_contents()
    {
        string path = Path.Combine(folder, "a.vpk");
        File.WriteAllText(path, "one");
        var mark = SightSource.Of(path);
        File.WriteAllText(path, "two");
        Assert.NotEqual(mark, SightSource.Of(path));
        Assert.Equal(3, mark.Size);
    }

    public void Dispose() => Directory.Delete(folder, true);
}
