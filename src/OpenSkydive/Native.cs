using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace OpenSkydive;

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)] internal record struct Pt(int X, int Y);
    [StructLayout(LayoutKind.Sequential)]
    internal record struct Box(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Right - Left;
        public int Height => Bottom - Top;
        public bool Contains(Pt p) => p.X >= Left && p.X < Right && p.Y >= Top && p.Y < Bottom;
        public Pt Center => new(Left + Width / 2, Top + Height / 2);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Keyboard
    {
        public ushort vk, scan;
        public uint flags, time;
        public nuint extra;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Mouse
    {
        public int x, y;
        public uint data, flags, time;
        public nuint extra;
    }
    [StructLayout(LayoutKind.Explicit)]
    struct Payload
    {
        [FieldOffset(0)] public Keyboard key;
        [FieldOffset(0)] public Mouse mouse;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Input
    {
        public uint type;
        public Payload payload;
    }
    internal delegate bool WindowFilter(nint h, nint param);
    [DllImport("user32.dll")] internal static extern bool EnumWindows(WindowFilter cb, nint p);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] internal static extern bool IsWindowEnabled(nint h);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] static extern bool PostWindowMessage(nint h, uint msg, nint w, nint l);
    internal static bool RequestWindowClose(nint h) => PostWindowMessage(h, 0x0010, 0, 0);
    [DllImport("user32.dll")] internal static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] internal static extern bool IsZoomed(nint h);
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public Box Screen, Work; public uint Flags; }
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    internal static bool FullScreen(nint hwnd)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(MonitorFromWindow(hwnd, 2), ref info))
            throw new InvalidOperationException("无法核实显示器范围，未切换全屏。");
        var b = Bounds(hwnd);
        return b == info.Screen;
    }
    internal static void ToggleFullScreen() => Send([K(0x7A, 0, 0), K(0x7A, 0, 2)]);
    internal static void ShowDesktopShortcut() => Send([K(0x5B,0,1), K(0x44,0,0), K(0x44,0,2), K(0x5B,0,3)]);
    // Target only the verified blank-document setup panel. A global Esc
    // would cancel the entire task through our emergency hotkey.
    internal static bool CancelSetup(Target panel, CancellationToken ct)
    {
        panel.Guard(ct);
        return LocalDocument.IsNewCanvas(Title(panel.Handle)) &&
            PostWindowMessage(panel.Handle, 0x100, 27, 0x10001) &&
            PostWindowMessage(panel.Handle, 0x101, 27, unchecked((int)0xC0010001));
    }
    internal static void OpenDocumentShortcut() => Send([K(17,0,0), K(79,0,0), K(79,0,2), K(17,0,2)]);
    internal static void NewDocumentShortcut() => Send([K(17, 0, 0), K(78, 0, 0), K(78, 0, 2), K(17, 0, 2)]);
    internal static void PasteShortcut() => Send([K(17, 0, 0), K(86, 0, 0), K(86, 0, 2), K(17, 0, 2)]);
    internal static Box VirtualScreen()
    {
        var x = GetSystemMetrics(76);
        var y = GetSystemMetrics(77);
        return new(x, y, x + GetSystemMetrics(78), y + GetSystemMetrics(79));
    }
    [DllImport("user32.dll")] internal static extern bool ShowWindowAsync(nint h, int cmd);
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(nint h);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [StructLayout(LayoutKind.Sequential)]
    struct LastInput { public uint Size, Time; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput info);
    internal static uint? InputStamp()
    {
        var info = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref info) ? info.Time : null;
    }
    [DllImport("user32.dll")] internal static extern nint GetAncestor(nint h, int flags);
    [DllImport("user32.dll")] internal static extern nint GetWindow(nint h, uint command);
    [DllImport("user32.dll")] internal static extern nint WindowFromPoint(Pt p);
    [DllImport("user32.dll")] internal static extern bool GetCursorPos(out Pt p);
    [DllImport("user32.dll")] internal static extern bool GetWindowRect(nint h, out Box r);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint h, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(nint h, StringBuilder sb, int len);
    [DllImport("user32.dll")] internal static extern int GetWindowLongW(nint h, int i);
    [StructLayout(LayoutKind.Sequential)]
    struct ThreadUi
    {
        public int Size, Flags;
        public nint Active, Focus, Capture, Menu, Move, Caret;
        public Box Rect;
    }
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref ThreadUi info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GetClassNameW(nint hwnd, StringBuilder name, int capacity);

    // Standard Win32 popups often have no GW_OWNER. Bind only the active
    // menu loop's own thread, not arbitrary windows sharing a process.
    internal static nint MenuOf(Target target)
    {
        var info = new ThreadUi { Size = Marshal.SizeOf<ThreadUi>() };
        var thread = GetWindowThreadProcessId(target.Handle, out var pid);
        if (thread == 0 || pid != target.Pid || !target.Active || !GetGUIThreadInfo(thread, ref info) ||
            (info.Flags & 0x04) == 0 || info.Active != target.Handle || info.Menu == 0 ||
            GetAncestor(info.Menu, 2) != target.Handle) return 0;
        nint menu = 0;
        EnumWindows((h, _) =>
        {
            if (GetWindowThreadProcessId(h, out var host) != thread || host != pid || !IsWindowVisible(h)) return true;
            var name = new StringBuilder(24);
            if (GetClassNameW(h, name, name.Capacity) == 0 || name.ToString() != "#32768") return true;
            menu = h;
            return false;
        }, 0);
        return menu;
    }
    // Cancel only the active native menu, never inject a global Esc
    // (it is the user's stop key) and never dismiss a modal dialog.
    internal static bool DismissMenu(Target target,nint menu)
    {
        var info = new ThreadUi { Size = Marshal.SizeOf<ThreadUi>() };
        var thread = GetWindowThreadProcessId(target.Handle,out _);
        return menu!=0 && GetGUIThreadInfo(thread,ref info) && info.Menu!=0 &&
            GetAncestor(info.Menu,2)==target.Handle && MenuOf(target)==menu &&
            PostWindowMessage(info.Menu,0x001F,0,0); // WM_CANCELMODE
    }

    internal static nint FocusOwner(nint hwnd)
    {
        var info = new ThreadUi { Size = Marshal.SizeOf<ThreadUi>() };
        var thread = GetWindowThreadProcessId(hwnd, out _);
        return thread != 0 && GetGUIThreadInfo(thread, ref info) && info.Active == hwnd &&
            info.Menu == 0 && (info.Flags & 0x1e) == 0 && info.Focus != 0 &&
            GetAncestor(info.Focus, 2) == hwnd && IsWindowEnabled(info.Focus) ? info.Focus : 0;
    }
    [DllImport("user32.dll")] internal static extern int SetWindowLongW(nint h, int i, int value);
    [DllImport("user32.dll")] internal static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int height, uint flags);
    [DllImport("user32.dll")] internal static extern bool RegisterHotKey(nint h, int id, uint mod, uint vk);
    [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(nint h, int id);
    [DllImport("user32.dll")] internal static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, Input[] data, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint h, int key, out int value, int size);

    internal static bool IsCloaked(nint h) => DwmGetWindowAttribute(h, 14, out var cloak, 4) == 0 && cloak != 0;
    internal static bool ShellCloaked(nint h) => DwmGetWindowAttribute(h, 14, out var cloak, 4) == 0 && cloak == 2;
    public static int Pid(nint h) { GetWindowThreadProcessId(h, out var pid); return pid; }
    public static string Title(nint h) { var s = new StringBuilder(512); GetWindowText(h, s, s.Capacity); return s.ToString(); }
    public static Box Bounds(nint h) => GetWindowRect(h, out var b) ? b : throw new InvalidOperationException("目标窗口已关闭。");
    internal static bool HasArea(nint h) => GetWindowRect(h, out var b) && b.Width > 0 && b.Height > 0;
    public static bool Hit(nint h, Pt p) => GetAncestor(WindowFromPoint(p), 2) == h;
    public static Pt Pointer() { GetCursorPos(out var p); return p; }
    public static bool Held(int vk) => GetAsyncKeyState(vk) < 0;
    public static bool ModifierHeld() => Held(0x11) || Held(0x12) || Held(0x10) || Held(0x5b) || Held(0x5c);
    public static void Overlay(nint hwnd) => SetWindowLongW(hwnd, -20, GetWindowLongW(hwnd, -20) | 0x08000000 | 0x80 | 0x20);
    public static List<Target> Windows()
    {
        List<Target> list = [];
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || (GetWindowLongW(hwnd, -20) & 0x80) != 0) return true;
            int pid = Pid(hwnd);
            if (pid == Environment.ProcessId || pid == 0 || IsCloaked(hwnd)) return true;
            var title = Title(hwnd);
            if (string.IsNullOrWhiteSpace(title) || title == "Program Manager") return true;
            try
            {
                using var proc = Process.GetProcessById(pid);
                var name = proc.ProcessName;
                if (Blocked.Contains(name)) return true;
                list.Add(new(hwnd, pid, name, title));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            return true;
        }, 0);
        return list;
    }
    public static bool IsBlocked(string name) => Blocked.Contains(name);
    static readonly HashSet<string> Blocked = new(StringComparer.OrdinalIgnoreCase){
        "powershell","pwsh","cmd","conhost","WindowsTerminal","regedit","taskmgr","CredentialUIBroker",
        "consent","LockApp","LogonUI","KeePass","KeePassXC","1Password","Bitwarden","mstsc","WindowsTerminalPreview"};
    static Input K(ushort vk, ushort ch, uint flags) => new() { type = 1, payload = new() { key = new() { vk = vk, scan = ch, flags = flags } } };
    static void Send(Input[] data)
    {
        if (SendInput((uint)data.Length, data, Marshal.SizeOf<Input>()) != data.Length)
            throw new InvalidOperationException("Windows 拒绝输入。请确认目标没有以管理员权限运行。");
    }
    public static void Text(string s)
    {
        List<Input> batch = [];
        foreach (char c in s)
        {
            batch.Add(K(0, c, 4)); batch.Add(K(0, c, 6));
        }
        Send(batch.ToArray());
    }
    public static readonly Dictionary<string, ushort> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["enter"] = 13,
        ["tab"] = 9,
        ["backspace"] = 8,
        ["space"] = 32,
        ["menu"] = 0x5D,
        ["left"] = 37,
        ["up"] = 38,
        ["right"] = 39,
        ["down"] = 40,
        ["home"] = 36,
        ["end"] = 35,
        ["ctrl+a"] = 65,
        ["ctrl+f"] = 70,
        ["ctrl+l"] = 76,
        ["ctrl+s"] = 83,
        ["ctrl+z"] = 90,
        ["ctrl+end"] = 35,
        ["ctrl+home"] = 36,
        ["numpad0"] = 96, ["numpad1"] = 97, ["numpad2"] = 98, ["numpad3"] = 99,
        ["numpad4"] = 100, ["numpad5"] = 101, ["numpad6"] = 102, ["numpad7"] = 103,
        ["numpad8"] = 104, ["numpad9"] = 105, ["numpad+"] = 107, ["numpad-"] = 109,
        ["numpad."] = 110,
        ["pagedown"] = 34,
        ["pageup"] = 33
    };
    [DllImport("user32.dll", EntryPoint="MapVirtualKeyW")]
    static extern uint MapVirtualKey(uint code, uint mode);

    // Browsers and 3D canvases may use physical key codes, not virtual keys.
    static Input MovementKey(ushort vk,uint flags) => K(0,(ushort)MapVirtualKey(vk,0),flags|8);

    // Each axis has its own release time. Cancelled or interrupted gestures leave no key pressed.
    internal static async Task HoldMovement(Movement move, Action check, CancellationToken ct)
    {
        if (!move.Valid) throw new ArgumentException(nameof(move));
        var pending = move.Keys.Select((name,i) => (vk: name.Length == 1 ? (ushort)char.ToUpperInvariant(name[0]) : Keys[name],
            flags:name.Length == 1 ? 0u : 1u, ms:i == 1 ? move.SecondMs ?? move.Ms : move.Ms)).ToList();
        ct.ThrowIfCancellationRequested();
        check();
        if (ModifierHeld() || pending.Any(p=>Held(p.vk))) throw new InvalidOperationException("检测到手动按键，已让出控制。");
        var watch=Stopwatch.StartNew();
        try
        {
            if (pending.Count>0) Send(pending.Select(p=>MovementKey(p.vk,p.flags)).ToArray());
            do
            {
                await Task.Delay(12,ct);
                check();
                for (int i=pending.Count-1; i>=0; i--)
                {
                    var p=pending[i];
                    if (watch.ElapsedMilliseconds < p.ms) continue;
                    Send([MovementKey(p.vk,p.flags|2)]);
                    pending.RemoveAt(i);
                }
            } while (pending.Count>0 || move.Keys.Length==0 && watch.ElapsedMilliseconds<move.Ms);
        }
        finally
        {
            if (pending.Count>0) Send(pending.Select(p=>MovementKey(p.vk,p.flags|2)).ToArray());
        }
    }

    internal static async Task HoldArrow(string name,int ms,Action check,CancellationToken ct)
    {
        if(name is not ("left" or "right" or "up" or "down") || ms is <1 or >200) throw new ArgumentException();
        ushort vk=Keys[name];
        check();
        if(Held(vk)) throw new InvalidOperationException("检测到手动按键，已让出控制。");
        var clock=Stopwatch.StartNew();
        Send([K(vk,0,1)]);
        try
        {
            while(clock.ElapsedMilliseconds<ms)
            {
                await Task.Delay(Math.Clamp(ms-(int)clock.ElapsedMilliseconds,1,12),ct);
                check();
            }
        }
        finally { Send([K(vk,0,3)]); }
    }
    // Single desktop editing chords. The browser, system shortcuts and
    // text entry have separate action paths. Never leave modifiers held.
    internal static bool EditingChord(string? name)
    {
        if (name == null || Keys.ContainsKey(name)) return false;
        var parts = name.ToLowerInvariant().Split('+');
        if (parts is not (["ctrl", _] or ["ctrl", "shift", _]) || parts[^1].Length != 1) return false;
        var key = parts[^1][0];
        return char.IsAsciiLetterOrDigit(key) && !"dopqswxvc".Contains(key);
    }

    internal static void PressEditingChord(string name)
    {
        if (!EditingChord(name)) throw new ArgumentException(nameof(name));
        ushort key = char.ToUpperInvariant(name[^1]);
        if (ModifierHeld() || Held(key)) throw new InvalidOperationException("检测到手动按键，已让出控制。");
        var shift = name.Count(c => c == '+') == 2;
        Send(shift
            ? [K(17,0,0), K(16,0,0), K(key,0,0), K(key,0,2), K(16,0,2), K(17,0,2)]
            : [K(17,0,0), K(key,0,0), K(key,0,2), K(17,0,2)]);
    }
    public static void Key(string name)
    {
        var vk = Keys[name];
        uint ext = vk is >= 33 and <= 40 or 0x5D ? 1u : 0u;
        if (name.StartsWith("ctrl+", StringComparison.OrdinalIgnoreCase))
            Send([K(17, 0, 0), K(vk, 0, ext), K(vk, 0, ext | 2), K(17, 0, 2)]);
        else Send([K(vk, 0, ext), K(vk, 0, ext | 2)]);
    }
    // Scoped to a verified outgoing draft. Do not expose Ctrl+Enter to
    // the general keyboard action list.
    internal static void SubmitDraft(string key)
    {
        if (key == "enter") Key("enter");
        else if (key == "ctrl+enter") Send([K(17,0,0), K(13,0,0), K(13,0,2), K(17,0,2)]);
        else throw new ArgumentOutOfRangeException(nameof(key));
    }
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    internal static void MouseInput(uint flags, Pt point = default)
    {
        int Axis(int value, int origin, int width) =>
            (int)Math.Clamp(((value - GetSystemMetrics(origin)) + 0.5) * 65536 / GetSystemMetrics(width), 0, 65535);
        var m = new Mouse { flags = flags };
        if (flags == 1)
        {
            m.flags |= 0xC000; // ABSOLUTE | VIRTUALDESK
            m.x = Axis(point.X, 76, 78);
            m.y = Axis(point.Y, 77, 79);
        }
        Send([new Input { type = 0, payload = new Payload { mouse = m } }]);
    }
#if DEVTOOLS
    internal static void TestEscape() => Send([K(27, 0, 0), K(27, 0, 2)]);
#endif
    internal static void Wheel(int delta) => Send([
        new Input { type = 0, payload = new Payload { mouse = new Mouse { flags = 0x800, data = unchecked((uint)delta) } } }
    ]);
    internal static void MouseClick(bool right) => Send([
        new Input { type = 0, payload = new Payload { mouse = new Mouse { flags = right ? 8u : 2u } } },
        new Input { type = 0, payload = new Payload { mouse = new Mouse { flags = right ? 16u : 4u } } }
    ]);
}

internal sealed class ForegroundChangedException() : InvalidOperationException("已停止，目标窗口失去焦点。");

// GetForegroundWindow can return NULL while Windows is switching activation.
// Only the cancellation timer can wait through that gap. Input always uses Guard.
internal sealed class ForegroundWatch
{
    long? missingSince;

    internal bool Lost(Target target, nint foreground, long now)
    {
        if (foreground == 0 && Native.Pid(target.Handle) == target.Pid &&
            Native.IsWindowVisible(target.Handle) && !Native.IsIconic(target.Handle))
        {
            missingSince ??= now;
            return now - missingSince.Value >= 150;
        }
        missingSince = null;
        return !target.IsForeground(foreground);
    }
}

internal record Target(nint Handle, int Pid, string Process, string Title)
{
    internal ShellDesktop? Shell { get; init; }
    // Use the product name for display when the window title is the short
    // form of its host process. Identity checks always use the HWND and PID.
    public string AppLabel => Shell != null || Title.Length is >= 2 and <= 40 && Process.StartsWith(Title, StringComparison.OrdinalIgnoreCase)
        ? Title : Process;
    public string Display => $"{Process}    ·    {Title}";
    internal bool IsForeground(nint foreground) => foreground == Handle && Native.Pid(Handle) == Pid && !Native.IsIconic(Handle);
    public bool Active => IsForeground(Native.GetForegroundWindow());
    public void Guard(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Native.Held(27)) throw new InvalidOperationException("按下了 Esc，已停止。");
        if (!Active) throw new ForegroundChangedException();
        if (Native.ModifierHeld() || Native.Held(1) || Native.Held(2)) throw new InvalidOperationException("检测到手动操作，已停止。");
    }
    // Only during initial panel/pointer setup, before the first action. Permit
    // one hand-back from our exact panel if no intervening input was observed.
    internal async Task CompleteHandoff(nint panel, uint? input, CancellationToken ct)
    {
        bool requested = false;
        for (int remaining = 9; remaining >= 0; remaining--)
        {
            await Task.Delay(16, ct);
            var current = Native.GetForegroundWindow();
            if (IsForeground(current)) { Guard(ct); return; }
            if (remaining == 0 || input == null || Native.InputStamp() != input || Native.Held(27) ||
                Native.ModifierHeld() || Native.Held(1) || Native.Held(2) ||
                Native.Pid(Handle) != Pid || Native.IsIconic(Handle) ||
                !Native.IsWindowVisible(Handle) || !Native.IsWindowEnabled(Handle)) break;
            if (current == 0) continue;
            if (current != panel || Native.Pid(current) != Environment.ProcessId) break;
            if (requested) continue;
            ct.ThrowIfCancellationRequested();
            if (Native.GetForegroundWindow() != panel || Native.InputStamp() != input) break;
            requested = true;
            Native.SetForegroundWindow(Handle);
        }
        throw new ForegroundChangedException();
    }
    public async Task Activate(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Native.Pid(Handle) != Pid) throw new InvalidOperationException("目标窗口已关闭，未切换到其他窗口。");
        var previous = Native.GetForegroundWindow();
        var input = Native.InputStamp();
        // Windows may activate the owning frame first when bringing a
        // dialog forward. Retry only for that exact, unique owned dialog.
        bool ExpectedForeground()
        {
            var current = Native.GetForegroundWindow();
            return current == previous || current != 0 && Native.Pid(current) == Pid &&
                Native.GetWindow(Handle, 4) == current &&
                PopupTracker.FindModal(this with { Handle=current })?.Handle == Handle;
        }
        bool CanRequest() => !ct.IsCancellationRequested && ExpectedForeground() &&
            Native.Pid(Handle) == Pid && Native.IsWindowEnabled(Handle) && Native.IsWindowVisible(Handle) &&
            !Native.Held(1) && !Native.Held(2) && !Native.Held(27) && !Native.ModifierHeld() &&
            input != null && Native.InputStamp() == input;
        if (Native.IsIconic(Handle) && CanRequest()) { Native.ShowWindowAsync(Handle, 9); await Task.Delay(160, ct); }
        if (!Active && CanRequest()) Native.SetForegroundWindow(Handle);
        for (int i = 0; i < 24; i++)
        {
            if (Active && !Native.ModifierHeld() && !Native.Held(1) && !Native.Held(2)) return;
            if (i is 4 or 9 && !Active && CanRequest())
            {
                // A frame can be ready before its renderer. On retry prefer
                // the window's own last focus, then a visible document surface.
                // A late UIA lookup must never take focus after our deadline.
                bool retry = i == 9;
                if (retry && Native.SetForegroundWindow(Handle)) continue;
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
                attempt.CancelAfter(retry ? 800 : 500);
                var token = attempt.Token;
                try
                {
                    await Task.Run(() =>
                    {
                        var root = AutomationElement.FromHandle(Handle);
                        var surface = root;
                        if (retry)
                        {
                            var owner = Native.FocusOwner(Handle);
                            if (owner != 0 && owner != Handle && Native.IsWindowVisible(owner))
                                surface = AutomationElement.FromHandle(owner);
                            else
                                surface = root.FindFirst(TreeScope.Descendants, new AndCondition(
                                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document),
                                    new PropertyCondition(AutomationElement.IsKeyboardFocusableProperty, true),
                                    new PropertyCondition(AutomationElement.IsOffscreenProperty, false))) ?? root;
                            if (!surface.Current.IsEnabled || surface.Current.IsPassword ||
                                owner != 0 && owner != Handle && Native.FocusOwner(Handle) != owner) return;
                        }
                        if (!token.IsCancellationRequested && CanRequest()) surface.SetFocus();
                    }, token).WaitAsync(token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                catch (Exception e) when (e is InvalidOperationException or ElementNotAvailableException
                    or ArgumentException or COMException) { }
            }
            await Task.Delay(45, ct);
        }
#if DEVTOOLS
        System.IO.File.AppendAllText("activation-trace.txt",
            $"stableWindow={Native.GetForegroundWindow()==previous} stableInput={Native.InputStamp()==input} enabled={Native.IsWindowEnabled(Handle)} ready={CanRequest()} focusOwner={Native.FocusOwner(Handle)!=0}\n");
#endif
        throw new InvalidOperationException("未能切到目标。请先打开该窗口，再唤出助手。");
    }
}
