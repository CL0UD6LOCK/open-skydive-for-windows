using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace OpenSkydive;

// A separate foreground practice window. The board is painted, with no
// automation properties, command channel or external representation of a game.
internal sealed class SnakeWindow : Window
{
    internal const string Caption = "贪吃蛇  ·  Neon Snake";
    internal SnakeWindow()
    {
        Title = Caption;
        Background = new SolidColorBrush(Color.FromRgb(14, 16, 32));
        Width = Math.Min(890, SystemParameters.WorkArea.Width * .88);
        Height = Math.Min(626, SystemParameters.WorkArea.Height * .86);
        MinWidth = 520;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var board = new Board { Focusable = true };
        Content = new Viewbox { Child = board };
        // Direct launches may have no focused WPF element until the first
        // mouse press. Route keys to the board on every keyboard-only return.
        ContentRendered += (_, _) => board.Focus();
        Activated += (_, _) => board.Focus();
        PreviewKeyDown += board.Input;
        Deactivated += (_, _) => board.FocusLost();
        Closed += (_, _) => board.Stop();
    }

    sealed class Board : FrameworkElement
    {
        const int Columns = 16, Rows = 12, Unit = 34, X = 30, Y = 100;
        const string Mint = "#83FAD2", White = "#F7F8FF", Muted = "#A1AAC6", Ink = "#10182A", Lilac = "#B9A1FF";
        static readonly (int x, int y)[] Vectors = [(1, 0), (0, 1), (-1, 0), (0, -1)];
        static readonly Rect[] Arrows = [new(754, 351, 56, 42), new(692, 351, 56, 42), new(630, 351, 56, 42), new(692, 303, 56, 42)];
        static readonly Rect Mode = new(606, 32, 228, 42), Action = new(620, 427, 200, 48), Reset = new(750, 520, 76, 32);
        enum Phase { Ready, Moving, Paused, Lost, Won }
        readonly List<(int x, int y)> snake = [];
        readonly Queue<int> turns = new();
        readonly DispatcherTimer clock = new();
        (int x, int y) fruit;
        int direction, best, moves;
        int Score => (snake.Count - 5) * 10;
        bool realtime = true;
        Phase phase;
        bool Finished => phase is Phase.Lost or Phase.Won;
        Point hover = new(-10, -10);
        public Board()
        {
            Width = 860;
            Height = 564;
            clock.Tick += (_, _) => Advance(turns.Count > 0 ? turns.Dequeue() : direction);
            StartOver();
        }
        void StartOver()
        {
            Stop();
            snake.Clear();
            snake.AddRange([(6, 5), (5, 5), (4, 5), (4, 6), (3, 6)]);
            direction = moves = 0;
            fruit = (Random.Shared.Next(9, 13), Random.Shared.Next(3, 9));
            phase = Phase.Ready;
            InvalidateVisual();
        }
        public void Stop() { clock.Stop(); turns.Clear(); }
        public void FocusLost()
        {
            if (realtime && phase == Phase.Moving) Toggle();
        }
        void Toggle()
        {
            if (Finished) { StartOver(); return; }
            if (phase == Phase.Moving)
            {
                Stop();
                phase = Phase.Paused;
            }
            else
            {
                phase = Phase.Moving;
                if (realtime) { SetSpeed(); clock.Start(); }
            }
            InvalidateVisual();
        }
        void SetSpeed() => clock.Interval = TimeSpan.FromMilliseconds(Math.Max(95, 260 - Score / 2));
        void ChangeMode(bool auto)
        {
            if (auto == realtime) return;
            Stop();
            realtime = auto;
            if (phase == Phase.Moving) phase = Phase.Ready;
            InvalidateVisual();
        }
        void Turn(int next)
        {
            if (Finished || phase == Phase.Paused) return;
            var heading = turns.Count == 0 ? direction : turns.Last();
            if ((next + 2) % 4 == heading) return;
            if (!realtime) { Advance(next); return; }
            if (phase == Phase.Ready)
            {
                Toggle();
                Advance(next);
            }
            else if (turns.Count < 2 && next != heading) turns.Enqueue(next);
        }
        void Advance(int next)
        {
            if (Finished || phase == Phase.Paused) return;
            var head = snake[0];
            var v = Vectors[next];
            var p = (x: head.x + v.x, y: head.y + v.y);
            bool eats = p == fruit;
            // The tail releases its cell on a normal move.
            if (p.x < 0 || p.x >= Columns || p.y < 0 || p.y >= Rows ||
                snake.Take(snake.Count - (eats ? 0 : 1)).Contains(p))
            {
                Stop();
                phase = Phase.Lost;
            }
            else
            {
                moves++;
                phase = Phase.Moving;
                direction = next;
                snake.Insert(0, p);
                if (!eats) snake.RemoveAt(snake.Count - 1);
                else
                {
                    best = Math.Max(best, Score);
                    SetSpeed();
                    var free = (from x in Enumerable.Range(0, Columns)
                                from y in Enumerable.Range(0, Rows)
                                where !snake.Contains((x, y)) select (x, y)).ToArray();
                    if (free.Length == 0) { Stop(); phase = Phase.Won; }
                    else fruit = free[Random.Shared.Next(free.Length)];
                }
            }
            InvalidateVisual();
        }
        public void Input(object sender, KeyEventArgs e)
        {
            e.Handled = true;
            if (e.IsRepeat || Keyboard.Modifiers != ModifierKeys.None) { e.Handled = false; return; }
            switch (e.Key)
            {
                case Key.D or Key.Right: Turn(0); break;
                case Key.S or Key.Down: Turn(1); break;
                case Key.A or Key.Left: Turn(2); break;
                case Key.W or Key.Up: Turn(3); break;
                case Key.Space or Key.Enter: Toggle(); break;
                case Key.R: StartOver(); break;
                case Key.Tab: ChangeMode(!realtime); break;
                default: e.Handled = false; break;
            }
        }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            Focus();
            var p = e.GetPosition(this);
            if (Mode.Contains(p)) ChangeMode(p.X > Mode.Left + Mode.Width / 2);
            else if (Action.Contains(p)) Toggle();
            else if (Reset.Contains(p)) StartOver();
            else for (int i = 0; i < 4; i++) if (Arrows[i].Contains(p)) Turn(i);
            e.Handled = true;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            hover = e.GetPosition(this);
            Cursor = Mode.Contains(hover) || Action.Contains(hover) || Reset.Contains(hover) ||
                Arrows.Any(a => a.Contains(hover)) ? Cursors.Hand : Cursors.Arrow;
            InvalidateVisual();
        }
        protected override void OnMouseLeave(MouseEventArgs e)
        {
            hover = new(-10, -10);
            InvalidateVisual();
        }

        readonly Dictionary<string, Brush> colors = [];
        Brush B(string hex)
        {
            if (!colors.TryGetValue(hex, out var brush))
            {
                brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
                brush.Freeze();
                colors.Add(hex, brush);
            }
            return brush;
        }
        static Point Center((int x, int y) cell) => new(X + (cell.x + .5) * Unit, Y + (cell.y + .5) * Unit);
        protected override void OnRender(DrawingContext d)
        {
            void Box(Rect r, double radius, string color, string? edge = null) =>
                d.DrawRoundedRectangle(B(color), edge == null ? null : new Pen(B(edge), 1), r, radius, radius);
            void Dot(Point center, double r, string color) => d.DrawEllipse(B(color), null, center, r, r);
            void Line(Point a, Point b, string color, double thickness) =>
                d.DrawLine(new Pen(B(color), thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, a, b);
            void Text(string s, double x, double y, double size, string color, bool bold = false, bool center = false, bool mono = false)
            {
                var font = new Typeface(new FontFamily(mono ? "Consolas" : "Segoe UI, Microsoft YaHei UI"),
                    FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
                var f = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, font, size, B(color),
                    VisualTreeHelper.GetDpi(this).PixelsPerDip);
                d.DrawText(f, new Point(center ? x - f.Width / 2 : x, y - f.Height / 2));
            }
            Box(new(0, 0, 860, 564), 0, "#0E1020");
            // Header and mode switch.
            Box(new(26, 29, 48, 48), 14, Mint);
            d.DrawGeometry(null, new Pen(B(Ink), 6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
                Geometry.Parse("M 40,64 H54 C65,64 65,53 54,53 H46 C35,53 35,42 46,42 H58"));
            Dot(new(59, 42), 5, Ink);
            Dot(new(60, 41), 1.6, Mint);
            Text("NEON SNAKE", 89, 42, 23, White, true);
            Text("贪吃蛇    /    OPEN SKYDIVE", 90, 68, 12, Muted, true);
            Box(Mode, 14, "#1B1F36", "#30344D");
            Box(new(610 + (realtime ? 110 : 0), 36, 110, 34), 10, Lilac);
            Text("单步", 665, 53, 15, realtime ? Muted : Ink, true, true);
            Text("实时", 775, 53, 15, realtime ? Ink : Muted, true, true);
            Box(new(X - 5, Y - 5, Columns * Unit + 10, Rows * Unit + 10), 15, "#171C32", "#404862");
            d.PushClip(new RectangleGeometry(new Rect(X, Y, Columns * Unit, Rows * Unit), 11, 11));
            for (int i = 0; i < Columns; i++)
                for (int j = 0; j < Rows; j++)
                {
                    Box(new(X + i * Unit, Y + j * Unit, Unit, Unit), 0, (i + j) % 2 == 0 ? "#1E243E" : "#1A2037");
                    if (i * j > 0) Dot(new(X + i * Unit, Y + j * Unit), 1.2, "#38405C");
                }
            if (phase != Phase.Won)
            {
                var a = Center(fruit);
                Dot(a, 22, "#13FF5877");
                Dot(a, 16, "#25FF5877");
                Dot(a, 11.5, "#FF5176");
                Dot(new(a.X - 3.8, a.Y - 3.5), 3, "#FFC6C9");
                Line(new(a.X, a.Y - 10), new(a.X + 5, a.Y - 15), Mint, 3.5);
            }
            for (int i = snake.Count - 1; i > 0; i--)
            {
                var a = Center(snake[i]);
                var b = Center(snake[i - 1]);
                Line(a, b, "#198BFFCA", 33);
                Line(a, b, i > 2 ? "#36BDAB" : "#51E4B2", 24);
                Dot(a, 4, "#45FFFFFF");
            }
            var h = Center(snake[0]);
            d.PushTransform(new RotateTransform(90 * direction, h.X, h.Y));
            Box(new(h.X - 14, h.Y - 14, 29, 28), 10, Mint);
            foreach (int sign in new[] { -1, 1 })
            {
                Dot(new(h.X + 6, h.Y + 6 * sign), 3.7, Ink);
                Dot(new(h.X + 7, h.Y + 6 * sign - 1), 1.2, White);
            }
            d.Pop();
            if (Finished || phase == Phase.Paused)
            {
                Box(new(X, Y, Columns * Unit, Rows * Unit), 0, "#BF0C0D1F");
                Text(Finished ? phase == Phase.Won ? "完美通关" : "本局结束" : "已暂停", 302, 282, 33, White, true, true);
                Text(Finished ? $"得分 {Score}   ·   按空格再来一局" : "按空格继续", 302, 329, 16, Mint, true, true);
            }
            d.Pop();
            Box(new(606, 95, 228, 418), 20, "#181C31", "#2C324D");
            Text("得分", 626, 126, 14, Muted);
            Text($"{Score:D3}", 623, 167, 48, Mint, true, mono: true);
            Text("本次最佳", 750, 126, 14, Muted);
            Text($"{best:D3}", 750, 167, 23, White, true, mono: true);
            Line(new(626, 204), new(814, 204), "#323950", 1);
            Text("步数", 626, 232, 14, Muted);
            Text($"{moves:D3}", 674, 232, 17, White, true, mono: true);
            Text("长度", 750, 232, 14, Muted);
            Text($"{snake.Count}", 797, 232, 17, White, true, mono: true);
            Text(realtime ? "方向键转弯，自动前进" : "每按一次方向键走一格", 720, 274, 14, Lilac, true, true);
            foreach (var (i, rect) in Arrows.Index())
            {
                var c = new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
                Box(rect, 11, rect.Contains(hover) ? "#485178" : "#2A304C", "#414967");
                d.PushTransform(new RotateTransform(90 * i, c.X, c.Y));
                Line(new(c.X - 8, c.Y), new(c.X + 8, c.Y), White, 2.4);
                foreach (int sign in new[] { -1, 1 }) Line(new(c.X + 8, c.Y), new(c.X + 1, c.Y + 7 * sign), White, 2.4);
                d.Pop();
            }
            var caption = Finished ? "再来一局" : phase == Phase.Paused ? "继续" : phase == Phase.Moving ? "暂停" : "开始游戏";
            Box(Action, 13, Action.Contains(hover) ? "#B7FFE7" : Mint);
            Text(caption, 720, 451, 17, Ink, true, true);
            Dot(new(34, 537), 4.5, Finished ? "#FF5176" : Mint);
            Text(Finished ? "已结束" : phase == Phase.Paused ? "暂停中" : phase == Phase.Ready ? "等待开始" : "进行中", 48, 537, 14, White, true);
            Text("W A S D  移动      空格  开始 / 暂停      Tab  切换模式", 165, 537, 13, Muted);
            Text("R  重开", 790, 537, 14, Reset.Contains(hover) ? White : Muted, true, true);
        }
    }
}
