using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Shiyin.Localization;
using Shiyin.Notes;
using Shiyin.Services;

namespace Shiyin.App.Views;

/// <summary>
/// 改名時的「用這段聲音認得他」（R130.1、M§104.3，同 Mac 的 LearnVoiceToggle）：會議頁上方、逐字稿的說話者名字用。
/// 預設照這位說話者上次的選擇；取消就只改名字、不記這段聲音。聲紋功能打開、這位說話者的聲音能拿來認人（說話夠長、有聲紋）、
/// 名字不是空的或預設的「說話者 N」時才顯示（打字時跟著變）
/// </summary>
public sealed class LearnVoiceToggle
{
    readonly bool learnable;

    public CheckBox Box { get; }
    /// <summary>勾選加下面一行灰字說明</summary>
    public FrameworkElement View { get; }

    public LearnVoiceToggle(SpeakerVoiceState? voice)
    {
        learnable = voice is { Learnable: true };
        Box = new CheckBox { Content = L.T("用這段聲音認得他"), IsChecked = voice?.Learn ?? true, MinHeight = 0, Padding = new Thickness(8, 0, 0, 0) };
        var caption = Ui.Caption(L.T("之後的會議會自動認出他。這段聲音混了別人或收音很差時取消勾選。"));
        caption.Margin = new Thickness(28, 0, 0, 0);
        View = Ui.Column(2, Box, caption);
    }

    /// <summary>聲紋功能打開、名字不是空的或預設的「說話者 N」時才顯示（同 Mac 的 LearnVoiceToggle.shows）</summary>
    public static bool Shows(string name)
    {
        var trimmed = name.Trim();
        return AppHost.Current.Settings.Voiceprints && trimmed.Length > 0 && !SpeakerNames.IsDefault(trimmed);
    }

    public bool IsShown(string name) => learnable && Shows(name);

    /// <summary>輸入框的字變了：跟著顯示、收起</summary>
    public void Update(string name) => View.Visibility = IsShown(name) ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>存的時候：這位說話者的聲音能拿來認人時是勾選的值，不能時 null（照上次的選擇，同 Mac）</summary>
    public bool? Value => learnable ? Box.IsChecked == true : null;
}
