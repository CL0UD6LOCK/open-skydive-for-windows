using Sample = OpenSkydive.FrameWatch.Sample;

namespace OpenSkydive;

internal static partial class Acceptance
{
    static void VisualChangeChecks()
    {
        static Sample Image(params int[] cells)
        {
            byte[] data = new byte[160 * 120 * 3];
            foreach (int cell in cells)
                for (int y = 0; y < 10; y++)
                    Array.Fill(data, (byte)190, ((cell / 16 * 10 + y) * 160 + cell % 16 * 10) * 3, 30);
            return new(160, 120, data);
        }
        var owner = new Target(100, 42, "Editor", "private");
        var start = new Snapshot(new(30, 40, 830, 640), [], "verified") { LocalFrame = Image() };
        VisualChanges Begin() => VisualChanges.Begin(owner, start, "drag") ?? throw new Exception("No visual observer");
        var changes = Begin();
        changes.Observe(Image(0));
        changes.Observe(Image(0, 191));
        var result = changes.Finish(owner, start with { LocalFrame = Image(191) });
        if (result is not { After:"drag", Samples:3, PeakPermille:10, CurrentPermille:5,
            Regions:[{ Area:[0, 0, 62, 83], FirstSample:1, LastSample:2 },
                     { Area:[937, 916, 1000, 1000], FirstSample:2, LastSample:3 }] } ||
            changes.Finish(owner, start) != null)
            throw new Exception("Lost the transient or confused it with the lasting change");
        var wait = VisualChanges.Begin(owner, start, "wait")!;
        wait.Observe(Image(20));
        if (wait.Finish(owner, start) is not { CurrentPermille:0, Regions:[{ LastSample:1 }] } ||
            Begin().Finish(owner, start) != null ||
            Begin().Finish(owner, start with { LocalFrame = Image(1, 3, 5, 7, 9) })?.Regions.Length != 4 ||
            Begin().Finish(owner, start with { LocalFrame = Image(Enumerable.Range(0, 192).ToArray()) })
                is not { PeakPermille:1000, Regions:[] })
            throw new Exception("Unexpected visual change summary or output size");
        foreach (var other in new[] { start with { Image = null }, start with { LocalFrame = null },
            start with { ControlsOnly = true }, start with { InPopup = true }, start with { Loading = true } })
        {
            var pending = Begin();
            pending.Observe(Image(1));
            if (VisualChanges.Begin(owner, other, "point") != null || pending.Finish(owner, other) != null ||
                pending.Finish(owner, start) != null) throw new Exception("Retained unverified visual feedback");
        }
        var final = start with { LocalFrame = Image(7) };
        var browser = owner with { Process = "msedge" };
        var page = start with { Location = new Uri("https://example.org/#one"),
            Page = new("example.org", "/", "", null), VisualDocument = "1" };
        if (VisualChanges.Begin(owner, start, "type") != null || VisualChanges.Begin(browser, start, "scroll") != null ||
            Begin().Finish(owner with { Handle = 101 }, final) != null ||
            Begin().Finish(owner with { Pid = 43 }, final) != null ||
            Begin().Finish(owner, final with { Bounds = new(0, 0, 800, 600) }) != null ||
            VisualChanges.Begin(browser, page, "scroll")!.Finish(browser, page with
                { VisualDocument = "2", LocalFrame = Image(1) }) != null ||
            VisualChanges.Begin(browser, page, "scroll")!.Finish(browser, page with
                { Location = new Uri("https://example.org/#two"), LocalFrame = Image(1) }) != null)
            throw new Exception("Visual changes crossed an action, window or page boundary");
        var resized = Begin();
        resized.Observe(Image(1));
        if (resized.Finish(owner, start with { LocalFrame = new(16, 12, new byte[16*12*3]) }) != null)
            throw new Exception("Resized visual samples compared");
    }
}
