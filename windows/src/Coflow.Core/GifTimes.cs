namespace Coflow.Core;

/// <summary>
/// Windows' GIF encoder writes every frame but no time between them and no looping, so a film of many frames flashes by
/// once. This writes the same frames again, each shown for a set time, playing on in a loop.
/// </summary>
public static class GifTimes
{
    /// <param name="gif">A GIF file with one or more frames.</param>
    /// <param name="centiseconds">How long each frame shows, in hundredths of a second.</param>
    public static byte[] Rebuild(byte[] gif, int centiseconds)
    {
        if (gif.Length < 13 || gif[0] != 'G' || gif[1] != 'I' || gif[2] != 'F') throw new ArgumentException("not a GIF file");
        var output = new List<byte>(gif.Length + 1024);
        var at = 13;
        if ((gif[10] & 0x80) != 0) at += 3 * (1 << ((gif[10] & 7) + 1));
        output.AddRange(gif.AsSpan(0, at).ToArray());
        // NETSCAPE2.0: play again and again.
        output.AddRange(new byte[] { 0x21, 0xFF, 0x0B });
        output.AddRange("NETSCAPE2.0"u8.ToArray());
        output.AddRange(new byte[] { 0x03, 0x01, 0x00, 0x00, 0x00 });
        var delay = Math.Clamp(centiseconds, 2, 65535);
        while (at < gif.Length)
        {
            switch (gif[at])
            {
                case 0x21:
                    // Extensions are left out, the encoder's frame timing among them: each frame gets its own below.
                    at += 2;
                    at = SkipBlocks(gif, at);
                    break;
                case 0x2C:
                {
                    output.AddRange(new byte[] { 0x21, 0xF9, 0x04, 0x04, (byte)(delay & 0xFF), (byte)(delay >> 8), 0x00, 0x00 });
                    var start = at;
                    var packed = gif[at + 9];
                    at += 10;
                    if ((packed & 0x80) != 0) at += 3 * (1 << ((packed & 7) + 1));
                    at += 1;
                    at = SkipBlocks(gif, at);
                    output.AddRange(gif.AsSpan(start, at - start).ToArray());
                    break;
                }
                case 0x3B:
                    output.Add(0x3B);
                    return output.ToArray();
                default:
                    throw new ArgumentException("a GIF block that is not known");
            }
        }
        output.Add(0x3B);
        return output.ToArray();
    }

    /// <summary>
    /// Joins GIF files of one picture each (as GDI+ writes them) into one GIF that plays them in turn, each for a set time,
    /// in a loop. Each picture keeps its own colors: its file's color table becomes the frame's own.
    /// </summary>
    public static byte[] Join(IReadOnlyList<byte[]> pictures, int centiseconds)
    {
        if (pictures.Count == 0) throw new ArgumentException("no pictures");
        var first = pictures[0];
        if (first.Length < 13 || first[0] != 'G' || first[1] != 'I' || first[2] != 'F') throw new ArgumentException("not a GIF file");
        var output = new List<byte>();
        output.AddRange("GIF89a"u8.ToArray());
        output.AddRange(first.AsSpan(6, 4).ToArray());
        // No table for all: each frame has its own.
        output.AddRange(new byte[] { (byte)(first[10] & 0x70), 0x00, 0x00 });
        output.AddRange(new byte[] { 0x21, 0xFF, 0x0B });
        output.AddRange("NETSCAPE2.0"u8.ToArray());
        output.AddRange(new byte[] { 0x03, 0x01, 0x00, 0x00, 0x00 });
        var delay = Math.Clamp(centiseconds, 2, 65535);
        foreach (var gif in pictures)
        {
            if (gif.Length < 13 || gif[0] != 'G') throw new ArgumentException("not a GIF file");
            var packed = gif[10];
            var at = 13;
            byte[]? table = null; var bits = 0;
            if ((packed & 0x80) != 0) { bits = packed & 7; var size = 3 * (1 << (bits + 1)); table = gif.AsSpan(at, size).ToArray(); at += size; }
            while (at < gif.Length && gif[at] != 0x2C)
            {
                if (gif[at] == 0x21) { at += 2; at = SkipBlocks(gif, at); }
                else throw new ArgumentException("a GIF block that is not known");
            }
            if (at >= gif.Length) continue;
            output.AddRange(new byte[] { 0x21, 0xF9, 0x04, 0x04, (byte)(delay & 0xFF), (byte)(delay >> 8), 0x00, 0x00 });
            var own = gif[at + 9];
            output.AddRange(gif.AsSpan(at, 9).ToArray());
            at += 10;
            if ((own & 0x80) != 0)
            {
                // The frame has a table of its own already.
                output.Add(own);
                var size = 3 * (1 << ((own & 7) + 1));
                output.AddRange(gif.AsSpan(at, size).ToArray()); at += size;
            }
            else if (table is not null) { output.Add((byte)((own & 0x60) | 0x80 | bits)); output.AddRange(table); }
            else output.Add(own);
            var start = at;
            at += 1;
            at = SkipBlocks(gif, at);
            output.AddRange(gif.AsSpan(start, at - start).ToArray());
        }
        output.Add(0x3B);
        return output.ToArray();
    }

    private static int SkipBlocks(byte[] gif, int at)
    {
        while (at < gif.Length && gif[at] != 0) at += gif[at] + 1;
        return at + 1;
    }
}
