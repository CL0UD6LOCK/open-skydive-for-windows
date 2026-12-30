using System.IO;

namespace OpenSkydive;

internal static partial class Acceptance
{
    internal static async Task WorkflowOutputChecks(CancellationToken ct)
    {
        var root=Directory.CreateTempSubdirectory("sky-outputs-");
        string FileAt(string name)=>Path.Combine(root.FullName,name);
        string[] files=[FileAt("old.mkv"),FileAt("test.mp4"),FileAt("other.webm"),FileAt("still.png")];
        WorkflowOutputs Start()=>new("video",[root.FullName]);
        try
        {
            File.WriteAllText(files[0],"existing");
            var run=Start();
            await Task.Delay(30,ct);
            File.AppendAllText(files[0],"modified");
            File.WriteAllText(files[3],"ignore");
            using (var writer = new FileStream(files[1],FileMode.CreateNew,FileAccess.Write,FileShare.Read))
            {
                writer.WriteByte(1);
                writer.Flush();
                await run.BeforeStopAsync(new Target(0,Environment.ProcessId,"fixture","fixture"),ct);
                if (OutputStamp.Read(files[1],true)!=null) throw new Exception("Output was still being written");
                writer.WriteByte(2);
            }
            var output=await run.ResolveAsync(ct);
            if (output.Path!=files[1] || !output.ProducerVerified) throw new Exception("Writer not matched to the new file");
            output.Verify();
            File.AppendAllText(files[1],"change");
            try { output.Verify(); throw new Exception("Changed output accepted"); }
            catch (InvalidOperationException) { }
            var unrelated=Start();
            await Task.Delay(30,ct);
            File.WriteAllText(files[2],"another");
            var unbound=await unrelated.ResolveAsync(ct);
            if (unbound.ProducerVerified) throw new Exception("Unverified producer was trusted");
            try { await run.ResolveAsync(ct); throw new Exception("Ambiguous file accepted"); }
            catch (InvalidOperationException) { }
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            try { await Start().ResolveAsync(cancel.Token); throw new Exception("Canceled file lookup completed"); }
            catch (OperationCanceledException) { }
        }
        finally
        {
            foreach (string path in files) File.Delete(path);
            root.Delete();
        }
    }
}
