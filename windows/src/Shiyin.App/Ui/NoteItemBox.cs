using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Shiyin.Model;
using Shiyin.Services;

namespace Shiyin.App;

/// <summary>
/// 就地改一條紀錄的編輯框（<see cref="InlineEditor"/>），會議頁、人物頁各一個；正在改的那一條、打到一半的字是共用的（<see cref="NoteItemEditing"/>），
/// 在一頁打的到另一頁看得到。停 0.8 秒存成草稿（R20.6，同逐字稿、待確認）
/// </summary>
public sealed class NoteItemBox
{
    readonly Window window;
    readonly NoteItemEditing items;
    readonly string idPrefix;
    readonly DispatcherTimer save = new() { Interval = TimeSpan.FromMilliseconds(800) };
    TextBox? box;
    FrameworkElement? element;
    Border? holder;
    (string Theme, double Scale) look;
    /// <summary>上次對過的：是哪一次編輯、框裡的字、那時共用的字。框裡的變了是使用者打的，共用的變了是在另一頁改的、紀錄變了</summary>
    (int Id, string Typed, string Shared) seen;

    /// <param name="idPrefix">見 <see cref="InlineEditor.Build"/></param>
    public NoteItemBox(Window window, NoteItemEditing items, string idPrefix)
    {
        (this.window, this.items, this.idPrefix) = (window, items, idPrefix);
        save.Tick += (_, _) => Ui.Guard(Flush);
    }

    /// <summary>
    /// 放進重畫的那一頁。同一條重畫時是同一個框，打到一半、輸入法組字中的字都不動；換了深淺色、文字大小時照新的樣子重建，字帶過去
    /// </summary>
    public FrameworkElement Show(NoteItemEdit edit, MeetingLanguage language, Action<string> commit, Action cancel, Func<string?> returnTo)
    {
        Read();
        var now = (Ui.ThemeKey, Ui.ContentScale);
        var same = box is not null && seen.Id == edit.Id;
        // 剛按「編輯這一條」，或拆下來之前焦點就在框裡（背景時重建過、還沒還到的也算）：放回去之後焦點給它。使用者在別的地方打字時不搶
        var pending = box is not null ? Reuse.ForgetPendingFocus(box) : FocusState.Unfocused;
        var focus = items.TakeFocus() || (same && (pending != FocusState.Unfocused || box!.FocusState != FocusState.Unfocused));
        if (holder is not null) holder.Child = null;
        if (!same || look != now)
        {
            (element, box) = InlineEditor.Build(items.Text, language, commit, cancel, idPrefix, returnTo);
            box.SelectionStart = box.Text.Length;
            box.TextChanged += (_, _) => { if (Read()) { save.Stop(); save.Start(); } };
            look = now;
        }
        else Sync();
        seen = (edit.Id, box!.Text, items.Text);
        // 視窗在背景時（設定視窗改文字大小）不叫到前面，等回來再還（Reuse.RestoreFocusWhenPlaced）
        if (focus) Reuse.RestoreFocusWhenPlaced(window, box, FocusState.Programmatic);
        return holder = new Border { Child = element };
    }

    /// <summary>框裡剛打的字收進共用的那一份；TextChanged 之後才來，所以重畫、要存之前也先收一次。回傳有沒有新的</summary>
    bool Read()
    {
        if (box is null || items.Current?.Id != seen.Id || box.Text == seen.Typed) return false;
        items.Typed(box.Text);
        seen = (seen.Id, box.Text, items.Text);
        return true;
    }

    /// <summary>
    /// 共用的那一份在別處變了（在另一頁打的、那一條被改過而這裡還沒動）：框裡跟著換。人物頁打字中先不重畫（PersonPage.Show），
    /// 不換的話框裡還是舊的字，存的時候把新的蓋掉
    /// </summary>
    public void Sync()
    {
        if (box is null || items.Current?.Id != seen.Id || items.Text == seen.Shared) return;
        InlineEditor.SetText(box, items.Text);
        box.SelectionStart = box.Text.Length;
        seen = (seen.Id, box.Text, items.Text);
    }

    /// <summary>還沒存成草稿的現在存：換頁、換會議、結束拾音之前</summary>
    public void Flush()
    {
        if (!Read() && !save.IsEnabled) return;
        save.Stop();
        items.SaveDraft();
    }

    /// <summary>帶回改到一半的這一條、給焦點：又去改別條時，不帶回去的話「先儲存或取消」不知道在哪裡按（同逐字稿）</summary>
    public void BringBack()
    {
        if (box is not { } target) return;
        // 選單正在收、剛換了顯示方式：排好了才捲得過去、收得到焦點
        window.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => Ui.Guard(() =>
        {
            if (!target.IsLoaded) return;
            target.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5 });
            Reuse.Give(target, FocusState.Programmatic);
        }));
    }
}
