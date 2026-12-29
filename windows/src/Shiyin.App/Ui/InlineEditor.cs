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
    /// <summary>焦點、重畫時留著打到一半的字：<see cref="NoteItemBox"/></summary>
    /// <param name="idPrefix">「取消」「儲存」重建後認得出是同一顆（<see cref="Reuse.Same{T}"/>）：同一個視窗裡每一處不同</param>
    /// <param name="returnTo">關掉（存了、取消了）時焦點在框、按鈕上的話，改給哪一顆（那一條的「⋯」的 id，關掉的當下才問）；
    /// 不然拆掉框後焦點跑到「播放」（design-windows §11.91）</param>
    public static (FrameworkElement Root, TextBox Box) Build(string initial, MeetingLanguage language, Action<string> save, Action cancel,
        string idPrefix, Func<string?>? returnTo = null)
    {
        var box = Sheet.Field(SetText(new TextBox
        {
            TextWrapping = TextWrapping.Wrap, FontSize = Ui.C(14), Language = Ui.ContentLanguage(language), PlaceholderText = L.T("這一條的內容"),
        }, initial), compact: true);
        AutomationProperties.SetName(box, L.T("編輯這一條"));
        FrameworkElement? root = null;
        void Leave(Action act, FocusState how)
        {
            if (root is null) act();
            else Reuse.LeaveTo(root, returnTo?.Invoke(), how, act);
        }
        // 有換行的框自己會收 Enter（再換一行），要在它之前攔
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            if (box.Text.Trim().Length > 0) Leave(() => save(box.Text), FocusState.Keyboard);
        };
        Button savePill = null!, cancelPill = null!;
        savePill = Reuse.Same(Sheet.Pill(L.T("儲存"), Sheet.Kind.Primary, compact: true, click: () => Leave(() => save(box.Text), How(savePill))), idPrefix + ".save");
        savePill.IsEnabled = initial.Trim().Length > 0;
        box.TextChanged += (_, _) => savePill.IsEnabled = box.Text.Trim().Length > 0;
        cancelPill = Reuse.Same(Sheet.Pill(L.T("取消"), compact: true, click: () => Leave(cancel, How(cancelPill))), idPrefix + ".cancel");
        var buttons = Ui.Row(8, cancelPill, savePill);
        var hint = Ui.Text(L.T("Enter 儲存、Esc 取消"), 12, color: Ui.Secondary);
        hint.VerticalAlignment = VerticalAlignment.Center;
        root = EscapeCancels(Ui.Column(6, box, Ui.Bar(null, hint, buttons)), () => Leave(cancel, FocusState.Keyboard));
        return (root, box);
    }

    /// <summary>
    /// 一條紀錄的字放進框裡：單行的 TextBox 設 Text 時只留第一行，原本就有換行的（在 Mac 打的、整理工具寫的）存了後面的就不見了，所以有換行的改成多行
    /// </summary>
    public static TextBox SetText(TextBox box, string text)
    {
        if (text.Contains('\n')) box.AcceptsReturn = true;
        box.Text = text;
        return box;
    }

    /// <summary>Esc 取消：接在整個編輯框上，焦點 Tab 到「取消」「儲存」時也有效（只接在輸入框上的話，那時按了沒反應、框一直開著）</summary>
    public static T EscapeCancels<T>(T editor, Action cancel) where T : FrameworkElement
    {
        editor.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Escape) return;
            e.Handled = true;
            cancel();
        };
        return editor;
    }

    /// <summary>
    /// 按鈕是用滑鼠還是鍵盤（Tab 過去按空白鍵、Enter）按的：焦點還回去時照這個（鍵盤的話焦點框照樣在）。滑鼠按下時一定會變成 Pointer，
    /// 其他的（螢幕閱讀器用程式給焦點）都算鍵盤
    /// </summary>
    public static FocusState How(Control button) => button.FocusState == FocusState.Pointer ? FocusState.Pointer : FocusState.Keyboard;
}
