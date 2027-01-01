using System.Windows;
using System.Windows.Media;

namespace OpenSkydive;

internal partial class MemoryWindow : Window
{
    readonly UserMemory memory;
    readonly HashSet<string> removed=[];
    internal MemoryWindow(UserMemory memory)
    {
        InitializeComponent();
        this.memory = memory;
        EnabledBox.IsChecked = memory.Data.Enabled;
        var library=SkillLibrary.Local;
        var store=library.Current;
        Learn.Content=UiLang.Pick("跨任务学习与复用技能","Learn and reuse skills across tasks");
        Learn.IsChecked=store.Enabled;
        Explanation.Text=library.ReadFailed?UiLang.Pick("技能库读取失败，已保护原文件。","Skill library unavailable. Original preserved."):
            UiLang.Pick("启用记忆后生效。技能在本机加密保存，相关步骤模板会提供给模型。✓ 已验证  × 未命中。连续两次未命中会停止推荐。",
                "Requires memory. Skills are encrypted locally. Relevant templates go to the model. ✓ Verified  × Missed. Two successive misses suspend suggestions.");
        RemoveCode.Content=UiLang.Pick("移除所选","Remove selected");
        foreach(var entry in store.Entries) Codes.Items.Add(entry);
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
    void RemoveSkill(object sender,RoutedEventArgs e)
    {
        foreach(var item in Codes.SelectedItems.Cast<SkillEntry>().ToArray())
        {
            removed.Add(item.Code.Id);
            Codes.Items.Remove(item);
        }
    }
    void Save(object sender, RoutedEventArgs e)
    {
        try
        {
            memory.Save(EnabledBox.IsChecked == true, Editor.Text.Split('\n'));
            var lib=SkillLibrary.Local;
            if((lib.Current.Enabled!=(Learn.IsChecked==true) || removed.Count>0) &&
                !lib.Configure(Learn.IsChecked==true,removed))
                throw new InvalidOperationException(UiLang.Pick("偏好已保存，技能库未能写入。","Notes saved. Could not update skills."));
            DialogResult = true;
        }
        catch (Exception ex) { Info.Foreground = Brushes.Firebrick; Info.Text = ex.Message; }
    }
}
