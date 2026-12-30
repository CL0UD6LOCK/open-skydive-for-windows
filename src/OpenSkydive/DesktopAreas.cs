using System.Runtime.InteropServices;
using System.Text;
using static OpenSkydive.Native;

namespace OpenSkydive;

internal static class DesktopAreas
{
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public Box Screen, Work; public uint Flags; }
    delegate bool MonitorFilter(nint monitor, nint dc, nint rect, nint data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorFilter filter, nint data);
    [DllImport("user32.dll")] static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GetClassNameW(nint hwnd, StringBuilder name, int capacity);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint hwnd, int key, out Box box, int size);

    static Box Clip(Box a, Box b) => new(Math.Max(a.Left, b.Left), Math.Max(a.Top, b.Top),
        Math.Min(a.Right, b.Right), Math.Min(a.Bottom, b.Bottom));

    // Keep all four possible strips, including narrow gaps between snapped windows.
    static IEnumerable<Box> Subtract(Box area, Box window)
    {
        var cut = Clip(area, window);
        if (cut.Width <= 0 || cut.Height <= 0) { yield return area; yield break; }
        if (area.Top < cut.Top) yield return area with { Bottom = cut.Top };
        if (area.Bottom > cut.Bottom) yield return area with { Top = cut.Bottom };
        if (area.Left < cut.Left) yield return new(area.Left, cut.Top, cut.Left, cut.Bottom);
        if (area.Right > cut.Right) yield return new(cut.Right, cut.Top, area.Right, cut.Bottom);
    }

    static (List<Box> Work, List<Box> Free, bool Complete) Scan(Target desktop, Box bounds)
    {
        List<Box> work = [];
        bool known = true;
        bool enumerated = EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfoW(monitor, ref info)) { known = false; return true; }
            var area = Clip(bounds, info.Work);
            if (area.Width > 0 && area.Height > 0) work.Add(area);
            return true;
        }, 0);

        List<Box> free = [..work];
        bool reachedDesktop = false;
        EnumWindows((h, _) =>
        {
            if (h == desktop.Handle) { reachedDesktop = Pid(h) == desktop.Pid; return false; }
            if (free.Count == 0 || !IsWindowVisible(h) || IsIconic(h) || Pid(h) == Environment.ProcessId) return true;
            const int toolWindow = 0x80, transparent = 0x20, noActivate = 0x08000000;
            if ((GetWindowLongW(h, -20) & (toolWindow | transparent | noActivate)) != 0 || IsCloaked(h)) return true;
            var name = new StringBuilder(64);
            if (GetClassNameW(h, name, name.Capacity) == 0 ||
                name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;
            // DWMWA_EXTENDED_FRAME_BOUNDS excludes invisible resize margins.
            if (DwmGetWindowAttribute(h, 9, out var frame, Marshal.SizeOf<Box>()) == 0)
                free = free.SelectMany(area => Subtract(area, frame)).ToList();
            return true;
        }, 0);
        return (work, free, enumerated && known && work.Count > 0 && reachedDesktop);
    }

    static IEnumerable<Pt> Samples(List<Box> areas)
    {
        var ordered = areas.OrderByDescending(a => (long)a.Width * a.Height).Take(48).ToArray();
        int[] offsets = [50, 24, 79, 8, 66, 92, 38];
        // Visit every centre first. Vary both axes before revisiting a row of icons.
        for (int row = 0; row < offsets.Length; row++)
        for (int i = 0; i < offsets.Length; i++)
        foreach (var area in ordered)
            yield return new(area.Left + area.Width * offsets[i] / 100,
                area.Top + area.Height * offsets[(i + row) % offsets.Length] / 100);
    }

    internal static IEnumerable<Pt> Candidates(Target desktop, Box bounds)
    {
        var (work, free, _) = Scan(desktop, bounds);
        // A shaped window may expose desktop pixels inside its bounding box.
        // The caller still has to check the actual HWND and icon at each point.
        return Samples(free).Concat(Samples(work)).Distinct().Take(48);
    }

    internal static bool Covered(Target desktop, Box bounds)
    {
        var (work, free, complete) = Scan(desktop, bounds);
        // Show Desktop is a toggle. Lack of an icon-free spot or incomplete
        // enumeration must never be taken as evidence that windows cover it.
        return complete && free.Count == 0 && !Samples(work).Take(48).Any(p => Hit(desktop.Handle, p));
    }
}
