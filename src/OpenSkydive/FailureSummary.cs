using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace OpenSkydive;

// Retain one local diagnostic. Never serialize an exception, a task, a
// control or a snapshot: all four may contain private text and filenames.
internal static class FailureSummary
{
    internal static string Format(Exception error, Agent agent, int completed, int phases, long elapsedMs)
    {
        var cause=error.GetBaseException();
        var assembly=typeof(Agent).Assembly;
        var sites=new StackTrace(cause,false).GetFrames()
            .Select(frame=>frame.GetMethod())
            .Where(method=>method?.DeclaringType?.Assembly==assembly)
            .Take(4).Select(method=>method!.DeclaringType!.Name+"."+method.Name);
        return JsonSerializer.Serialize(new {
            version=assembly.GetName().Version?.ToString(3), utc=DateTime.UtcNow,
            completed, phases, elapsedMs, actions=agent.Count, observations=agent.VisualRounds,
            binding=cause.Data["binding"] as string, bindingPhase=cause.Data["phase"] as int?,
            calls=agent.ModelCalls, cause=cause.GetType().Name,
            delivery=((error as DeliveryException)?.Reason ?? (cause as DeliveryException)?.Reason ??
                agent.LastWorker?.AttachmentStage ?? agent.AttachmentStage)?.ToString(), sites
        });
    }

    internal static void Record(Exception error, Agent agent, int completed, int phases, long elapsedMs)
    {
        try
        {
            var folder=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(folder)) return;
            var dir=Directory.CreateDirectory(Path.Combine(folder,"OpenSkydive.Win"));
            File.WriteAllText(Path.Combine(dir.FullName,"last-failure.json"),Format(error,agent,completed,phases,elapsedMs));
        }
        catch (Exception) { /* Diagnostics must never replace the original failure. */ }
    }
}
