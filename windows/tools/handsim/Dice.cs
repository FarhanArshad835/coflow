/// <summary>Quick random numbers (xoroshiro128+), with bell-shaped ones from a table: a simulated picture needs more than forty of them.</summary>
sealed class Dice
{
    private ulong a, b;
    private static readonly double[] Bell = Table();
    private static double[] Table() { var r = new Random(1); var t = new double[1 << 16]; for (var i = 0; i < t.Length; i += 2) { double m = Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())), w = 2 * Math.PI * r.NextDouble(); (t[i], t[i + 1]) = (m * Math.Cos(w), m * Math.Sin(w)); } return t; }
    public Dice(long seed) { var z = (ulong)seed * 0x9E3779B97F4A7C15 + 0x632BE59BD9B4E019; ulong Mix() { z += 0x9E3779B97F4A7C15; var x = z; x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9; x = (x ^ (x >> 27)) * 0x94D049BB133111EB; return x ^ (x >> 31); } a = Mix(); b = Mix() | 1; }
    private ulong Raw() { ulong x = a, y = b, sum = x + y; y ^= x; a = ulong.RotateLeft(x, 24) ^ y ^ (y << 16); b = ulong.RotateLeft(y, 37); return sum; }
    public double NextDouble() => (Raw() >> 11) * (1.0 / (1UL << 53));
    public int Next(int n) => (int)(NextDouble() * n);
    public double Gauss() => Bell[Raw() >> 48];
}
