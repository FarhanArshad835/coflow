using System.Globalization;
using Coflow.Core;
using Xunit;

namespace Coflow.Core.Tests;

public sealed class HandRecordTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "coflow-handrecord-" + Guid.NewGuid());
    public void Dispose() { if (Directory.Exists(folder)) Directory.Delete(folder, true); }

    private static PointD[] Hand(double x) => Enumerable.Range(0, 21).Select(i => new PointD(x + i, 100.25 + i * 2)).ToArray();
    private static HandShot Shot(double t, PointD[]? points) => new(t, 40, new(500, 300), HandPlace.Target, true, false, false, 640, 480, 0.98, points, points is null ? null : new float[63]);
    private string[] Files() => Directory.Exists(folder) ? Directory.GetFiles(folder) : [];

    [Fact]
    public void WhatTheHandDidCanBeReadBack()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            // A PC that writes 0,5 for a half must not break the lines.
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            using (var r = new HandRecord(folder, () => "speed=1"))
            {
                r.Picture(Shot(1, Hand(10.5))); r.Act(1.01, new(HandActKind.LeftDown, new(501, 302)), HandPlace.Target, true); r.Owner(1.5, true); r.Picture(Shot(2, null));
            }
        }
        finally { CultureInfo.CurrentCulture = before; }
        var lines = HandRecord.Read(Assert.Single(Files()));
        Assert.Equal("# speed=1", lines[0]);
        var p = lines[1].Split(','); Assert.Equal("p", p[0]); Assert.Equal(10 + 42 + 63, p.Length); Assert.Equal("10.50", p[10]); Assert.Equal("100.25", p[11]);
        Assert.Equal("a,1.0100,LeftDown,501,302,0,1,1", lines[2]); Assert.Equal("o,1.5000,moved", lines[3]); Assert.Equal("n,2.0000", lines[4]); Assert.Equal(5, lines.Count);
    }

    [Fact]
    public void AnEmptyChairIsNotRecorded()
    {
        using (var r = new HandRecord(folder, () => "")) for (var i = 0; i < 100; i++) r.Picture(Shot(i, null));
        Assert.Empty(Files());
        using (var r = new HandRecord(folder, () => "")) { r.Picture(Shot(0, Hand(1))); for (var i = 1; i < 300; i++) r.Picture(Shot(i / 30.0, null)); }
        Assert.InRange(HandRecord.Read(Assert.Single(Files())).Count(l => l[0] == 'n'), 40, 50);
    }

    [Fact]
    public void ARecordingCanBeReadWhileItIsMadeAndAfterACrash()
    {
        using var r = new HandRecord(folder, () => ""); var t = 0.0; string file = ""; var read = 0;
        for (var i = 0; i < 60 && read < 30; i++) { for (var k = 0; k < 6; k++) r.Picture(Shot(t += 1 / 30.0, Hand(t))); Thread.Sleep(100); if (Files() is [var f, ..]) { file = f; read = HandRecord.Read(f).Count; } }
        Assert.True(read >= 30, $"{read}");
        // Half of a file, as a power cut leaves it.
        var half = Path.Combine(folder, "half.csv.gz"); using (var all = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) { var b = new byte[all.Length / 2]; all.ReadExactly(b); File.WriteAllBytes(half, b); }
        Assert.InRange(HandRecord.Read(half).Count, 1, 400);
    }

    [Fact]
    public void OldRecordingsGoAndNothingElseDoes()
    {
        Directory.CreateDirectory(folder); var now = DateTime.UtcNow;
        string Make(string name, double days, int size = 10) { var f = Path.Combine(folder, name); File.WriteAllBytes(f, new byte[size]); File.SetLastWriteTimeUtc(f, now.AddDays(-days)); return f; }
        var old = Make("hand-1.csv.gz", 7.1); var young = Make("hand-2.csv.gz", 6.9); var other = Make("points.csv", 30);
        Assert.Equal(1, HandRecord.Clean(folder, now)); Assert.False(File.Exists(old)); Assert.True(File.Exists(young)); Assert.True(File.Exists(other));
        // Too many: the oldest go first.
        var newest = Make("hand-3.csv.gz", 1); Assert.Equal(1, HandRecord.Clean(folder, now, most: 15)); Assert.True(File.Exists(newest)); Assert.False(File.Exists(young));
        Assert.Equal(1, HandRecord.Clean(folder, now, 0)); Assert.True(File.Exists(other)); Assert.Equal(0, HandRecord.Clean(folder + "-none", now));
    }

    [Fact]
    public void ADiskThatRefusesNeverStopsTheHand()
    {
        // A file where the folder should be.
        File.WriteAllText(folder, ""); Exception? told = null;
        try
        {
            using (var r = new HandRecord(folder, () => "", e => told = e)) for (var i = 0; i < 5000; i++) r.Picture(Shot(i / 30.0, Hand(1)));
            Assert.NotNull(told);
        }
        finally { File.Delete(folder); }
    }

    [Fact]
    public void AnHourStaysSmall()
    {
        var r = new Random(1); using (var k = new HandRecord(folder, () => ""))
            for (var i = 0; i < 1800; i++) { var w = new float[63]; for (var j = 0; j < 63; j++) w[j] = (float)(0.05 * Math.Sin(i / 40.0 + j) + 0.0005 * r.NextDouble()); k.Picture(Shot(i / 30.0, Hand(200 + 50 * Math.Sin(i / 30.0)).Select(p => new PointD(p.X + r.NextDouble(), p.Y + r.NextDouble())).ToArray()) with { World = w }); }
        var file = Assert.Single(Files()); var mb = new FileInfo(file).Length * 60 / 1e6; Assert.True(HandRecord.Read(file).Count > 1700); Assert.True(mb < 40, $"{mb:0.0} MB an hour");
    }
}
