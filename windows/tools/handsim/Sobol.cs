/// <summary>
/// Evenly spread points in 21 dimensions, always the same ones (Sobol, with the direction numbers of Joe and Kuo, 2008). The first 2^21 points hit every
/// combination of "each joint in its lower or upper half" exactly once.
/// </summary>
sealed class Sobol
{
    public const int Dims = 21; private const int Bits = 32;
    // For each dimension from the second on: degree, coefficients, first numbers.
    private static readonly (int S, int A, uint[] M)[] Start = [(1, 0, [1]), (2, 1, [1, 3]), (3, 1, [1, 3, 1]), (3, 2, [1, 1, 1]), (4, 1, [1, 1, 3, 3]), (4, 4, [1, 3, 5, 13]), (5, 2, [1, 1, 5, 5, 17]), (5, 4, [1, 1, 5, 5, 5]), (5, 7, [1, 1, 7, 11, 19]), (5, 11, [1, 1, 5, 1, 1]), (5, 13, [1, 1, 1, 3, 11]), (5, 14, [1, 3, 5, 5, 31]),
        (6, 1, [1, 3, 3, 9, 7, 49]), (6, 13, [1, 1, 1, 15, 21, 21]), (6, 16, [1, 3, 1, 13, 27, 49]), (6, 19, [1, 1, 1, 15, 7, 5]), (6, 22, [1, 3, 1, 15, 13, 25]), (6, 25, [1, 1, 5, 5, 19, 61]), (7, 1, [1, 3, 7, 11, 23, 15, 103]), (7, 4, [1, 3, 7, 13, 13, 15, 69])];
    private static readonly uint[,] V = Directions();
    private static uint[,] Directions()
    {
        var v = new uint[Bits, Dims]; for (var b = 0; b < Bits; b++) v[b, 0] = 1u << (31 - b);
        for (var d = 1; d < Dims; d++) { var (s, a, m) = Start[d - 1]; for (var b = 0; b < Bits; b++) { if (b < s) { v[b, d] = m[b] << (31 - b); continue; } var x = v[b - s, d] ^ (v[b - s, d] >> s); for (var k = 1; k < s; k++) if (((a >> (s - 1 - k)) & 1) == 1) x ^= v[b - k, d]; v[b, d] = x; } } return v;
    }
    private readonly uint[] x = new uint[Dims]; private long at;
    /// <summary>Starts at any point, so many workers can share one sequence.</summary>
    public Sobol(long from) { at = from; var gray = (ulong)(from ^ (from >> 1)); for (var b = 0; b < Bits; b++) if (((gray >> b) & 1) == 1) for (var d = 0; d < Dims; d++) x[d] ^= V[b, d]; }
    /// <summary>The next point, every number from 0 up to 1.</summary>
    public void Next(Span<float> point) { for (var d = 0; d < Dims; d++) point[d] = (float)(x[d] * (1.0 / 4294967296.0)); var b = System.Numerics.BitOperations.TrailingZeroCount(~at); at++; for (var d = 0; d < Dims; d++) x[d] ^= V[b, d]; }
}
