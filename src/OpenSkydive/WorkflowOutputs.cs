using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace OpenSkydive;

// Paths come from an observed producer or the local document writer. External
// writers must own their new file before Stop and release it before handoff.
internal sealed class WorkflowOutput(string path, string kind, OutputStamp stamp, bool producerVerified, byte[]? digest=null)
{
    internal string Path => path;
    internal string Kind => kind;
    internal bool ProducerVerified => producerVerified;
    internal void Verify()
    {
        // An editor may keep our saved document open for writing. Only our own
        // byte-verified output is eligible for this check, never a recording.
        if (digest!=null)
        {
            bool closed = kind != "document";
            if (OutputStamp.Read(Path, completed:closed)==stamp)
            {
                using var file=new FileStream(Path,FileMode.Open,FileAccess.Read,closed ? FileShare.Read : FileShare.ReadWrite);
                if (System.Security.Cryptography.SHA256.HashData(file).AsSpan().SequenceEqual(digest) &&
                    OutputStamp.Read(Path, completed:closed)==stamp) return;
            }
        }
        else if (OutputStamp.Read(Path, completed:true)==stamp) return;
        throw new InvalidOperationException(UiLang.Pick("本次生成的文件已变更，未使用其他文件。",
            "The output changed. No substitute file was used."));
    }
#if DEVTOOLS
    internal static WorkflowOutput TestFile(string path, bool producerVerified=true, string kind="video") =>
        new(path,kind,OutputStamp.Read(path,true) ?? throw new IOException("Missing test file"),producerVerified);
#endif
}

internal sealed class WorkflowOutputs
{
    readonly string kind;
    readonly string[] roots;
    readonly HashSet<string> existing = new(StringComparer.OrdinalIgnoreCase);
    readonly DateTime start;
    (string Path, OutputStamp Stamp)? producerFile;
    bool ambiguous;

    internal static WorkflowOutputs Begin(string kind)
    {
        var folder = kind switch { "video"=>"videos", "audio"=>"music", "image"=>"pictures", _=>"" };
        var configured = Environment.GetEnvironmentVariable("OPENSKYDIVE_OUTPUT_FOLDERS") ?? "";
        return new(kind, configured.Split(';',StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Take(8).Append(FileFinder.DirectoryFor(folder) ?? ""));
    }

    internal WorkflowOutputs(string kind, IEnumerable<string> directories)
    {
        this.kind = kind;
        roots = directories.Where(OutputStamp.SafeDirectory).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (string path in Candidates()) existing.Add(path);
        start = DateTime.UtcNow;
    }

    bool Matches(string path) => kind switch
    {
        "video" => Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".mov" or ".mkv" or ".webm" or ".avi" or ".flv" or ".ts",
        "audio" => Path.GetExtension(path).ToLowerInvariant() is ".mp3" or ".wav" or ".flac" or ".aac" or ".m4a" or ".ogg" or ".opus",
        "image" => FileFinder.MatchesKind(path,"image"),
        _ => false
    };

    IEnumerable<string> Candidates()
    {
        var options = new EnumerationOptions { RecurseSubdirectories=true, MaxRecursionDepth=1,
            IgnoreInaccessible=true, AttributesToSkip=OutputStamp.Skip };
        var watch = Stopwatch.StartNew();
        int remaining = 12000;
        foreach (string root in roots)
        {
            if (!OutputStamp.SafeDirectory(root)) continue;
            foreach (var path in Directory.EnumerateFiles(root,"*",options))
            {
                if (--remaining < 0 || watch.ElapsedMilliseconds > 450)
                    throw new InvalidOperationException(UiLang.Pick("输出目录过大，无法核实新文件。",
                        "Cannot verify new files in this large output folder."));
                if (!existing.Contains(path) && Matches(path)) yield return path;
            }
        }
    }

    string[] NewFiles() => Candidates().Distinct(StringComparer.OrdinalIgnoreCase)
        .Where(path=>File.GetCreationTimeUtc(path)>=start).Take(2).ToArray();

    // A slow or unsupported OS query must never leave a recorder running.
    internal async Task BeforeStopAsync(Target producer, CancellationToken ct)
    {
        producerFile = null;
        try
        {
            var candidates = NewFiles();
            if (candidates.Length>1) ambiguous=true;
            if (candidates is not [var path] || OutputStamp.Read(path,false) is not { } before) return;
            if (await Task.Run(()=>OutputWriter.Matches(path,producer.Pid),ct)
                .WaitAsync(TimeSpan.FromMilliseconds(1400),ct))
                producerFile=(path,before);
        }
        catch (Exception) when (!ct.IsCancellationRequested) { }
    }

    internal async Task<WorkflowOutput> ResolveAsync(CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        (string,OutputStamp)? previous = null;
        while (clock.ElapsedMilliseconds < 4800)
        {
            ct.ThrowIfCancellationRequested();
            var files = NewFiles();
            if (ambiguous || files.Length > 1)
                throw new InvalidOperationException(UiLang.Pick("本次产生了多个候选文件，未自动选择。",
                    "Multiple new files appeared. None was selected automatically."));
            if (files is [var path] && OutputStamp.Read(path,true) is { } stamp)
            {
                if (previous == (path,stamp))
                {
                    bool verified = producerFile is { } producer && producer.Path==path &&
                        producer.Stamp.Id==stamp.Id && producer.Stamp.Created==stamp.Created &&
                        (producer.Stamp.Size < stamp.Size || producer.Stamp.Modified < stamp.Modified);
                    return new(path,kind,stamp,verified);
                }
                previous=(path,stamp);
            }
            else previous=null;
            await Task.Delay(previous==null ? 120 : 320,ct);
        }
        throw new InvalidOperationException(UiLang.Pick("尚未找到本次写完的新文件，未使用旧文件。",
            "No completed output was found. Existing files were not used."));
    }
}

internal readonly record struct OutputStamp((uint Volume,uint High,uint Low) Id, long Created, long Modified, long Size)
{
    const FileAttributes Remote = FileAttributes.ReparsePoint | FileAttributes.Offline | (FileAttributes)0x440000;
    internal const FileAttributes Skip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.Temporary | Remote;

    internal static bool SafeDirectory(string path)
    {
        try
        {
            if (path.Length is <4 or >1024 || path[1]!=':' || path[2]!='\\' || path.IndexOf(':',2)>=0 ||
                !Path.IsPathFullyQualified(path) || Path.GetFullPath(path)!=path ||
                new DriveInfo(path[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable)) return false;
            var parents = new Stack<DirectoryInfo>();
            for (var dir = new DirectoryInfo(path); dir.Parent!=null; dir=dir.Parent) parents.Push(dir);
            return parents.Count!=0 && parents.All(d=>(d.Attributes & Remote)==0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    // BY_HANDLE_FILE_INFORMATION contains DWORD-aligned FILETIME pairs.
    [StructLayout(LayoutKind.Sequential, Pack=4)]
    struct FileDetails
    {
        internal FileAttributes Attributes;
        internal long Created, Accessed, Written;
        internal uint Volume, SizeHigh, SizeLow, Links, High, Low;
    }
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)]
    static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security,
        uint mode, uint flags, nint template);
    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileDetails details);

    internal static OutputStamp? Read(string path, bool completed)
    {
        if (path.Length>1024 || !SafeDirectory(Path.GetDirectoryName(path) ?? "")) return null;
        using var h = CreateFileW(path,completed ? 0x80000000u : 0,
            completed ? FileShare.Read : FileShare.ReadWrite | FileShare.Delete,0,3,0x00200000,0);
        if (h.IsInvalid || !GetFileInformationByHandle(h,out var f) || f.Links!=1 ||
            (f.Attributes & Skip)!=0 || (f.High==0 && f.Low==0)) return null;
        long size = ((long)f.SizeHigh<<32) | f.SizeLow;
        return completed && size<=0 ? null : new((f.Volume,f.High,f.Low),f.Created,f.Written,size);
    }
}

// Restart Manager lists processes using a file. Only query the one new
// candidate, and accept the owner or a live worker from its process tree.
// No process shutdown, interception or file contents are involved.
internal static class OutputWriter
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode,Pack=4)]
    struct User
    {
        internal int Pid;
        internal long Started;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] internal string Name;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] internal string Service;
        internal uint Type, Status, Session, Restartable;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Entry
    {
        internal uint Size, Usage;
        internal int Pid;
        internal nuint Heap;
        internal uint Module, Threads;
        internal int Parent, Priority, Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] internal string Name;
    }
    [DllImport("rstrtmgr.dll", CharSet=CharSet.Unicode)]
    static extern int RmStartSession(out uint session, uint flags, System.Text.StringBuilder key);
    [DllImport("rstrtmgr.dll", CharSet=CharSet.Unicode)]
    static extern int RmRegisterResources(uint session,uint count,string[] names,uint apps,nint processes,uint services,nint namesPtr);
    [DllImport("rstrtmgr.dll")]
    static extern int RmGetList(uint session,out uint needed,ref uint count,[Out] User[] users,out uint reasons);
    [DllImport("rstrtmgr.dll")]
    static extern int RmEndSession(uint session);
    [DllImport("kernel32.dll")]
    static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags,uint pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    static extern bool Process32FirstW(SafeFileHandle snapshot,ref Entry entry);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    static extern bool Process32NextW(SafeFileHandle snapshot,ref Entry entry);

    static long Started(int pid)
    {
        using var process = Process.GetProcessById(pid);
        return process.StartTime.ToFileTimeUtc();
    }

    static bool Owns(int owner, User user)
    {
        if (user.Pid<=0 || Started(user.Pid)!=user.Started) return false;
        if (owner==user.Pid) return true;
        using var snapshot=CreateToolhelp32Snapshot(2,0);
        var entry=new Entry { Size=(uint)Marshal.SizeOf<Entry>() };
        if (snapshot.IsInvalid || !Process32FirstW(snapshot,ref entry)) return false;
        var parents=new Dictionary<int,int>();
        do { parents[entry.Pid]=entry.Parent; } while (Process32NextW(snapshot,ref entry));
        int pid=user.Pid;
        long start=user.Started;
        for (int generation=0;generation<4 && parents.TryGetValue(pid,out var parent) && parent>0;generation++)
        {
            long created=Started(parent);
            if (created>start) break; // PID reused
            if (parent==owner) return true;
            pid=parent;
            start=created;
        }
        return false;
    }

    internal static bool Matches(string path,int owner)
    {
        if (owner<=0 || OutputStamp.Read(path,true)!=null ||
            RmStartSession(out var session,0,new System.Text.StringBuilder(33))!=0) return false;
        try
        {
            if (RmRegisterResources(session,1,[path],0,0,0,0)!=0) return false;
            var users=new User[8];
            uint count=(uint)users.Length;
            return RmGetList(session,out _,ref count,users,out _)==0 && count>0 &&
                users.Take((int)count).All(u=>Owns(owner,u));
        }
        finally { RmEndSession(session); }
    }
}
