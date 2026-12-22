using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.App;

/// <summary>
/// 就地改一條字的框和按鈕（會議頁的紀錄、人物頁的待辦共用，R100、R85.9，同 Mac 的 InlineItemEditor）：
/// 同彈窗的框、小一號（R106.4）；Enter 儲存、Esc 取消，空的時「儲存」不能按
/// </summary>
public static class InlineEditor
{
    public static FrameworkElement Build(string initial, MeetingLanguage language, Action<string> save, Action cancel)
    {
        var box = Sheet.Field(new TextBox
        {
            TextWrapping = TextWrapping.Wrap, Text = initial, FontSize = Ui.C(14), Language = Ui.ContentLanguage(language),
            PlaceholderText = L.T("這一條的內容"),
        }, compact: true);
        AutomationProperties.SetName(box, L.T("編輯這一條"));
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; save(box.Text); }
            else if (e.Key == Windows.System.VirtualKey.Escape) { e.Handled = true; cancel(); }
        };
        // 只有打開的那一次：整頁重畫時放回去的是同一個，那時使用者可能在別的地方打字
        var opened = false;
        box.Loaded += (_, _) =>
        {
            if (opened) return;
            opened = true;
            box.Focus(FocusState.Programmatic);
            box.SelectionStart = box.Text.Length;
        };
        var savePill = Sheet.Pill(L.T("儲存"), Sheet.Kind.Primary, compact: true, click: () => save(box.Text));
        savePill.IsEnabled = initial.Trim().Length > 0;
        box.TextChanged += (_, _) => savePill.IsEnabled = box.Text.Trim().Length > 0;
        var buttons = Ui.Row(8, Sheet.Pill(L.T("取消"), compact: true, click: cancel), savePill);
        var hint = Ui.Text(L.T("Enter 儲存、Esc 取消"), 12, color: Ui.Secondary);
        hint.VerticalAlignment = VerticalAlignment.Center;
        return Ui.Column(6, box, Ui.Bar(null, hint, buttons));
    }
}
