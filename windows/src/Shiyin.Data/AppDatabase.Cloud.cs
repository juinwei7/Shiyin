using Shiyin.Model;

namespace Shiyin.Data;

/// <summary>
/// 雲端紀錄的本機資料（M§117.2、R144，同 Mac 的 AppDatabase+Cloud）：哪場存到哪個帳號、雲端的 id 和版本、要不要上傳（trigger 標的 cloud_dirty）、
/// 衝突、錄音
/// </summary>
public sealed partial class AppDatabase
{
    public sealed record CloudState(string Account, string? EnabledAt, string? Cursor, int FoldersRevision, string? FoldersSynced)
    {
        public bool Enabled => EnabledAt is not null;
    }

    /// <summary>一場會議的同步狀態</summary>
    /// <param name="Dirty">0 已同步、1 改過要上傳、2 上傳中</param>
    /// <param name="Conflict">衝突時雲端的版本（雲端刪掉了是 -1）</param>
    public sealed record CloudMeeting(long Id, string? Account, string? CloudId, int? Revision, int Dirty, int? Conflict, string? AudioSha, string? AudioLocal)
    {
        public bool Synced => !string.IsNullOrEmpty(Account) && Revision is not null;
        public bool AudioPending => AudioLocal == CloudAudioPending;
    }

    public const string CloudAudioPending = "pending";

    const string CloudColumns = "id, cloud_account, cloud_id, cloud_revision, cloud_dirty, cloud_conflict, cloud_audio_sha, cloud_audio_local";

    static CloudMeeting ToCloudMeeting(Row r) => new(r.Long("id"), r.StrOrNull("cloud_account"), r.StrOrNull("cloud_id"), r.IntOrNull("cloud_revision"),
        r.Int("cloud_dirty"), r.IntOrNull("cloud_conflict"), r.StrOrNull("cloud_audio_sha"), r.StrOrNull("cloud_audio_local"));

    // MARK: 帳號的狀態

    public CloudState? CloudStateOf(string account) => Read(db =>
        db.QueryOne("SELECT * FROM cloud_state WHERE account = ?", account) is { } r
            ? new CloudState(r.Str("account"), r.StrOrNull("enabled_at"), r.StrOrNull("cursor"), r.Int("folders_revision"), r.StrOrNull("folders_synced"))
            : null);

    /// <summary>打開（R144.1）：since 是「這個時間以後建的會議才存上去」（只存之後的）；全部存上去是 null（從頭）</summary>
    public void EnableCloud(string account, string? since) => Write(db => db.Execute("""
        INSERT INTO cloud_state (account, enabled_at) VALUES (?, ?)
        ON CONFLICT(account) DO UPDATE SET enabled_at = excluded.enabled_at
        """, account, since ?? "0000"));

    /// <summary>關掉（R144.8）：不再同步；這台的會議、雲端上的都留著，再打開時接著同步</summary>
    public void DisableCloud(string account) => Write(db => db.Execute("UPDATE cloud_state SET enabled_at = NULL WHERE account = ?", account));

    /// <summary>雲端上的全部刪掉了：這台的會議不再算這個帳號的（要再存上去重新打開）</summary>
    public void ForgetCloud(string account) => Write(db =>
    {
        db.Execute("""
            UPDATE meetings SET cloud_account = NULL, cloud_id = NULL, cloud_revision = NULL, cloud_dirty = 0, cloud_conflict = NULL,
                cloud_audio_sha = NULL, cloud_audio_local = NULL WHERE cloud_account = ?
            """, account);
        db.Execute("DELETE FROM cloud_deletes WHERE account = ?", account);
        db.Execute("DELETE FROM cloud_state WHERE account = ?", account);
        db.Execute("UPDATE folders SET cloud_id = NULL");
    });

    public void SetCloudCursor(string account, string cursor) => Write(db => db.Execute("UPDATE cloud_state SET cursor = ? WHERE account = ?", cursor, account));

    public void SetCloudFolders(string account, int revision, string synced) =>
        Write(db => db.Execute("UPDATE cloud_state SET folders_revision = ?, folders_synced = ? WHERE account = ?", revision, synced, account));

    /// <summary>打開之後建的會議（還沒決定的）算這個帳號的、要上傳</summary>
    public int AssignCloudMeetings(string account, string since) => Write(db =>
        db.Execute("UPDATE meetings SET cloud_account = ?, cloud_dirty = 1 WHERE cloud_account IS NULL AND created_at >= ?", account, since));

    /// <summary>這台現有、還沒決定的會議（第一次打開時問要不要全部存上去）</summary>
    public List<Meeting> UnassignedMeetings() => Read(db => db.Query("SELECT * FROM meetings WHERE cloud_account IS NULL").Select(ToMeeting).ToList());

    // MARK: 會議

    public CloudMeeting? CloudMeetingOf(long id) => Read(db => db.QueryOne($"SELECT {CloudColumns} FROM meetings WHERE id = ?", id) is { } r ? ToCloudMeeting(r) : null);

    public List<CloudMeeting> CloudMeetings(string account) =>
        Read(db => db.Query($"SELECT {CloudColumns} FROM meetings WHERE cloud_account = ?", account).Select(ToCloudMeeting).ToList());

    public long? MeetingIdByCloudId(string cloudId, string account) =>
        Read(db => db.Scalar("SELECT id FROM meetings WHERE cloud_account = ? AND cloud_id = ?", account, cloudId) as long?);

    /// <summary>要上傳的：改過、沒有衝突、沒有排隊或執行中的工作（照最近改的先）</summary>
    public List<long> CloudMeetingsToPush(string account) => Read(db => db.Query("""
        SELECT id FROM meetings m WHERE cloud_account = ? AND cloud_dirty = 1 AND cloud_conflict IS NULL
          AND NOT EXISTS (SELECT 1 FROM jobs j WHERE j.meeting_id = m.id AND j.status IN ('queued', 'running'))
        ORDER BY updated_at DESC
        """, account).Select(r => r.Long("id")).ToList());

    /// <summary>開始上傳：沒有雲端的 id 就給一個，標成上傳中（上傳中又改了 trigger 會改回 1）。回傳 id 和要帶的 baseRevision</summary>
    public (string CloudId, int BaseRevision) BeginCloudUpload(long id) => Write(db =>
    {
        var row = db.QueryOne("SELECT cloud_id, cloud_revision FROM meetings WHERE id = ?", id);
        var cloudId = row?.StrOrNull("cloud_id") ?? Guid.NewGuid().ToString().ToLowerInvariant();
        db.Execute("UPDATE meetings SET cloud_id = ?, cloud_dirty = 2 WHERE id = ?", cloudId, id);
        return (cloudId, row?.IntOrNull("cloud_revision") ?? 0);
    });

    /// <summary>上傳好了：記新的版本、錄音；上傳中沒有再改才算同步好</summary>
    public void FinishCloudUpload(long id, int revision, string? audioSha, string? audioLocal) => Write(db => db.Execute("""
        UPDATE meetings SET cloud_revision = ?, cloud_audio_sha = ?, cloud_audio_local = ?, cloud_conflict = NULL,
            cloud_dirty = CASE WHEN cloud_dirty = 2 THEN 0 ELSE cloud_dirty END WHERE id = ?
        """, revision, audioSha, audioLocal, id));

    /// <summary>沒傳成（網路、伺服器）：下一輪再傳</summary>
    public void FailCloudUpload(long id) => Write(db => db.Execute("UPDATE meetings SET cloud_dirty = 1 WHERE id = ? AND cloud_dirty = 2", id));

    /// <summary>衝突（M§117.4）：記雲端的版本，不上傳也不覆蓋</summary>
    public void SetCloudConflict(long id, int remoteRevision) => Write(db =>
        db.Execute("UPDATE meetings SET cloud_conflict = ?, cloud_dirty = CASE WHEN cloud_dirty = 2 THEN 1 ELSE cloud_dirty END WHERE id = ?", remoteRevision, id));

    /// <summary>「保留這台的」：用雲端的版本號重新上傳</summary>
    public void KeepLocalVersion(long id, int remoteRevision) =>
        Write(db => db.Execute("UPDATE meetings SET cloud_revision = ?, cloud_conflict = NULL, cloud_dirty = 1 WHERE id = ?", remoteRevision, id));

    /// <summary>從雲端下載、套用好（新增或更新）：同步好了；錄音的狀態另外給</summary>
    public void MarkCloudSynced(long id, string account, string cloudId, int revision, string? audioSha, string? audioLocal) => Write(db => db.Execute("""
        UPDATE meetings SET cloud_account = ?, cloud_id = ?, cloud_revision = ?, cloud_dirty = 0, cloud_conflict = NULL,
            cloud_audio_sha = ?, cloud_audio_local = ? WHERE id = ?
        """, account, cloudId, revision, audioSha, audioLocal, id));

    /// <summary>錄音下載好了</summary>
    public void SetCloudAudioLocal(long id, string? local) => Write(db => db.Execute("UPDATE meetings SET cloud_audio_local = ? WHERE id = ?", local, id));

    /// <summary>存到雲端（還沒同步的這場，「⋯」的「存到雲端」）</summary>
    public void AddToCloud(long id, string account) =>
        Write(db => db.Execute("UPDATE meetings SET cloud_account = ?, cloud_dirty = 1, cloud_conflict = NULL WHERE id = ?", account, id));

    /// <summary>不再同步這場（雲端上刪掉，這台留著）：cloud_account 改成空字串，之後也不會自動存上去</summary>
    public void ExcludeFromCloud(long id) => Write(db => db.Execute("""
        UPDATE meetings SET cloud_account = '', cloud_id = NULL, cloud_revision = NULL, cloud_dirty = 0, cloud_conflict = NULL,
            cloud_audio_sha = NULL, cloud_audio_local = NULL WHERE id = ?
        """, id));

    /// <summary>這場換一個新的雲端 id（「兩份都留」的另一份、雲端刪掉後「留著（重新上傳）」）</summary>
    public void NewCloudIdentity(long id) => Write(db => db.Execute("""
        UPDATE meetings SET cloud_id = NULL, cloud_revision = NULL, cloud_dirty = 1, cloud_conflict = NULL, cloud_audio_sha = NULL,
            cloud_audio_local = NULL WHERE id = ?
        """, id));

    /// <summary>錄音還沒下載的（新電腦、雲端換了錄音）</summary>
    public List<long> CloudAudioPendingOf(string account) => Read(db =>
        db.Query("SELECT id FROM meetings WHERE cloud_account = ? AND cloud_audio_local = ? ORDER BY meeting_date DESC", account, CloudAudioPending)
            .Select(r => r.Long("id")).ToList());

    /// <summary>這台永久刪掉的（trigger 記的），要通知雲端</summary>
    public List<(string CloudId, int BaseRevision)> CloudDeletes(string account) => Read(db =>
        db.Query("SELECT cloud_id, base_revision FROM cloud_deletes WHERE account = ?", account).Select(r => (r.Str("cloud_id"), r.Int("base_revision"))).ToList());

    public void RemoveCloudDelete(string account, string cloudId) =>
        Write(db => db.Execute("DELETE FROM cloud_deletes WHERE account = ? AND cloud_id = ?", account, cloudId));

    /// <summary>已同步、要上傳、衝突各幾場（設定頁、側欄）</summary>
    public (int Synced, int Pending, int Conflicts) CloudCounts(string account) => Read(db =>
    {
        var r = db.QueryOne("""
            SELECT SUM(CASE WHEN cloud_revision IS NOT NULL AND cloud_dirty = 0 AND cloud_conflict IS NULL THEN 1 ELSE 0 END) AS synced,
                   SUM(CASE WHEN cloud_dirty <> 0 AND cloud_conflict IS NULL THEN 1 ELSE 0 END) AS pending,
                   SUM(CASE WHEN cloud_conflict IS NOT NULL THEN 1 ELSE 0 END) AS conflicts
            FROM meetings WHERE cloud_account = ?
            """, account);
        return (r?.Int("synced") ?? 0, r?.Int("pending") ?? 0, r?.Int("conflicts") ?? 0);
    });

    // MARK: 資料夾

    public sealed record CloudFolder(long Id, string Name, string? CloudId);

    public List<CloudFolder> CloudFolders() =>
        Read(db => db.Query("SELECT id, name, cloud_id FROM folders ORDER BY id").Select(r => new CloudFolder(r.Long("id"), r.Str("name"), r.StrOrNull("cloud_id"))).ToList());

    public void SetFolderCloudId(long id, string cloudId) => Write(db => db.Execute("UPDATE folders SET cloud_id = ? WHERE id = ?", cloudId, id));

    public long? FolderIdByCloudId(string cloudId) => Read(db => db.Scalar("SELECT id FROM folders WHERE cloud_id = ?", cloudId) as long?);

    public string? FolderCloudId(long? id) => id is { } folder ? Read(db => db.Scalar("SELECT cloud_id FROM folders WHERE id = ?", folder) as string) : null;

    /// <summary>套用雲端的版本時：會議的資料夾直接設（不算使用者決定的，trigger 照樣會標，套用完再清）</summary>
    public void SetFolderForSync(long id, long? folderId) => Write(db => db.Execute("UPDATE meetings SET folder_id = ? WHERE id = ?", folderId, id));

    /// <summary>套用雲端的版本時：垃圾桶的狀態</summary>
    public void SetTrashedForSync(long id, string? deletedAt) => Write(db => db.Execute("UPDATE meetings SET deleted_at = ? WHERE id = ?", deletedAt, id));
}
