using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services.Capture;

namespace Shiyin.Services;

/// <summary>認識的人（R85、R130）和「我的聲音」（R80、M§56）</summary>
public sealed partial class AppController
{
    public void RenamePerson(long id, string name) => Perform(null, () => Db.RenamePerson(id, name));

    /// <summary>人物頁的「用／不要用這場的聲音認他」（R130.4、M§104.3）：做完提示一行，不用確認</summary>
    public void SetMeetingVoice(long personId, Meeting meeting, bool on)
    {
        if (meeting.Id is not long meetingId) return;
        Perform(meetingId, () =>
        {
            Db.SetMeetingVoice(personId, meetingId, on);
            Notice?.Invoke(on ? L.F("之後會用「%@」的聲音認他", meeting.DisplayTitle) : L.F("之後不會用「%@」的聲音認他", meeting.DisplayTitle));
        });
    }
    public void DeletePerson(long id) => Perform(null, () => Db.DeletePerson(id));
    public void DeleteAllPeople() => Perform(null, Db.DeleteAllPeople);

    /// <summary>錄好的「我的聲音」算聲紋、存成「我」（R80、M§56）。回傳錯誤訊息，成功是 null</summary>
    public async Task<string?> EnrollVoice(string name, float[] samples)
    {
        try
        {
            // ConfigureAwait(false)：DEBUG 的控制通道在 UI 執行緒上等結果
            var embedding = await Task.Run(() => VoiceEnrollment.BestVoiceprint(Runner.DiarizeClip(samples))).ConfigureAwait(false);
            if (embedding is null) return L.T("沒聽清楚你的聲音：請在安靜的地方再錄一次，照著畫面上的文字唸完。");
            Db.EnrollVoiceprint(name, embedding);
            Changed?.Invoke(null);
            return null;
        }
        catch (Exception e)
        {
            Log.Error($"enroll voice failed: {e.GetType().Name}");
            return L.F("沒辦法算出聲音特徵：%@", e.Message);
        }
    }

    /// <summary>只刪那份聲紋，會議裡的名字照舊（R80.4）</summary>
    public void DeleteEnrollment() => Perform(null, Db.DeleteEnrollment);
}
