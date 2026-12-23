using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OsmoDive.App;

/// <summary>Answers that need no window: Wikipedia introductions and what is in one of the owner's folders. Both only read.</summary>
internal static class Known
{
    private static readonly HttpClient Http = Make();

    private static HttpClient Make()
    {
        var c = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10), AutomaticDecompression = System.Net.DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(4) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("OsmoDive/0.7 (desktop app)");
        return c;
    }

    /// <summary>
    /// The introduction of the best matching article, in lines the turn does not cut. The words go to Wikipedia only, so
    /// they must look like a title: short, and only letters, digits and plain signs.
    /// </summary>
    public static async Task<List<string>> Facts(string title, CancellationToken token)
    {
        title = title.Trim();
        if (title.Length is 0 or > 60 || !Regex.IsMatch(title, @"^[\p{L}\p{M}\p{N} .,'()\-&:]+$")) return [$"Wikipedia: “{Native.Prefix(title, 40)}” is not a title. Use web instead"];
        try
        {
            var url = "https://en.wikipedia.org/w/api.php?action=query&format=json&formatversion=2&redirects=1&generator=search&gsrlimit=1&prop=extracts&explaintext=1&exintro=1&gsrsearch=" + Uri.EscapeDataString(title);
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(url, token));
            if (!doc.RootElement.TryGetProperty("query", out var q)) return [$"Wikipedia has nothing on {title}. Use web google instead"];
            var page = q.GetProperty("pages")[0];
            var name = page.GetProperty("title").GetString() ?? title;
            var text = Regex.Replace(page.TryGetProperty("extract", out var x) ? x.GetString() ?? "" : "", @"\s+", " ").Trim();
            var lines = new List<string> { $"Wikipedia article “{name}”, introduction (use web wikipedia for more than this):" };
            lines.AddRange(Wrap(Native.Prefix(text, 2600), 170));
            return lines;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            Native.Log("facts", e);
            return [$"Wikipedia did not answer for {title}. Use web wikipedia instead"];
        }
    }

    internal static IEnumerable<string> Wrap(string text, int most)
    {
        while (text.Length > most)
        {
            var cut = text.LastIndexOf(' ', most);
            if (cut < most / 2) cut = most;
            yield return text[..cut];
            text = text[cut..].TrimStart();
        }
        if (text.Length > 0) yield return text;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(in Guid id, uint flags, nint token, out nint path);

    private static string? Folder(string name)
    {
        static string? Of(Environment.SpecialFolder f) => Environment.GetFolderPath(f) is { Length: > 0 } p ? p : null;
        switch (name)
        {
            case "desktop": return Of(Environment.SpecialFolder.DesktopDirectory);
            case "documents": return Of(Environment.SpecialFolder.MyDocuments);
            case "pictures": return Of(Environment.SpecialFolder.MyPictures);
            case "music": return Of(Environment.SpecialFolder.MyMusic);
            case "videos": return Of(Environment.SpecialFolder.MyVideos);
            case "downloads":
                if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, 0, out var p) != 0) return null;
                try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); }
            default: return null;
        }
    }

    /// <summary>
    /// Names, sizes and dates of what is in a folder, never the contents. Only a folder the owner spoke of, so text on a
    /// screen cannot ask for one.
    /// </summary>
    public static List<string> Files(string folder, string order, string request)
    {
        folder = folder.Trim().ToLowerInvariant();
        if (!Regex.IsMatch(request, @"\b" + Regex.Escape(folder.TrimEnd('s')) + @"s?\b", RegexOptions.IgnoreCase)) return [$"The owner did not mention {folder}"];
        if (Folder(folder) is not { } path || !Directory.Exists(path)) return [$"There is no list for {folder}. Use open instead"];
        try
        {
            var all = new DirectoryInfo(path).EnumerateFileSystemInfos().Where(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0).ToList();
            var files = all.OfType<FileInfo>().ToList();
            var sorted = order switch { "size" => files.OrderByDescending(f => f.Length), "name" => files.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase), _ => files.OrderByDescending(f => f.LastWriteTime) };
            var lines = new List<string> { $"Folder {folder}: {files.Count} files, {Size(files.Sum(f => f.Length))} in all, and {all.Count - files.Count} folders whose insides are not counted. First 40 files by {order}:" };
            lines.AddRange(sorted.Take(40).Select(f => $"{Native.Prefix(f.Name, 120)} | {Size(f.Length)} | {f.LastWriteTime:d MMM yyyy HH:mm}"));
            return lines;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Native.Log("files", e); return [$"Windows did not let me read {folder}"]; }
    }

    internal static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0.0} MB" : $"{Math.Max(1, bytes >> 10)} KB";
}
