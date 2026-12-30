using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace OpenSkydive;

internal sealed record FileQuery(string Kind = "", string Folder = "", string[]? Terms = null, int Order = 0);
internal sealed record FileHit(string FilePath, string Folder, DateTime ModifiedUtc, long Size);

// The planner supplies search terms and categories only. All roots are Windows
// known folders, including redirected locations. No file contents are read.
internal static class FileFinder
{
    static readonly Dictionary<string, Guid> Folders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["desktop"] = new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"),
        ["downloads"] = new("374DE290-123F-4565-9164-39C4925E467B"),
        ["documents"] = new("FDD39AD0-238F-46AF-ADB4-6C85480369C7"),
        ["screenshots"] = new("B7BEDE81-DF94-4682-A7D8-57A52620B86F"),
        ["pictures"] = new("33E28130-4E1E-4676-835A-98395C3BC3BB"),
        ["music"] = new("4BD8D571-6D19-48D3-BE97-422220080E43"),
        ["videos"] = new("18989B1D-99B5-455B-841C-AB7C74E4DDFC")
    };

    [DllImport("shell32.dll")]
    static extern int SHGetKnownFolderPath(in Guid id, uint flags, nint token,
        [MarshalAs(UnmanagedType.LPWStr)] out string path);

    internal static string? DirectoryFor(string folder) =>
        !string.IsNullOrWhiteSpace(folder) && Folders.TryGetValue(folder.Trim(), out var id) &&
        SHGetKnownFolderPath(id, 0x4000 /* KF_FLAG_DONT_VERIFY */, 0, out var path) == 0 &&
        LocalPath(path) ? path : null;

    static bool LocalPath(string? path) => path is { Length: > 3 and <= 1024 } &&
        path[1] == ':' && path[2] == '\\' && Path.IsPathFullyQualified(path) &&
        path.IndexOf(':', 2) < 0 && !path.Contains('/') &&
        new DriveInfo(path[..3]).DriveType is DriveType.Fixed or DriveType.Removable;

    internal static bool MatchesKind(string path, string kind)
    {
        if (!LocalDocument.Supports(path)) return false;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return (kind ?? "").Trim().ToLowerInvariant() switch
        {
            "" => true,
            "image" => ext is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".webp" or ".tif" or ".tiff"
                or ".gif" or ".heic" or ".avif" or ".psd" or ".psb",
            "document" => ext is ".docx" or ".pdf" or ".txt" or ".md",
            "text" => ext is ".txt" or ".md",
            "spreadsheet" => ext is ".xlsx" or ".csv",
            "presentation" => ext == ".pptx",
            "audio" => ext is ".wav" or ".flac",
            "video" => ext is ".mp4" or ".mov" or ".mkv",
            var k => k == ext || k == ext[1..]
        };
    }

    static string Compact(string text) => new(text.Normalize(NormalizationForm.FormKC)
        .Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    static int Score(string file, string parent, string[] terms)
    {
        if (terms.Length == 0) return 1;
        string name = Compact(file), stem = Compact(Path.GetFileNameWithoutExtension(file));
        int best = 0, hits = 0;
        foreach (string term in terms)
        {
            // Strong file-name matches outrank several incidental fragments.
            int weight = name == term || stem == term ? 4 :
                stem.Contains(term, StringComparison.Ordinal) ? 2 :
                term.Length > 1 && parent.Contains(term, StringComparison.Ordinal) ? 1 : 0;
            if (weight == 0) continue;
            best = Math.Max(best, weight * term.Length);
            hits++;
        }
        return best * 16 + hits;
    }

    const FileAttributes Remote = FileAttributes.ReparsePoint | FileAttributes.Offline |
        (FileAttributes)0x440000; // Recall on open/data access
    const FileAttributes Skip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.Temporary | Remote;

    static bool Visible(FileSystemInfo item) => !item.Name.StartsWith('.') &&
        !item.Name.StartsWith("~$", StringComparison.Ordinal) && (item.Attributes & Skip) == 0;

    static bool SafeRoot(DirectoryInfo folder)
    {
        // Check from the drive down before touching a redirected subfolder.
        var parents = new Stack<DirectoryInfo>();
        for (var dir = folder; dir.Parent != null; dir = dir.Parent) parents.Push(dir);
        return parents.Count != 0 && parents.All(p => (p.Attributes & Remote) == 0) && Visible(folder);
    }

    internal static List<FileHit> Find(FileQuery query, DateTime before, CancellationToken ct) =>
        Find(query, before, ct, DirectoryFor);

    // Positive order is newest first; negative is oldest first. Keep the
    // whole short list so the caller can verify the requested ordinal.
    internal static List<FileHit> Find(FileQuery query, DateTime before, CancellationToken ct,
        Func<string, string?> directory)
    {
        ct.ThrowIfCancellationRequested();
        var clock = Stopwatch.StartNew();
        var folder = (query.Folder ?? "").Trim().ToLowerInvariant();
        if (folder.Length != 0 && !Folders.ContainsKey(folder)) return [];
        var terms = (query.Terms ?? []).Where(s => !string.IsNullOrWhiteSpace(s) && s.Length <= 120)
            .Take(12).Select(Compact).Where(s => s.Length > 0).Distinct().ToArray();
        if (query.Terms is { Length: > 0 } && terms.Length == 0) return [];
        var queue = new Queue<(string Label, DirectoryInfo Dir, int Depth, string Parent)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var found = new List<(FileHit Hit, int Rank)>();
        foreach (var label in Folders.Keys)
        {
            if (folder.Length > 0 && folder != label) continue;
            if (directory(label) is { } path && LocalPath(path))
                queue.Enqueue((label, new DirectoryInfo(path), 0, ""));
        }

        // Breadth first: check the tops of all personal folders before
        // descending, even if the first folder contains a large project.
        int remaining = 24000;
        while (queue.TryDequeue(out var current) && remaining > 0 && clock.ElapsedMilliseconds < 750)
        {
            ct.ThrowIfCancellationRequested();
            var (label, dir, depth, parent) = current;
            if (!seen.Add(dir.FullName)) continue;
            try
            {
                if (depth == 0 ? !SafeRoot(dir) : !Visible(dir)) continue;
                foreach (var entry in dir.EnumerateFileSystemInfos())
                {
                    ct.ThrowIfCancellationRequested();
                    if (--remaining < 0 || clock.ElapsedMilliseconds >= 750) break;
                    if (!Visible(entry) || entry.FullName.Length > 1024) continue;
                    if (entry is DirectoryInfo child)
                    {
                        if (depth < 4)
                            queue.Enqueue((label, child, depth + 1, parent + "/" + Compact(child.Name)));
                        continue;
                    }
                    if (entry is not FileInfo file || !MatchesKind(file.Name, query.Kind) ||
                        file.LastWriteTimeUtc > before || file.Length == 0) continue;
                    int score = Score(file.Name, parent, terms);
                    if (score > 0) found.Add((new(file.FullName, label, file.LastWriteTimeUtc, file.Length), score));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        ct.ThrowIfCancellationRequested();
        // Keep the strongest name matches even when a common alias fills the
        // chronological shortlist with unrelated files. Preserve time order
        // for the actual ordinal selection after semantic filtering.
        if (query.Order!=0 && terms.Length>0 && found.Count>12)
        {
            var ordered=found.OrderByDescending(x=>query.Order<0 ? -x.Hit.ModifiedUtc.Ticks : x.Hit.ModifiedUtc.Ticks)
                .ThenBy(x=>x.Hit.FilePath,StringComparer.OrdinalIgnoreCase);
            found=ordered.OrderByDescending(x=>x.Rank).Take(6).Concat(ordered).Distinct().Take(12).ToList();
        }
        return found.OrderByDescending(x => query.Order == 0 ? x.Rank : 0)
            .ThenByDescending(x => query.Order < 0 ? -x.Hit.ModifiedUtc.Ticks : x.Hit.ModifiedUtc.Ticks)
            .ThenByDescending(x => x.Rank).ThenBy(x => x.Hit.FilePath, StringComparer.OrdinalIgnoreCase)
            .Take(12).Select(x => x.Hit).ToList();
    }
}
