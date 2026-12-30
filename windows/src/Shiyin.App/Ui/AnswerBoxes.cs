using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Shiyin.App;

/// <summary>
/// 待確認的回答框（M§31.2、design-windows §11.100）：以題目為鍵，重畫時一直是同一個框，打到一半的字、游標、焦點都在；換了深淺色才重建，字帶過去。
/// 每次重畫都新建的話，前一題整理好了、改了說話者的名字，正在打的那一格就沒了；舊的框晚到的 TextChanged 還會照舊的題號寫到別題去
/// </summary>
public sealed class AnswerBoxes(Window window)
{
    sealed class Field(TextBox box, string theme)
    {
        public readonly TextBox Box = box;
        public readonly string Theme = theme;
        public Border? Holder;
        /// <summary>上次對過的：框裡的字、草稿那邊的字。框裡的變了是使用者打的，草稿的變了是別的地方改的（同 <see cref="NoteItemBox"/>）</summary>
        public string Typed = "", Shared = "";
        /// <summary>現在是第幾題由最後一次重畫給</summary>
        public required Func<string> Saved;
        public required Action<string> Changed;
    }

    readonly Dictionary<string, Field> fields = [];

    /// <summary>放進重畫的那一頁。saved：草稿裡現在的字；changed：使用者打了字</summary>
    public FrameworkElement Show(string key, string placeholder, Func<string> saved, Action<string> changed)
    {
        var old = fields.GetValueOrDefault(key);
        if (old is not null) Collect(old);
        // 拆下來之前焦點就在框裡（背景時重建過、還沒還到的也算）：放回去之後焦點給它
        var focused = old is not null && (Reuse.ForgetPendingFocus(old.Box) != FocusState.Unfocused || old.Box.FocusState != FocusState.Unfocused);
        if (old?.Holder is { } holder) holder.Child = null;
        var field = old;
        if (field is null || field.Theme != Ui.ThemeKey)
        {
            var box = Sheet.Field(new TextBox { Text = saved() }, compact: true);
            field = fields[key] = new Field(box, Ui.ThemeKey) { Saved = saved, Changed = changed, Typed = box.Text, Shared = box.Text };
            box.SelectionStart = box.Text.Length;
            var made = field;
            box.TextChanged += (_, _) => Ui.Guard(() =>
            {
                if (!Collect(made)) return;
                // 同一題在待確認那一頁、那一條下面的卡片都看得到：在一邊打，另一邊跟著
                foreach (var other in fields.Values) if (other.Box.IsLoaded) Refresh(other);
            });
        }
        (field.Saved, field.Changed) = (saved, changed);
        field.Box.PlaceholderText = placeholder;
        Refresh(field);
        if (focused) Reuse.RestoreFocusWhenPlaced(window, field.Box, FocusState.Programmatic);
        return field.Holder = new Border { Child = field.Box };
    }

    /// <summary>剛打的字收進草稿：TextChanged 之後才來，題號要變了、要存、要送出之前先收一次</summary>
    public void Collect()
    {
        foreach (var field in fields.Values) Collect(field);
    }

    static bool Collect(Field field)
    {
        if (field.Box.Text == field.Typed) return false;
        field.Changed(field.Box.Text);
        (field.Typed, field.Shared) = (field.Box.Text, field.Saved());
        return true;
    }

    /// <summary>草稿那邊變了才換框裡的字；框裡剛打、還沒收的先收</summary>
    static void Refresh(Field field)
    {
        Collect(field);
        var saved = field.Saved();
        if (saved != field.Shared && saved != field.Box.Text)
        {
            field.Box.Text = saved;
            field.Box.SelectionStart = saved.Length;
        }
        (field.Typed, field.Shared) = (field.Box.Text, saved);
    }

    /// <summary>換了會議</summary>
    public void Clear() => fields.Clear();
}
