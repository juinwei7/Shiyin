using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Shiyin.App.Views;
using Windows.System;

namespace Shiyin.App;

/// <summary>主視窗：編輯會議的覆蓋層（R107、M§81.5、design-windows §11.40），打開、關掉、還原成編輯前的樣子</summary>
public sealed partial class MainWindow
{
    // MARK: 編輯會議（R107、M§81.5、design-windows §11.40）

    readonly Grid editorLayer = new() { Visibility = Visibility.Collapsed };
    readonly Border editorCard = new()
    {
        CornerRadius = new CornerRadius(12), Padding = new Thickness(24), BorderThickness = new Thickness(1),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };
    MeetingEditView? editor;
    /// <summary>編輯畫面開著時有 Refresh 沒重建會議頁：關掉時補一次</summary>
    bool detailStale;
    /// <summary>編輯會議開著時改過文字大小：關掉時補做 Rescale</summary>
    bool rescalePending;

    /// <summary>打開的編輯畫面是哪一場（DEBUG 的 state editingMeeting）</summary>
    public long? EditingMeeting => editor?.MeetingId;

    void StyleEditorLayer()
    {
        editorLayer.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(Ui.IsDark ? (byte)140 : (byte)90, 0, 0, 0));
        editorCard.Background = Ui.HighContrast ? Ui.CardBackground : new SolidColorBrush(Ui.IsDark ? Ui.HexColor("#2B2B2B") : Microsoft.UI.Colors.White);
        // 對比主題：一圈字的顏色的框（卡片和變暗的主視窗都是深色，12% 的灰框分不出卡片的邊）
        editorCard.BorderBrush = Ui.HighContrast ? Ui.SystemBrush(Windows.UI.ViewManagement.UIElementType.WindowText) : SidebarLook.Gray(0.12);
    }

    /// <summary>開著編輯畫面時換了深淺色、對比主題：用同一份編輯狀態重建畫面（顏色是建的時候決定的），焦點給時間軸</summary>
    void RestyleEditor()
    {
        if (editor is not { } old) return;
        old.Closed -= CloseEditor;
        var view = old.Rebuilt();
        editor = view;
        view.Closed += CloseEditor;
        editorCard.Child = view.Host;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Ui.Guard(view.FocusTimeline));
    }

    /// <summary>
    /// 卡片的大小跟著視窗（同 Mac 的 sheet：寬 880 左右、最小 720×520、最大 1100×900），視窗小的時候留 16 的邊。
    /// 上下只留 24（左右 48）：150% 縮放的 1080p 筆電視窗內容只有 640 左右高，逐字稿要多一點地方
    /// </summary>
    void SizeEditorCard()
    {
        double w = editorLayer.ActualWidth, h = editorLayer.ActualHeight;
        if (w <= 0 || h <= 0) return;
        editorCard.Width = Math.Max(Math.Min(720, w - 32), Math.Min(1100, w - 96));
        editorCard.Height = Math.Max(Math.Min(520, h - 32), Math.Min(900, h - 48));
    }

    /// <summary>「編輯會議…」（右鍵、「⋯」、更多）：不能編輯時說原因；選到那場、停止播放、打開編輯畫面</summary>
    public void OpenEditor(long id)
    {
        if (editor is not null || !host.Controller.RequestEditMeeting(id)) return;
        if (State.Selection != id) State.Reveal(id);
        if (host.Player.IsPlaying) host.Player.Toggle();
        detailView.FlushDrafts();
        var view = new MeetingEditView(host, this, id);
        editor = view;
        view.Closed += CloseEditor;
        editorCard.Child = view.Host;
        StyleEditorLayer();
        editorLayer.Visibility = Visibility.Visible;
        SizeEditorCard();
        // 編輯畫面開著時主視窗的快捷鍵（Ctrl+Delete 移到垃圾桶、Ctrl+R 錄音…）不作用（同 Mac 的 sheet）
        foreach (var a in root.KeyboardAccelerators) a.IsEnabled = false;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Ui.Guard(view.FocusTimeline));
    }

    void CloseEditor()
    {
        if (editor is null) return;
        editor = null;
        editorLayer.Visibility = Visibility.Collapsed;
        editorCard.Child = null;
        foreach (var a in root.KeyboardAccelerators) a.IsEnabled = true;
        // 開著時沒重建的會議頁補一次（Refresh 開著時只更新側欄）
        if (detailStale)
        {
            detailStale = false;
            Refresh();
        }
        // 開著時改過文字大小：逐字稿、錄音畫面留著用的那幾段照新的大小重建
        if (rescalePending)
        {
            rescalePending = false;
            detailView.Rescale();
        }
        // 焦點回到會議列表選到的那一列（沒有就是列表）：覆蓋層收起來後焦點不會自己回來
        if (list.SelectedItem is { } selected && list.ContainerFromItem(selected) is ListViewItem row) row.Focus(FocusState.Programmatic);
        else list.Focus(FocusState.Programmatic);
    }

    /// <summary>「還原成編輯前的樣子…」（右鍵、「⋯」、更多）</summary>
    public Task ConfirmRestoreEdit(long id) => Dialogs.ConfirmRestoreEdit(this, id);
}
