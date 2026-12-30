using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using static OpenSkydive.Native;

namespace OpenSkydive;

// A splash window can remain perfectly still and answer messages for many
// seconds. Re-resolve the registered app while launching, before activation,
// focus monitoring, accessibility inspection or model calls begin.
internal static class LauncherReady
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GetClassNameW(nint window, StringBuilder name, int length);
    [DllImport("user32.dll", ExactSpelling = true)]
    static extern nint SendMessageTimeoutW(nint window, uint message, nuint w, nint l, uint flags, uint timeout, out nuint result);

    internal static bool StartupSurface(string className, string title) =>
        className.Contains("splash", StringComparison.OrdinalIgnoreCase) ||
        Regex.IsMatch(title, @"(?i)^(?:(?:loading|starting|initializing)\b|正在启动|正在加载|正在初始化).*(?:\.{2,}|…)$");

    internal static bool Splash(Target target)
    {
        var name = new StringBuilder(256);
        GetClassNameW(target.Handle, name, name.Capacity);
        return StartupSurface(name.ToString(), target.Title);
    }

    // Ignore an explicit startup surface only if a working window has
    // appeared. Keeping a lone splash prevents starting a second instance.
    internal static List<Target> PreferWorking(List<Target> candidates)
    {
        if (candidates.Count <= 1) return candidates;
        var working = candidates.Where(w => !Splash(w)).ToList();
        return working.Count == 0 ? candidates : working;
    }

    internal sealed record Sample(Target Target, Box Bounds, bool Frameless);

    static Sample? Probe(Target? t)
    {
        if (t == null) return null;
        var h = t.Handle;
        if (Pid(h) != t.Pid || !IsWindowVisible(h) || !IsWindowEnabled(h) || Splash(t) ||
            !GetWindowRect(h, out var bounds) || bounds.Width < 8 || bounds.Height < 8) return null;
        // WM_NULL probes only the chosen UI thread. Bound it and ignore
        // replies from a window destroyed or replaced during the call.
        const uint abortIfHungAndErrorOnExit = 0x02 | 0x20;
        if (SendMessageTimeoutW(h, 0, 0, 0, abortIfHungAndErrorOnExit, 150, out _) == 0 ||
            Pid(h) != t.Pid || !GetWindowRect(h, out var after) || after != bounds) return null;
        const int frame = 0x00C00000 | 0x00040000 | 0x00010000; // caption, sizing border, maximize
        return new(t, bounds, !IsIconic(h) && (GetWindowLongW(h, -16) & frame) == 0);
    }

    internal sealed class Stability
    {
        Sample? prior;
        long since;
        internal bool Ready(Sample? sample, long now)
        {
            if (sample?.Target.Handle != prior?.Target.Handle || sample?.Target.Pid != prior?.Target.Pid ||
                sample?.Bounds != prior?.Bounds || sample?.Frameless != prior?.Frameless)
                since = now;
            prior = sample;
            return sample != null && now - since >= (sample.Frameless ? 1800 : 180);
        }
    }

    internal static async Task<Target> Wait(Func<Target?> find, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        var stability = new Stability();
        while (clock.ElapsedMilliseconds < 45000)
        {
            var sample = await Task.Run(() => Probe(find()), ct);
            ct.ThrowIfCancellationRequested();
            if (stability.Ready(sample, clock.ElapsedMilliseconds)) return sample!.Target;
            await Task.Delay(clock.ElapsedMilliseconds < 3000 ? 110 : 250, ct);
        }
        throw new InvalidOperationException(UiLang.Pick("应用启动后仍未找到可操作的主窗口，请检查启动提示。",
            "No responsive main window appeared. Check for a startup prompt."));
    }

    // An explicit existing-window choice is narrower than a fresh launch.
    // Only a splash may hand off to a single successor. Use the original
    // registration when available, otherwise restrict to that same process.
    internal static async Task<Target> Existing(Target target, CancellationToken ct, bool wasSplash = false,
        Func<Target?>? registeredLookup = null)
    {
        ct.ThrowIfCancellationRequested();
        var startup = wasSplash || Splash(target);
        Target Interactive(Target owner) => !IsWindowEnabled(owner.Handle) ? PopupTracker.FindModal(owner) ?? owner : owner;
        var initial = startup ? target : Interactive(target);
        if (!startup && await Task.Run(() => Probe(initial), ct) != null) return initial;
        if (startup && registeredLookup != null) return await Wait(registeredLookup, ct);
        Target? Find()
        {
            var windows = Native.Windows();
            if (!startup)
                return Interactive(WindowChoice.Match(windows, target) ?? throw new InvalidOperationException("原窗口已关闭，请重试。"));
            var candidates = PreferWorking(windows.Where(w => w.Pid == target.Pid &&
                w.Process.Equals(target.Process, StringComparison.OrdinalIgnoreCase)).ToList());
            return candidates.Count == 1 ? candidates[0] : null;
        }
        return await Wait(Find, ct);
    }
}
