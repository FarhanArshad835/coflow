namespace Coflow.Core.Tests;

public class TalkEndTests
{
    private const double Piece = 0.02;
    /// <summary>Plays levels and says when, and how, it ended.</summary>
    private static (double At, TalkEnd.Verdict How) Play(double room, double after, params (double From, double To, double Level)[] speech)
    {
        var r = new Random(1); var end = new TalkEnd();
        for (var t = Piece; t < after; t += Piece)
        {
            var level = room * (0.7 + 0.6 * r.NextDouble());
            // Words come in syllables, not as one tone.
            foreach (var (from, to, loud) in speech) if (t >= from && t < to) level += loud * (0.55 + 0.45 * Math.Sin(t * 25));
            var v = end.Hear(Piece, level); if (v != TalkEnd.Verdict.Listen) return (t, v);
        }
        return (after, TalkEnd.Verdict.Listen);
    }

    [Theory]
    [InlineData(0.0008, 0.05)] [InlineData(0.004, 0.05)] [InlineData(0.012, 0.12)] [InlineData(0.001, 0.02)]
    public void ItEndsSoonAfterTheLastWord(double room, double voice)
    {
        var (at, how) = Play(room, 30, (0.8, 4, voice)); Assert.Equal(TalkEnd.Verdict.Done, how); Assert.InRange(at, 5.2, 6.1);
    }

    [Fact]
    public void APauseToThinkDoesNotEndIt()
    {
        var (at, how) = Play(0.002, 30, (0.8, 2, 0.05), (3.2, 5, 0.05)); Assert.Equal(TalkEnd.Verdict.Done, how); Assert.InRange(at, 6.3, 7.1);
    }

    [Fact]
    public void SayingNothingEndsWithNothing()
    {
        Assert.Equal(TalkEnd.Verdict.Nothing, Play(0.003, 30).How);
        Assert.Equal(TalkEnd.Verdict.Nothing, Play(0.003, 30, (0, 0.3, 0.2)).How);     // only the answering sound
        Assert.InRange(Play(0.003, 30).At, 5.9, 6.2);
        Assert.Equal(TalkEnd.Verdict.Nothing, Play(0.012, 30).How);                    // a loud fan is no voice
    }

    [Fact]
    public void AQuieterVoiceInTheRoomDoesNotKeepItOpen()
    {
        // Somebody further away, with pauses between the words as people have.
        var far = Enumerable.Range(0, 30).Select(i => ((double)i, i + 0.6, 0.02)); var (at, how) = Play(0.001, 30, [(0.8, 4, 0.3), .. far]); Assert.Equal(TalkEnd.Verdict.Done, how); Assert.InRange(at, 5.3, 6.3);
    }

    [Fact]
    public void ItNeverListensForever() => Assert.InRange(Play(0.002, 90, (0.5, 90, 0.1)).At, 44, 46);
}
