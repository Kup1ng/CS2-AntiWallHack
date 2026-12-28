using System.Numerics;
using AntiWallHack.Baking;
using AntiWallHack.Sight;
using ByDexter.Shared.Source2;
using FPS.Visibility;

namespace AntiWallHack.ThirtyTwo;

/// <summary>A map as the tools need it, read from the game's own map archive with VisBaker's readers.</summary>
public sealed class MapSource
{
    /// <summary>The map's name.</summary>
    public required string Name { get; init; }

    /// <summary>The faces that stop a line of sight, as the plugin would build its tree from them.</summary>
    public required FaceList Sight { get; init; }

    /// <summary>The same geometry as plain triangles, for the slow exact method, which shares no code with the tree.</summary>
    public required List<(Vector3 A, Vector3 B, Vector3 C)> Triangles { get; init; }

    /// <summary>The walkable polygons of the navigation mesh.</summary>
    public required List<Vector3[]> Nav { get; init; }

    /// <summary>
    /// Reads <c>maps/&lt;name&gt;.vpk</c> under the game's csgo directory. Solids that are narrower than
    /// <paramref name="least"/> units in two directions (bottles, pipes, stones) are left out.
    /// </summary>
    public static MapSource Load(string game, string name, float least = 0)
    {
        string archive = Path.Combine(game, "maps", name + ".vpk");
        byte[] physics = MapPhysics.Read(archive, name) ?? throw new InvalidDataException("No world_physics in " + archive);
        var nav = NavMesh.Polygons(MapPhysics.ReadNav(archive, name)) ?? throw new InvalidDataException("No navigation mesh in " + archive);
        var sight = new FaceList();
        var triangles = new List<(Vector3, Vector3, Vector3)>();
        MapWalls.Read(physics, sight, triangles, least);
        return new MapSource { Name = name, Sight = sight, Triangles = triangles, Nav = nav };
    }
}
