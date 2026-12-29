using System.Windows;
using System.Windows.Media;

namespace OpenSkydive;

internal partial class MemoryWindow : Window
{
    readonly UserMemory memory;
    internal MemoryWindow(UserMemory memory)
    {
        InitializeComponent();
        this.memory = memory;
        EnabledBox.IsChecked = memory.Data.Enabled;
        Editor.Text = string.Join(Environment.NewLine, memory.Data.Notes);
        Changed(null, null);
        if (memory.ReadFailed) Info.Text = UiLang.Pick("已有文件无法解密，已禁止覆盖。", "Cannot decrypt memory. Saving is disabled.");
    }
    void Changed(object? sender, RoutedEventArgs? e)
    {
        if (Info == null) return;
        Example.Visibility = Editor.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Info.Foreground = Brushes.SlateGray;
        Info.Text = $"{Editor.Text.Split('\n').Count(s => s.Trim().Length > 0)} / 32" + UiLang.Pick(" 条   ·   保存后生效，新对话会保留。","   ·   Save to apply across chats.");
    }
    void Clear(object sender, RoutedEventArgs e) => Editor.Clear();
    void Save(object sender, RoutedEventArgs e)
    {
        try
        {
            memory.Save(EnabledBox.IsChecked == true, Editor.Text.Split('\n'));
            DialogResult = true;
        }
        catch (Exception ex) { Info.Foreground = Brushes.Firebrick; Info.Text = ex.Message; }
    }
}
