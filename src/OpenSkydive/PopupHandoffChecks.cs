using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace OpenSkydive;

internal static partial class Acceptance
{
    [DllImport("user32.dll", EntryPoint = "EnableWindow")]
    static extern bool EnableTestWindow(nint hwnd, bool enabled);

    // Exercise live HWND changes in our own process. Some applications display
    // a modeless panel first and disable the owner only once the panel is ready.
    internal static async Task CheckModalHandoff(CancellationToken ct)
    {
        static bool Ready(nint h) => Native.IsWindowVisible(h) && !Native.IsCloaked(h) &&
            !Native.IsIconic(h) && Native.GetWindowRect(h, out var b) && b.Width > 0 && b.Height > 0;

        // Show() returns before DWM uncloaks the window. Wait for two
        // consecutive samples before taking a pre-click visibility snapshot.
        async Task<Target> Show(Window window, Target? owner = null)
        {
            window.Show();
            var h = new WindowInteropHelper(window).Handle;
            int stable = 0;
            for (int i = 0; i < 40; i++)
            {
                if (Ready(h) && (owner == null || PopupTracker.OwnedBy(h, owner)))
                {
                    if (++stable == 2) return new Target(h, Environment.ProcessId, "OpenSkydive.Win", window.Title);
                }
                else stable = 0;
                await Task.Delay(40, ct);
            }
            throw new InvalidOperationException($"测试窗口未稳定显示或归属有误：{window.Title}");
        }

        // Closing a WPF window can queue a second activation. Settle our
        // fixtures before starting the tracker's own time-limited observation.
        async Task Focus(Window window, Target target)
        {
            if (!target.Active) window.Activate();
            await Task.Delay(180, ct);
            if (!target.Active || !Ready(target.Handle)) await FocusTest(target, ct);
            if (!target.Active || !Ready(target.Handle) || !Native.IsWindowEnabled(target.Handle))
                throw new InvalidOperationException($"测试窗口未获得稳定焦点：{target.Title}");
        }
        var root = new Window { Title = "Owner", Width = 320, Height = 160 };
        var panel = new Window { Title = "Reused panel", Width = 260, Height = 140, ShowActivated = false };
        var other = new Window { Title = "Unrelated", Width = 220, Height = 120, ShowActivated = false };
        try
        {
            var owner = await Show(root);
            await FocusTest(owner, ct);
            panel.Owner = root;
            var panelTarget = await Show(panel, owner);
            var child = panelTarget.Handle;
            await Focus(root, owner);
            var tracker = new PopupTracker();
            tracker.BeforeClick(owner);
            var resumed = new PopupTracker();
            await Focus(panel, panelTarget);
            if (tracker.NewOwnedDialog(child, owner) ||
                PopupTracker.FindModal(owner) != null || resumed.BindExisting(panelTarget))
                throw new InvalidOperationException("原有面板仅激活时不应被接管。");

            // Simulate a toolkit which marks a dialog as modal via frame
            // styles but keeps the owner enabled throughout the interaction.
            int style = Native.GetWindowLongW(child, -16), ex = Native.GetWindowLongW(child, -20);
            Native.SetWindowLongW(child, -16, style | unchecked((int)0x80C00000));
            Native.SetWindowLongW(child, -20, ex | 1);
            try
            {
                await Focus(panel, panelTarget);
                var framed = new PopupTracker();
                if (!Native.IsWindowEnabled(owner.Handle) || PopupTracker.FindModal(owner)?.Handle != child ||
                    !tracker.NewOwnedDialog(child, owner) || !framed.BindExisting(panelTarget))
                    throw new InvalidOperationException("未识别已打开的带边框对话框。");
                framed.BeforeClick(panelTarget);
                panel.Hide();
                await Focus(root, owner);
                if (await framed.AfterClick(panelTarget, ct) != owner || framed.InPopup)
                    throw new InvalidOperationException("未从对话框返回启用中的主窗。");
            }
            finally
            {
                Native.SetWindowLongW(child, -16, style & ~0x10000000); // keep WS_VISIBLE clear after Hide()
                Native.SetWindowLongW(child, -20, ex);
            }
            if (await Show(panel, owner) != panelTarget)
                throw new InvalidOperationException("复用面板时窗口标识已改变。");
            await Focus(root, owner);
            tracker.BeforeClick(owner);
            await Focus(panel, panelTarget);
            var transition = tracker.AfterClick(owner, ct, "test");
            await Task.Delay(90, ct);
            EnableTestWindow(owner.Handle, false);
            var popup = await transition;
            if (popup == null || popup.Handle != child || tracker.Root != owner || tracker.Recipient != "test" ||
                !tracker.NewOwnedDialog(child, owner) || tracker.NewOwnedDialog(child, owner with { Pid = owner.Pid + 1 }))
                throw new InvalidOperationException("未跟随已切换为模态的面板，或窗口身份校验失败。");

            var stale = new PopupTracker();
            stale.BeforeClick(owner);
            if (stale.NewOwnedDialog(child, owner))
                throw new InvalidOperationException("操作前已禁用的父窗口不应作为本轮证据。");
            var unrelated = await Show(other);
            await Focus(other, unrelated);
            if (tracker.NewOwnedDialog(unrelated.Handle, owner) || tracker.NewOwnedDialog(child, owner) ||
                resumed.BindExisting(popup))
                throw new InvalidOperationException("模态期间不应接管无关窗口或后台面板。");
            if (PopupTracker.FindModal(owner) != popup || PopupTracker.FindModal(owner with { Pid = owner.Pid + 1 }) != null)
                throw new InvalidOperationException("在后台时应唯一定位同进程的自有弹窗。");
            var sibling = new Window { Owner = root, Width = 200, Height = 110, ShowActivated = false };
            await Show(sibling, owner);
            await Focus(panel, popup);
            if (PopupTracker.FindModal(owner) != null || resumed.BindExisting(popup))
                throw new InvalidOperationException("不可在多个已启用的同属面板之间猜测。");
            sibling.Close();

            // Start a fresh task inside a nested dialog. Both destinations
            // already existed before dispatch, and only the direct parent
            // may regain focus on each return.
            var nested = new Window { Owner = panel, Width = 180, Height = 100, ShowInTaskbar = false };
            var leaf = await Show(nested, popup);
            EnableTestWindow(child, false);
            await Focus(nested, leaf);
            if (PopupTracker.FindModal(owner) != leaf || PopupTracker.FindModal(popup) != leaf ||
                !resumed.BindExisting(leaf) || resumed.Root != owner || resumed.BindExisting(leaf))
                throw new InvalidOperationException("未绑定已有模态窗口的原始父链。");
            resumed.CheckParents(leaf);
            resumed.BeforeClick(leaf);
            EnableTestWindow(child, true);
            nested.Close();
            await Focus(panel, popup);
            if (await resumed.AfterClick(leaf, ct) != popup || resumed.Root != owner)
                throw new InvalidOperationException("未回到已有模态窗口的直接父窗口。");
            resumed.BeforeClick(popup);
            tracker.BeforeClick(popup);
            EnableTestWindow(owner.Handle, true);
            bool rejected = false;
            try { tracker.CheckParents(popup); }
            catch (InvalidOperationException) { rejected = true; }
            if (!rejected) throw new InvalidOperationException("模态关系失效后仍允许继续操作。");
            panel.Hide();
            await Focus(root, owner);
            if (await tracker.AfterClick(popup, ct) != owner || tracker.InPopup ||
                await resumed.AfterClick(popup, ct) != owner || resumed.InPopup || PopupTracker.FindModal(owner) != null)
                throw new InvalidOperationException("模态面板关闭后未返回父窗口。");
        }
        finally
        {
            var h = new WindowInteropHelper(root).Handle;
            if (h != 0) EnableTestWindow(h, true);
            other.Close();
            root.Close();
        }
    }
}
