using System.Numerics;
using System.Runtime.Intrinsics;

namespace AntiWallHack.ThirtyTwo;

/// <summary>What the slow exact method says of a line.</summary>
public enum Exact
{
    /// <summary>The line arrives and passes no face's edge closely.</summary>
    Clear,

    /// <summary>A face stops the line well inside its edges.</summary>
    Blocked,

    /// <summary>The line passes within a hundredth of a unit of an edge or of the arrival limit: either answer is right.</summary>
    Edge,
}

/// <summary>
/// The slow exact method: every triangle of the map, one by one, in double precision, with no tree, no merged faces and
/// no memory. It exists to judge the fast one and shares no code with it.
/// </summary>
public sealed class BruteForce
{
    private const double Slack = 0.01;
    private readonly double[][] t = new double[12][];
    private readonly int count;

    /// <summary>Takes the triangles over.</summary>
    public BruteForce(List<(Vector3 A, Vector3 B, Vector3 C)> triangles)
    {
        count = triangles.Count;
        int room = (count + 3) & ~3;

        for (int i = 0; i < 12; i++)
            t[i] = new double[room];

        for (int i = 0; i < count; i++)
        {
            var (a, b, c) = triangles[i];
            double ux = (double)b.X - a.X, uy = (double)b.Y - a.Y, uz = (double)b.Z - a.Z;
            double vx = (double)c.X - a.X, vy = (double)c.Y - a.Y, vz = (double)c.Z - a.Z;
            double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
            double area = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            double[] values = [a.X, a.Y, a.Z, ux, uy, uz, vx, vy, vz,
                // Slack as a share of the height over each edge: against v's edge, u's edge and the third one.
                Slack * Length(vx, vy, vz) / area, Slack * Length(ux, uy, uz) / area, Slack * Length(vx - ux, vy - uy, vz - uz) / area];

            for (int k = 0; k < 12; k++)
                t[k][i] = area > 1e-9 ? values[k] : 0;
        }
    }

    private static double Length(double x, double y, double z) => Math.Sqrt(x * x + y * y + z * z);

    /// <summary>Judges one line.</summary>
    public Exact Judge(Vector3 from, Vector3 to)
    {
        double dx = (double)to.X - from.X, dy = (double)to.Y - from.Y, dz = (double)to.Z - from.Z;
        double slip = Slack / Length(dx, dy, dz);
        bool edge = false;
        Vector256<double> vdx = Vector256.Create(dx), vdy = Vector256.Create(dy), vdz = Vector256.Create(dz);
        Vector256<double> ox = Vector256.Create((double)from.X), oy = Vector256.Create((double)from.Y), oz = Vector256.Create((double)from.Z);
        Vector256<double> one = Vector256<double>.One, zero = Vector256<double>.Zero, far = Vector256.Create(0.99 + slip), near = Vector256.Create(0.99 - slip), start = Vector256.Create(-slip), begun = Vector256.Create(slip);

        for (int i = 0; i < count; i += 4)
        {
            Vector256<double> L(int k) => Vector256.LoadUnsafe(ref t[k][i]);
            Vector256<double> ux = L(3), uy = L(4), uz = L(5), vx = L(6), vy = L(7), vz = L(8);
            var px = vdy * vz - vdz * vy;
            var py = vdz * vx - vdx * vz;
            var pz = vdx * vy - vdy * vx;
            var det = ux * px + uy * py + uz * pz;
            // From behind or along the face: it does not stop the line.
            var front = Vector256.GreaterThan(det, zero);

            if (front == Vector256<double>.Zero)
                continue;

            Vector256<double> sx = ox - L(0), sy = oy - L(1), sz = oz - L(2);
            var u = (sx * px + sy * py + sz * pz) / det;
            var qx = sy * uz - sz * uy;
            var qy = sz * ux - sx * uz;
            var qz = sx * uy - sy * ux;
            var v = (vdx * qx + vdy * qy + vdz * qz) / det;
            var k0 = (vx * qx + vy * qy + vz * qz) / det;
            Vector256<double> su = L(9), sv = L(10), sw = L(11), w = one - u - v;
            var loose = front & Vector256.GreaterThanOrEqual(u, -su) & Vector256.GreaterThanOrEqual(v, -sv) & Vector256.GreaterThanOrEqual(w, -sw)
                & Vector256.GreaterThan(k0, start) & Vector256.LessThan(k0, far);

            if (loose == Vector256<double>.Zero)
                continue;

            edge = true;
            var tight = loose & Vector256.GreaterThanOrEqual(u, su) & Vector256.GreaterThanOrEqual(v, sv) & Vector256.GreaterThanOrEqual(w, sw)
                & Vector256.GreaterThan(k0, begun) & Vector256.LessThan(k0, near);

            if (tight != Vector256<double>.Zero)
                return Exact.Blocked;
        }

        return edge ? Exact.Edge : Exact.Clear;
    }
}
