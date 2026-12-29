using System.Windows;
using System.Windows.Interop;
namespace OpenSkydive;

public partial class Practice : Window
{
    int times;
    public Practice()
    {
        InitializeComponent();
        var work = SystemParameters.WorkArea;
        Left = work.Left + Math.Max(8, (work.Width - Width) / 2 - 160);
        Top = work.Top + Math.Max(8, (work.Height - Height) / 2);
        Loaded += (_, _) => { Activate(); Commit.Focus(); };
    }
    void Commit_Click(object sender, RoutedEventArgs e)
    {
        Result.Text = Entry.Text.Length == 0 ? "请先输入文字" : $"已确认 {++times} 次 · {Entry.Text}";
        Title = $"OpenSkydive · 练习场 · 已确认 {times} 次";
    }
    void Reset_Click(object sender, RoutedEventArgs e)
    {
        Entry.Clear(); Result.Text = "等待输入"; Title = "OpenSkydive · 练习场";
    }
}
