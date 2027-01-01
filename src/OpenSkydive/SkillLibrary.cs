using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace OpenSkydive;

// The persisted language is deliberately closed. No literal selectors, text,
// coordinates, app names, paths, task history or recorded inputs survive.
internal sealed record PhaseCode(string Op,int Reuse,int From,string? Kind,bool Drawing,bool TurnBased,
    bool TrackMotion,bool NewDocument);
internal sealed record SignalCode(string When,string? Color,string? Remember,int TimeoutMs,int? QuietMs);
internal sealed record SkillCode(string Kind,string[]? Steps=null,PhaseCode[]? Phases=null,SignalCode[]? Signals=null)
{
    // Omitting null preserves IDs of previously saved programs.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PreviewContext {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ForEach {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Refinement {get;init;}
    internal string? Probe => Refinement ?? Steps?.FirstOrDefault();
    internal static SkillCode Flow(WorkPhase[] phases) => new("workflow",Phases:phases.Select(p=>
        new PhaseCode(p.Op,p.Reuse,p.From,p.Kind,p.Drawing,p.TurnBased,p.TrackMotion,p.NewDocument)).ToArray());
    internal static SkillCode Pointer(PointerRule[] rules) => new("signals",Signals:rules.Select(r=>
        new SignalCode(r.When,r.Color,r.Remember,r.TimeoutMs,r.QuietMs)).ToArray());
    // Remove the training example's cardinality. Homogeneous loops are
    // bounded by the current argument list, never the historic click count.
    internal static SkillCode Controls(string[] ops,bool forEach=false)
    {
        // Fold only exact periods. The full instruction stream must round-trip
        // before a generated loop can be dispatched or promoted.
        for(int width=1;width<=8 && width*2<=ops.Length;width++)
            if(ops.Length%width==0 && ops.Select((op,i)=>op==ops[i%width]).All(x=>x))
                return new("controls",ops[..width]){ForEach=width>1};
        return new("controls",ops){ForEach=forEach && ops.Length>1};
    }
    internal string[] Expand(int count)
    {
        if(Kind!="controls" || Steps is not {Length:>0} body || !ForEach && body.Length!=1) return Steps??[];
        if(count is <2 or >ControlRoutine.MaxBindings || count%body.Length!=0) return [];
        return Enumerable.Range(0,count).Select(i=>body[i%body.Length]).ToArray();
    }

    internal bool Valid => (!ForEach || Kind=="controls" && Steps is {Length:>=2}) &&
        (Refinement==null || Kind=="preview" && (
        Refinement=="fit" && Steps is ["detail"] ||
        Refinement=="tile" && Steps is ["delta"] && PreviewContext is "draft" or "small draft")) &&
        (PreviewContext==null || Kind=="preview" &&
        PreviewContext is "draft" or "small draft" or "receipt" or "small receipt") && (Kind,Steps,Phases,Signals) switch
    {
        ("controls",{Length:>=1 and <=8} s,null,null) =>
            s.All(op=>op is "selected" or "expanded" or "focused" or "on" or "off"),
        ("preview",{Length:>=1 and <=3} p,null,null) =>
            p.All(op=>op is "box" or "detail" or "delta") && p.Distinct().Count()==p.Length,
        ("workflow",null,{Length:>=2 and <=24} phases,null) => phases.All(p=>p is
            {Op:"start" or "stop" or "open" or "operate" or "deliver" or "document",
             Kind:null or "image" or "video" or "audio" or "document",Reuse:>=0 and <=24,From:>=0 and <=24}),
        ("signals",null,null,{Length:>=1 and <=6} rules) => rules.All(r=>r is
            {When:"appear" or "vanish" or "change" or "match" or "color",Remember:null or "sequence" or "set",
             Color:null or "lighter" or "darker" or "red" or "green" or "blue" or "yellow" or "purple" or "orange" or "cyan",
             TimeoutMs:>=100 and <=15000,QuietMs:null or >=0 and <=5000}),
        _=>false
    };
    internal string Id => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this)))[..12];
    internal string Description => Refinement ?? string.Join(" → ", Steps ?? Phases?.Select(p=>p.Drawing?"draw":p.Op).ToArray()
        ?? Signals?.Select(s=>s.When+(s.Color==null?"":" "+s.Color)).ToArray() ?? []);
}

internal sealed record SkillEntry(SkillCode Code,int Passed,int Missed,int Streak,DateTime Updated)
{
    internal double Rank => (Passed+1.0)/(Passed+Missed+2) - Streak*.2;
    public override string ToString()
    {
        string kind=Code.Kind switch
        {
            "controls"=>Code.ForEach || Code.Steps is [_]?UiLang.Pick("逐项执行","For each"):UiLang.Pick("控件操作","Controls"),
            "signals"=>UiLang.Pick("视觉响应","Signals"),
            "workflow"=>UiLang.Pick("任务结构","Workflow"),
            _=>Code.PreviewContext switch
            {
                "small draft"=>UiLang.Pick("小草稿缩略图","Small draft"),
                "draft"=>UiLang.Pick("草稿预览","Draft preview"),
                "small receipt"=>UiLang.Pick("小回执缩略图","Small receipt"),
                "receipt"=>UiLang.Pick("发出后预览","Outgoing preview"),
                _=>UiLang.Pick("预览校验","Preview")
            }
        };
        return $"{kind}  ·  {Code.Description}  ✓{Passed}  ×{Missed}";
    }
}

internal sealed class SkillLibrary(string path)
{
    // The shipped catalog is reviewed code. Never populate it from a user's
    // store during packaging. Both sources go through the same late binding.
    internal static readonly SkillCode[] BuiltIns=[
        new("signals",Signals:[new("match",null,null,6000,null)]),
        new("signals",Signals:[new("change",null,null,6000,null)]),
        new("controls",["on"]),
        new("controls",["off"])
    ];

    internal SkillCode[] Programs(string kind,Func<SkillCode,bool>? compatible=null)
    {
        lock(gate)
        {
            Load();
            if(!data.Enabled) return [];
            var learned=Candidates(kind,compatible);
            // Keep generic programs discoverable even if the three highest
            // ranked local variants all respond to the same kind of signal.
            return learned.Concat(BuiltIns.Where(b=>b.Kind==kind &&
                (compatible==null || compatible(b)) &&
                !data.Entries.Any(e=>e.Code.Id==b.Id && e.Streak>=2)))
                .DistinctBy(b=>b.Id).ToArray();
        }
    }

    internal static readonly SkillLibrary Local=new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"OpenSkydive","skills-v1.dat"));
    internal sealed record Store(bool Enabled, SkillEntry[] Entries);
    readonly object gate=new();
    Store data=new(true,[]);
    bool loaded;
    internal bool ReadFailed {get;private set;}
    internal bool SaveFailed {get;private set;}
    static bool StorageError(Exception e) => e is IOException or UnauthorizedAccessException or
        CryptographicException or JsonException or NotSupportedException;
    void Load()
    {
        if(loaded) return;
        loaded=true;
        try
        {
            if(!File.Exists(path)) return;
            if(new FileInfo(path).Length>1024*1024) throw new InvalidDataException();
            var bytes=ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser);
            var stored=JsonSerializer.Deserialize<Store>(bytes);
            if(stored?.Entries is not {Length:<=64} || stored.Entries.Any(e=>e is not
                {Code.Valid:true,Passed:>0,Missed:>=0,Streak:>=0})) throw new InvalidDataException();
            data=stored;
        }
        catch(Exception e) when(StorageError(e) || e is InvalidDataException)
        {
            ReadFailed=true;
            data=new(false,[]);
        }
    }
    bool Save(Store next)
    {
        if(ReadFailed) return false;
        var tmp=path+"."+Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(tmp,ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(next),null,
                DataProtectionScope.CurrentUser));
            File.Move(tmp,path,true);
            data=next;
            SaveFailed=false;
            return true;
        }
        catch(Exception e) when(StorageError(e)) { SaveFailed=true; return false; }
        finally { try { if(File.Exists(tmp)) File.Delete(tmp); } catch(Exception e) when(StorageError(e)) {} }
    }
    internal Store Current
    {
        get { lock(gate) { Load(); return data with {Entries=[..data.Entries]}; } }
    }
    internal bool Configure(bool enabled,ISet<string> remove)
    {
        lock(gate)
        {
            Load();
            return Save(new(enabled,data.Entries.Where(e=>!remove.Contains(e.Code.Id)).ToArray()));
        }
    }
    internal SkillCode[] Candidates(string kind,Func<SkillCode,bool>? compatible=null)
    {
        lock(gate)
        {
            Load();
            return !data.Enabled ? [] : data.Entries.Where(e=>e.Code.Kind==kind && e.Streak<2 &&
                (compatible==null || compatible(e.Code))).OrderByDescending(e=>e.Rank)
                .ThenByDescending(e=>e.Updated).Take(3).Select(e=>e.Code).ToArray();
        }
    }
    // Only executor observations may promote code. A failed novel program
    // creates no entry. Two consecutive misses retire a variant until a
    // fresh, independently generated program proves it again.
    internal void Result(SkillCode code,bool verified)
    {
        if(!code.Valid) return;
        lock(gate)
        {
            Load();
            if(!data.Enabled) return;
            var id=code.Id;
            var old=data.Entries.FirstOrDefault(e=>e.Code.Id==id);
            if(old==null && !verified) return;
            var item=new SkillEntry(code,(old?.Passed??0)+(verified?1:0),(old?.Missed??0)+(verified?0:1),
                verified?0:(old?.Streak??0)+1,DateTime.UtcNow);
            Save(new(true,[item,..data.Entries.Where(e=>e.Code.Id!=id).OrderByDescending(e=>e.Rank)
                .ThenByDescending(e=>e.Updated).Take(63)]));
        }
    }
}

internal sealed partial class DeepSeek
{
    internal SkillLibrary? Skills {get; init;}
    static object[]? Hints(SkillCode[] options) => options.Length==0 ? null :
        options.Select(c=>(object)new {skillId=c.Id,c.Steps,forEach=c.ForEach?(bool?)true:null,c.Phases,c.Signals}).ToArray();
}
