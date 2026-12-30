using static OpenSkydive.Native;

namespace OpenSkydive;

internal static class HoverInput
{
    // The dispatch worker inherits the run's session via ExecutionContext.
    // Keep the hardware pointer in place for the next observation and action.
    static readonly AsyncLocal<Session?> Current = new();
    internal static IDisposable BeginSession() => Current.Value = new Session(Current.Value);

    internal static void CheckTakeover() => Current.Value?.CheckTakeover();

    sealed class Session(Session? parent) : IDisposable
    {
        readonly object gate = new();
        bool closed;
        (Target Target, Pt Original, Pt Last)? parked;

        public void CheckTakeover()
        {
            lock (gate)
            {
                if (parked is not { } p || GetCursorPos(out var cursor) && cursor == p.Last) return;
                parked = null;
                throw new InvalidOperationException(UiLang.Pick("检测到手动移动鼠标，已停止。", "Mouse moved manually. Stopped."));
            }
        }

        public void Park(Target target, Pt point, Pt before, Action dispatch)
        {
            lock (gate)
            {
                if (closed) throw new OperationCanceledException();
                if (parked is { } previous && previous.Last != before)
                {
                    parked = null;
                    throw new InvalidOperationException("检测到手动移动鼠标，已停止。");
                }
                dispatch();
                MouseInput(1, point);
                parked = (target, parked?.Original ?? before, point);
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (closed) return;
                closed = true;
                Current.Value = parent;
                if (parked is not { } p || !p.Target.Active || ButtonsHeld() || ModifierHeld() ||
                    !GetCursorPos(out var now) || now != p.Last || now == p.Original) return;
                MouseInput(1, p.Original);
            }
        }
    }

    static bool ButtonsHeld() => Held(1) || Held(2) || Held(4) || Held(5) || Held(6);

    internal static async Task Move(Target t, ControlRef? item, Snapshot view, Pt point, bool systemMouse,
        Action commit, CancellationToken ct)
    {
        t.Guard(ct);
        // Hit-test the real child HWND (including embedded renderers) and
        // convert to *its* client coordinates, never those of the outer frame.
        var h = WindowFromPoint(point);
        bool OnTarget() => item?.Menu is { } menu
            ? menu.Hit(t,point)
            : view.Bounds.Contains(point) && GetAncestor(h, 2) == t.Handle;
        if (h == 0 || !OnTarget() || Bounds(t.Handle) != view.Bounds) throw new ObscuredTargetException();
        var local = WindowImage.ClientPoint(h, point);
        if (!GetCursorPos(out var before) && systemMouse) throw new MovedPointException();
        if (item == null) Desktop.CheckPixel(t, point, ct);
        else Desktop.CheckPointerTarget(t, item, point, ct);

        void Dispatch()
        {
            t.Guard(ct);
            if (WindowFromPoint(point) != h || !OnTarget() ||
                Bounds(t.Handle) != view.Bounds || WindowImage.ClientPoint(h, point) != local)
                throw new MovedPointException();
            if (ButtonsHeld() || systemMouse && (!GetCursorPos(out var now) || now != before))
                throw new InvalidOperationException("检测到手动操作，已停止。");
            commit();
        }

        if (systemMouse)
        {
            var session = Current.Value ?? throw new InvalidOperationException("系统鼠标悬停需要任务会话。");
            session.Park(t, point, before, Dispatch);
        }
        else
        {
            void PostMove(Pt client)
            {
                var packed = (nint)((client.Y << 16) | (client.X & 65535));
                if (!WindowImage.PostMessageW(h, 0x0200, 0, packed))
                    throw new TargetUnavailableException("应用未接受鼠标悬停消息。");
            }
            // Some renderers distinguish entering a control from moving
            // within it. Only approach through a verified part of that same
            // control. An unlabelled visual point has no such safe margin.
            Pt? approach = null;
            var near = new Pt(point.X - 3, point.Y);
            if (item != null && item.Rect.Contains(near) && local.X >= 3 && WindowFromPoint(near) == h)
            {
                try
                {
                    Desktop.CheckPointerTarget(t, item, near, ct);
                    approach = WindowImage.ClientPoint(h, near);
                }
                catch (TargetUnavailableException) { }
            }
            Dispatch();
            if (approach is { } start && WindowFromPoint(near) == h)
            {
                PostMove(start);
                await Task.Delay(30, ct).ConfigureAwait(false);
                t.Guard(ct);
                // A popup may already have opened. Don't chase or re-enter it.
                if (ButtonsHeld() || Pointer() != before || WindowFromPoint(point) != h ||
                    !OnTarget() || Bounds(t.Handle) != view.Bounds ||
                    WindowImage.ClientPoint(h, point) != local) return;
            }
            PostMove(local);
            // Let hover styles and delayed menus settle before the outer
            // loop hides the overlay, which can itself trigger a new hit test.
            await Task.Delay(270, ct).ConfigureAwait(false);
        }
    }
}
