namespace EtHeadTrack.Tracking;

internal readonly record struct QuaternionD(double W, double X, double Y, double Z)
{
    public QuaternionD Normalized()
    {
        var length = Math.Sqrt(W * W + X * X + Y * Y + Z * Z);
        return length < 1e-10
            ? new QuaternionD(1, 0, 0, 0)
            : new QuaternionD(W / length, X / length, Y / length, Z / length);
    }

    public QuaternionD Conjugate() => new(W, -X, -Y, -Z);

    public static QuaternionD operator *(QuaternionD a, QuaternionD b) => new(
        a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z,
        a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
        a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
        a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W);

    public double[,] ToRotationMatrix()
    {
        var q = Normalized();
        var xx = q.X * q.X;
        var yy = q.Y * q.Y;
        var zz = q.Z * q.Z;
        var xy = q.X * q.Y;
        var xz = q.X * q.Z;
        var yz = q.Y * q.Z;
        var wx = q.W * q.X;
        var wy = q.W * q.Y;
        var wz = q.W * q.Z;

        return new[,]
        {
            { 1 - 2 * (yy + zz), 2 * (xy - wz), 2 * (xz + wy) },
            { 2 * (xy + wz), 1 - 2 * (xx + zz), 2 * (yz - wx) },
            { 2 * (xz - wy), 2 * (yz + wx), 1 - 2 * (xx + yy) }
        };
    }
}
