using System.IO;
using System.Net.Http;

namespace OpenSkydive;

internal static partial class Acceptance
{
    internal static async Task<int> FindFileLive()
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(70));
        var ct=deadline.Token;
        var root=Directory.CreateTempSubdirectory("sky-locate-");
        var paths=new List<string>();
        void Log(string line) => File.AppendAllText("find-file-live.txt",line+"\n");
        string Add(string name,int ago)
        {
            var path=Path.Combine(root.FullName,name);
            File.WriteAllText(path,"local fixture");
            File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddMinutes(-ago));
            paths.Add(path);
            return path;
        }
        try
        {
            var cv=Add("Internship_Resume-Final.pdf",3);
            Add("Travel-budget.pdf",2);
            Add("Resume-draft.pdf",5);
            var target=Add("Landscape.PNG",2);
            Add("Untitled.jpg",1);
            var live=Live();
            async Task<FileHit> Verify(string goal,string expected,DeepSeek model,bool only,string? folder)
            {
                var before=DateTime.UtcNow;
                var choice=await model.Decide(goal,ct);
                Log($"mode={choice.Mode} locate={choice.LocateOnly} only={choice.OpenOnly} kind={choice.FindFile?.Kind} folder={choice.FindFile?.Folder} order={choice.FindFile?.Order}");
                if (choice.FindFile==null || choice.LocateOnly!=only || !only&&!choice.OpenOnly)
                    throw new Exception("Unexpected file intent");
                Func<string,string?>? fixture=folder==null ? null : name=>name==folder ? root.FullName : null;
                var hit=await model.LocateFile(goal,choice.FindFile,before,ct,fixture);
                if (hit.FilePath!=expected) throw new Exception("Wrong file");
                (new LocalDocument(hit.FilePath,true){BoundFile=hit}).Check();
                Log("selected expected file");
                return hit;
            }
            var found=await Verify("帮我找一下下载目录里那份实习简历的最终版 PDF 在哪，先别打开",cv,live,true,"downloads");
            var follow=new DeepSeek(live.Api.Key,[new("帮我找实习简历","已找到文件 Internship_Resume-Final.pdf")])
                {PriorFile=found};
            await Verify("打开刚才那一份就好",cv,follow,false,"downloads");
            await Verify("Open the second most recent picture on my desktop in my photo editor.",target,live,false,"desktop");
            var sample=Environment.GetEnvironmentVariable("SKYDIVE_TEST_IMAGE");
            if (sample!=null && Path.GetDirectoryName(sample)==FileFinder.DirectoryFor("screenshots"))
                await Verify($"帮我查一下系统截图文件夹里的 {Path.GetFileName(sample)} 在哪，不要打开",sample,live,true,null);
            File.AppendAllText(cv,"modified");
            try { (new LocalDocument(cv,true){BoundFile=found}).Check(); throw new Exception("Changed file accepted"); }
            catch(InvalidOperationException) { }
            Log("PASS no UI actions");
            return 0;
        }
        catch(Exception e){ Log(e.ToString()); return 1; }
        finally { foreach(var path in paths) File.Delete(path); root.Delete(); }
    }

    internal static void FileSearchChecks()
    {
        static void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException("File search: " + label);
        }
        var root = Directory.CreateTempSubdirectory("sky-files-");
        var desk = root.CreateSubdirectory("桌面");
        var nested = desk.CreateSubdirectory("课程");
        var downloads = root.CreateSubdirectory("下载");
        var ignored = desk.CreateSubdirectory(".private");
        var now = DateTime.UtcNow;
        var created = new List<string>();
        string Add(DirectoryInfo dir, string name, int minutes)
        {
            string path = Path.Combine(dir.FullName, name);
            File.WriteAllText(path, "fixture");
            created.Add(path);
            File.SetLastWriteTimeUtc(path, now.AddMinutes(minutes));
            return path;
        }
        string? Resolve(string label) => label switch
        {
            "desktop" => desk.FullName,
            "downloads" => downloads.FullName,
            _ => null
        };
        List<FileHit> Find(FileQuery query) => FileFinder.Find(query, now, default, Resolve);
        try
        {
            var report = Add(nested, "Semester_Report-期末.DOCX", -10);
            var photo = Add(desk, "作业 1.PNG", -5);
            var pdf = Add(downloads, "作业2.pdf", -2);
            Add(desk, "最近.PNG", 1);
            Add(desk, "notes.exe", -1);
            Add(desk, "~$notes.docx", -1);
            Add(ignored, "private.txt", -1);
            File.SetAttributes(Add(desk, "hidden.jpg", -1), FileAttributes.Hidden);
            Check(Find(new("image", "desktop")) is [var picture] && picture.FilePath == photo,
                "hidden files, extensions and request time");
            Check(Find(new("document", "desktop", ["semester report"])) is [var hit] &&
                hit.FilePath == report && hit.Folder == "desktop" && hit.Size > 0, "nested alias");
            Check(Find(new("docx", Terms: ["课程"])) is [{ Folder: "desktop" }], "folder clue");
            Check(Find(new(Terms: ["semester report", "作", "业"]))[0].FilePath == report, "strong term");
            Check(Find(new(".PDF", "desktop")).Count == 0 && Find(new("pdf"))[0].FilePath == pdf, "scope");
            Check(Find(new("unknown")).Count == 0 && Find(new(Folder: desk.FullName)).Count == 0 &&
                Find(new(Terms: ["not found"])).Count == 0, "no unrelated fallback");
            Check(Find(new(Order: 2)).Select(x => x.FilePath).SequenceEqual([pdf, photo, report]) &&
                Find(new(Order: -1))[0].FilePath == report, "relative order");
            Add(downloads, "Travel_Final.pdf", -1);
            var cv=Add(downloads, "Internship_Resume_Final.pdf", -4);
            Add(downloads, "Internship_Resume_Final_2025.pdf", -8);
            var query=new FileQuery("pdf","downloads",["resume","final"],1);
            var ranked=Find(query);
            Check(ranked.Count==3 && ranked[1].FilePath==cv, "lexical matches include distractor");
            Check(FileIntent.ByOrder(ranked,2,[2,2])==null && FileIntent.ByOrder(ranked,1,[2,9])==null,
                "duplicates and unknown candidates");
            var replies=new PlanReplies(new { matchingIds=new[]{3,2} }, new { id=0 });
            using var client=new HttpClient(replies);
            var model=new DeepSeek("fixture",transport:client) { PriorFile=ranked[1] };
            FileHit Locate(string goal, FileQuery q) =>
                Task.Run(()=>model.LocateFile(goal,q,now,default,Resolve)).GetAwaiter().GetResult();
            Check(Locate("下载里的最新 PDF 文件", query with { Terms=null })==ranked[0] && replies.Calls==0,
                "unnamed ordinal stays local");
            Check(Locate("下载里的最新实习简历终版 PDF 文件", query).FilePath==cv && replies.Calls==1,
                "filter by meaning before ordering by time");
            Check(Locate("打开刚才那个文件",new(Folder:"last"))==ranked[1],"reuse exact prior");
            foreach (var conflict in new[]{new FileQuery("pdf","last",["Travel"]),new FileQuery("pdf","last",Order:2)})
            {
                try { Locate("打开另一份文件",conflict); throw new Exception("Ignored prior-file conflict"); }
                catch (InvalidOperationException) { }
            }
            Check(replies.Calls==2,"new name checked against prior file");
            for (int i=0; i<14; i++) Add(downloads, $"report-{i}.txt", -i-1);
            Check(Find(new("text")).Count == 12, "bounded candidate list");
            for (int i=0;i<14;i++) Add(downloads,$"Other_Final_{i}.pdf",-1);
            Check(Find(query).Any(hit=>hit.FilePath==cv),"strong name survives a crowded chronological shortlist");
            try
            {
                FileFinder.Find(new(), now, new CancellationToken(true), Resolve);
                throw new Exception("File lookup ignored cancellation");
            }
            catch (OperationCanceledException) { }
        }
        finally
        {
            foreach (string path in created) File.Delete(path);
            ignored.Delete();
            nested.Delete();
            desk.Delete();
            downloads.Delete();
            root.Delete();
        }
    }
}
