using Shiyin.Model;

namespace Shiyin.Data;

/// <summary>
/// 雲端紀錄的本機資料（M§117.2、M§124.7、R144，同 Mac 的 AppDatabase+Cloud）：每場會議對每個帳號一列 cloud_links
/// （雲端的 id 和版本、要不要上傳（trigger 標的 dirty）、衝突、錄音）；meetings.cloud_excluded 是「不再同步這場」，
/// meetings.cloud_version 是內容版本（Windows 只有雲端紀錄一個帳號，資料跟 Mac 一樣）
/// </summary>
public sealed partial class AppDatabase
{
    public sealed record CloudState(string Account, string? EnabledAt, string? Cursor, int FoldersRevision, string? FoldersSynced)
    {
        public bool Enabled => EnabledAt is not null;
    }

    /// <summary>一場會議在一個帳號的同步狀態</summary>
    /// <param name="Dirty">0 已同步、1 改過要上傳、2 上傳中</param>
    /// <param name="Conflict">衝突時雲端的版本（雲端刪掉了是 -1）</param>
    public sealed record CloudMeeting(long Id, string Account, string? CloudId, int? Revision, int Dirty, int? Conflict, string? AudioSha, string? AudioLocal)
    {
        public bool Synced => Revision is not null;
        public bool AudioPending => AudioLocal == CloudAudioPending;
        /// <summary>這台不留錄音、要聽再下載（R152、M§127）</summary>
        public bool AudioOffloaded => AudioLocal == CloudAudioOffloaded;
        /// <summary>雲端的這一版會不會把這台的錄音換掉（audioLocal 是套用之後的狀態）：本來就在等同一份（移走之後要聽、上次還沒下載好）的不算</summary>
        public bool Replaces(string? audioSha, string? audioLocal) => audioLocal == CloudAudioPending && (AudioSha != audioSha || !AudioPending);
    }

    public const string CloudAudioPending = "pending";
    public const string CloudAudioOffloaded = "offloaded";

    const string LinkColumns = "meeting_id, account, cloud_id, revision, dirty, conflict, audio_sha, audio_local";

    static CloudMeeting ToCloudMeeting(Row r) => new(r.Long("meeting_id"), r.Str("account"), r.StrOrNull("cloud_id"), r.IntOrNull("revision"),
        r.Int("dirty"), r.IntOrNull("conflict"), r.StrOrNull("audio_sha"), r.StrOrNull("audio_local"));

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
        db.Execute("DELETE FROM cloud_links WHERE account = ?", account);
        db.Execute("DELETE FROM cloud_deletes WHERE account = ?", account);
        db.Execute("DELETE FROM cloud_state WHERE account = ?", account);
        // 資料夾的雲端 id 別的帳號還在用就留著
        db.Execute("UPDATE folders SET cloud_id = NULL WHERE NOT EXISTS (SELECT 1 FROM cloud_state)");
    });

    public void SetCloudCursor(string account, string cursor) => Write(db => db.Execute("UPDATE cloud_state SET cursor = ? WHERE account = ?", cursor, account));

    public void SetCloudFolders(string account, int revision, string synced) =>
        Write(db => db.Execute("UPDATE cloud_state SET folders_revision = ?, folders_synced = ? WHERE account = ?", revision, synced, account));

    /// <summary>打開之後建的會議（這個帳號還沒決定的、不是「不再同步這場」的）算這個帳號的、要上傳</summary>
    public int AssignCloudMeetings(string account, string since) => Write(db => db.Execute("""
        INSERT INTO cloud_links (meeting_id, account, dirty)
        SELECT id, ?, 1 FROM meetings m WHERE cloud_excluded = 0 AND created_at >= ?
          AND NOT EXISTS (SELECT 1 FROM cloud_links l WHERE l.meeting_id = m.id AND l.account = ?)
        """, account, since, account));

    /// <summary>這台現有、這個帳號還沒決定的會議（第一次打開時問要不要全部存上去）</summary>
    public List<Meeting> UnassignedMeetings(string account) => Read(db => db.Query("""
        SELECT * FROM meetings m WHERE cloud_excluded = 0
          AND NOT EXISTS (SELECT 1 FROM cloud_links l WHERE l.meeting_id = m.id AND l.account = ?)
        """, account).Select(ToMeeting).ToList());

    // MARK: 會議

    /// <summary>這場在這個帳號的狀態（沒有、整個清掉而停掉的是 null）</summary>
    public CloudMeeting? CloudMeetingOf(long id, string account) => Read(db =>
        db.QueryOne($"SELECT {LinkColumns} FROM cloud_links WHERE meeting_id = ? AND account = ? AND excluded = 0", id, account) is { } r ? ToCloudMeeting(r) : null);

    public List<CloudMeeting> CloudMeetings(string account) =>
        Read(db => db.Query($"SELECT {LinkColumns} FROM cloud_links WHERE account = ? AND excluded = 0", account).Select(ToCloudMeeting).ToList());

    public long? MeetingIdByCloudId(string cloudId, string account) =>
        Read(db => db.Scalar("SELECT meeting_id FROM cloud_links WHERE account = ? AND cloud_id = ? AND excluded = 0", account, cloudId) as long?);

    /// <summary>要上傳的：改過、沒有衝突、沒有排隊或執行中的工作（照最近改的先）</summary>
    public List<long> CloudMeetingsToPush(string account) => Read(db => db.Query("""
        SELECT m.id FROM cloud_links l JOIN meetings m ON m.id = l.meeting_id
        WHERE l.account = ? AND l.excluded = 0 AND l.dirty = 1 AND l.conflict IS NULL
          AND NOT EXISTS (SELECT 1 FROM jobs j WHERE j.meeting_id = m.id AND j.status IN ('queued', 'running'))
        ORDER BY m.updated_at DESC
        """, account).Select(r => r.Long("id")).ToList());

    /// <summary>開始上傳：沒有雲端的 id 就給一個，標成上傳中（上傳中又改了 trigger 會改回 1）。回傳 id 和要帶的 baseRevision</summary>
    public (string CloudId, int BaseRevision) BeginCloudUpload(long id, string account) => Write(db =>
    {
        var row = db.QueryOne("SELECT cloud_id, revision FROM cloud_links WHERE meeting_id = ? AND account = ?", id, account);
        var cloudId = row?.StrOrNull("cloud_id") ?? Guid.NewGuid().ToString().ToLowerInvariant();
        db.Execute("UPDATE cloud_links SET cloud_id = ?, dirty = 2 WHERE meeting_id = ? AND account = ?", cloudId, id, account);
        return (cloudId, row?.IntOrNull("revision") ?? 0);
    });

    /// <summary>
    /// 上傳好了：記新的版本、錄音；上傳中沒有再改才算同步好。started 是開始上傳時的 audio_local：上傳中變了（按了還原、錄音移走了）就照現在的。
    /// 把開始時的「等著下載」寫回去的話，剛還原的原始錄音下一輪會被雲端剪過的那份換掉
    /// </summary>
    public void FinishCloudUpload(long id, string account, int revision, string? audioSha, string? audioLocal, string? started) => Write(db => db.Execute("""
        UPDATE cloud_links SET revision = ?, audio_sha = ?, audio_local = CASE WHEN audio_local IS ? THEN ? ELSE audio_local END, conflict = NULL,
            dirty = CASE WHEN dirty = 2 THEN 0 ELSE dirty END WHERE meeting_id = ? AND account = ?
        """, revision, audioSha, started, audioLocal, id, account));

    /// <summary>沒傳成（網路、伺服器）：下一輪再傳</summary>
    public void FailCloudUpload(long id, string account) =>
        Write(db => db.Execute("UPDATE cloud_links SET dirty = 1 WHERE meeting_id = ? AND account = ? AND dirty = 2", id, account));

    /// <summary>上傳到一半 app 被關掉，還標著上傳中的：重新傳。一輪開始時叫（同時只有一輪，這時還標著的都是上次留下的）</summary>
    public void RestartCloudUploads(string account) =>
        Write(db => db.Execute("UPDATE cloud_links SET dirty = 1 WHERE account = ? AND dirty = 2", account));

    /// <summary>v27 之前記的衝突（M§117.4）：清掉、維持要上傳，回傳清了幾場（有的話呼叫的人從頭拉一次，照時間重新比）</summary>
    public int ClearCloudConflicts(string account) => Write(db => db.Execute("""
        UPDATE cloud_links SET conflict = NULL, conflict_version = NULL, dirty = 1 WHERE account = ? AND conflict IS NOT NULL
        """, account));

    /// <summary>
    /// 兩台都改了、這台的比較晚（M§117.4）：版本、錄音記成雲端的、維持要上傳，推的時候蓋掉雲端的。
    /// 雲端的錄音也換過了（別台編輯過）：這台的錄音一起重傳，不能沿用雲端那一份
    /// </summary>
    public void KeepLocalVersion(long id, string account, int remoteRevision, string? remoteAudioSha) => Write(db => db.Execute("""
        UPDATE cloud_links SET revision = ?, conflict = NULL, dirty = 1, audio_local = CASE WHEN audio_sha IS ? THEN audio_local END, audio_sha = ?
        WHERE meeting_id = ? AND account = ?
        """, remoteRevision, remoteAudioSha, remoteAudioSha, id, account));

    /// <summary>
    /// 從雲端下載、套用好（新增或更新）：同步好了；錄音的狀態另外給。這場這個帳號還沒有 link 就建一列。
    /// 這台的錄音要換掉了（別台編輯過，或這台的不算、照雲端的）：這台沒轉成的轉錄記的是換掉之前的那一份，一起清掉（M§81.1）；
    /// 回傳還留在伺服器上的，交易之後請伺服器刪掉
    /// </summary>
    public List<string> MarkCloudSynced(long id, string account, string cloudId, int revision, string? audioSha, string? audioLocal) => Write(db =>
    {
        var replaced = CloudMeetingOf(id, account)?.Replaces(audioSha, audioLocal) ?? audioLocal == CloudAudioPending;
        db.Execute("""
            INSERT INTO cloud_links (meeting_id, account, cloud_id, revision, dirty, conflict, audio_sha, audio_local, excluded)
            VALUES (?, ?, ?, ?, 0, NULL, ?, ?, 0)
            ON CONFLICT(meeting_id, account) DO UPDATE SET cloud_id = excluded.cloud_id, revision = excluded.revision, dirty = 0,
                conflict = NULL, audio_sha = excluded.audio_sha, audio_local = excluded.audio_local, excluded = 0
            """, id, account, cloudId, revision, audioSha, audioLocal);
        return replaced ? ForgetTranscriptions(db, id) : [];
    });

    /// <summary>套用別台的版本時留了這台才有的東西（M§117.4）：這個帳號要再傳一次</summary>
    public void MarkCloudChanged(long id, string account) =>
        Write(db => db.Execute("UPDATE cloud_links SET dirty = 1 WHERE meeting_id = ? AND account = ?", id, account));

    /// <summary>這場的內容版本（推的時候放 meta 的 version，M§124.7）</summary>
    public string? CloudVersion(long id) => Read(db => db.Scalar("SELECT cloud_version FROM meetings WHERE id = ?", id) as string);

    /// <summary>這場最後改的時間（M§117.4）：內容版本換了時 trigger 記的；v27 之前改的用 updated_at</summary>
    public string CloudEditedAt(long id) => Read(db => db.Scalar("SELECT coalesce(cloud_edited_at, updated_at) FROM meetings WHERE id = ?", id) as string) ?? "";

    /// <summary>trigger 記的改的時間（沒有是 null；錄音下載完原樣還原用）</summary>
    public string? CloudEditedAtOrNull(long id) => Read(db => db.Scalar("SELECT cloud_edited_at FROM meetings WHERE id = ?", id) as string);

    /// <summary>套用遠端的版本時：內容版本、改的時間設成遠端的（套用時 trigger 換的那個蓋掉）；推的時候補一個內容版本，改的時間給 updated_at。
    /// 分兩句：換內容版本的那句 trigger 會把改的時間記成現在，第二句再蓋掉</summary>
    public void SetCloudVersion(long id, string? version, string? editedAt) => Write(db =>
    {
        db.Execute("UPDATE meetings SET cloud_version = ? WHERE id = ?", version, id);
        db.Execute("UPDATE meetings SET cloud_edited_at = ? WHERE id = ?", editedAt, id);
    });

    /// <summary>錄音下載好了（M§117.3、M§124.7）：換錄音檔名、這一邊記成同步好，在同一個交易裡；trigger 換掉的內容版本、改的時間改回來（下載不是新的修改）；
    /// 別的帳號錄音是同一份的記成有了、照原本要不要上傳。這一邊也照原本要不要上傳：下載的這幾分鐘使用者改過這場的話，
    /// 那次的修改還沒傳上去，不能清掉</summary>
    public void SetCloudAudioFile(long id, string file, string account, string cloudId, int revision, string sha, string? local) => Write(db =>
    {
        var version = db.Scalar("SELECT cloud_version FROM meetings WHERE id = ?", id) as string;
        var editedAt = db.Scalar("SELECT cloud_edited_at FROM meetings WHERE id = ?", id) as string;
        var before = db.Query("SELECT account, dirty FROM cloud_links WHERE meeting_id = ? AND account <> ? AND audio_sha = ?", id, account, sha)
            .Select(r => (r.Str("account"), r.Int("dirty"))).ToList();
        var own = db.Scalar("SELECT dirty FROM cloud_links WHERE meeting_id = ? AND account = ?", id, account) as long? ?? 0;
        // 下載回來也算用到這場的錄音（本機只留最近的錄音從這時候算，M§127）
        db.Execute("UPDATE meetings SET audio_file = ?, audio_used_at = ? WHERE id = ?", file, Clock.Now(), id);
        db.Execute("UPDATE meetings SET cloud_version = ? WHERE id = ?", version, id);
        db.Execute("UPDATE meetings SET cloud_edited_at = ? WHERE id = ?", editedAt, id);
        // 別的帳號也在等錄音，或錄音只留在那邊的雲端：現在這份就是，跟著內容傳過去。還記著的話會沿用那邊舊的，
        // 之後要編輯、重新轉錄時再把舊的下載回來、蓋掉這一份
        db.Execute("UPDATE cloud_links SET audio_local = NULL WHERE meeting_id = ? AND account <> ? AND audio_local IN (?, ?)", id, account, CloudAudioPending, CloudAudioOffloaded);
        foreach (var (other, dirty) in before)
            db.Execute("UPDATE cloud_links SET audio_local = ?, dirty = ? WHERE meeting_id = ? AND account = ?", local, dirty, id, other);
        db.Execute("""
            UPDATE cloud_links SET cloud_id = ?, revision = ?, dirty = ?, conflict = NULL, audio_sha = ?, audio_local = ?
            WHERE meeting_id = ? AND account = ?
            """, cloudId, revision, own, sha, local, id, account);
    });

    /// <summary>
    /// 編輯、還原的錄音檔換好了（design-windows §11.40）：在這之前傳的那次用的是雲端舊的錄音，要再傳一次。逐字稿沒有再改，內容版本不換
    /// </summary>
    public void MarkAudioChanged(long id) =>
        Write(db => db.Execute("UPDATE cloud_links SET dirty = 1 WHERE meeting_id = ? AND excluded = 0 AND dirty <> 1", id));

    /// <summary>存到雲端（還沒同步的這場，「⋯」的「存到雲端」）</summary>
    public void AddToCloud(long id, string account) => Write(db =>
    {
        db.Execute("UPDATE meetings SET cloud_excluded = 0 WHERE id = ?", id);
        db.Execute("""
            INSERT INTO cloud_links (meeting_id, account, dirty) VALUES (?, ?, 1)
            ON CONFLICT(meeting_id, account) DO UPDATE SET dirty = 1, conflict = NULL, excluded = 0
            """, id, account);
    });

    /// <summary>不再同步這場（雲端上刪掉，這台留著）：每個帳號都不同步，之後也不會自動存上去</summary>
    public void ExcludeFromCloud(long id) => Write(db =>
    {
        db.Execute("UPDATE meetings SET cloud_excluded = 1 WHERE id = ?", id);
        db.Execute("DELETE FROM cloud_links WHERE meeting_id = ?", id);
    });

    /// <summary>這個帳號的雲端整個清掉了：這場只停這一邊，之後也不會自動存上去這一邊</summary>
    public void ExcludeFromCloud(long id, string account) => Write(db => db.Execute("""
        UPDATE cloud_links SET excluded = 1, cloud_id = NULL, revision = NULL, dirty = 0, conflict = NULL, audio_sha = NULL,
            audio_local = NULL WHERE meeting_id = ? AND account = ?
        """, id, account));

    /// <summary>這場在這個帳號換一個新的雲端 id（「兩份都留」的另一份、雲端刪掉後「留著（重新上傳）」）</summary>
    public void NewCloudIdentity(long id, string account) => Write(db => db.Execute("""
        UPDATE cloud_links SET cloud_id = NULL, revision = NULL, dirty = 1, conflict = NULL, audio_sha = NULL, audio_local = NULL
        WHERE meeting_id = ? AND account = ?
        """, id, account));

    /// <summary>錄音還沒下載的（新電腦、雲端換了錄音）</summary>
    public List<long> CloudAudioPendingOf(string account) => Read(db => db.Query("""
        SELECT m.id FROM cloud_links l JOIN meetings m ON m.id = l.meeting_id
        WHERE l.account = ? AND l.excluded = 0 AND l.audio_local = ? ORDER BY m.meeting_date DESC
        """, account, CloudAudioPending).Select(r => r.Long("id")).ToList());

    // MARK: 本機只留最近的錄音（R152、M§127，同 Mac 的 AppDatabase+Cloud）

    static string Stamp(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// 可以移走錄音的會議：同步中的每個帳號都已經有這台的這份錄音（沒有要上傳的、雲端有錄音、記的簽章都一樣），
    /// 會議日期（這台的日期）和最後一次用到錄音都早於 cutoff。回傳會議和記的簽章；呼叫的人再比對檔案的簽章
    /// </summary>
    public List<(Meeting Meeting, string Signature)> OffloadCandidates(DateTimeOffset cutoff)
    {
        var date = DateText.String(DateOnly.FromDateTime(cutoff.LocalDateTime));
        return Read(db => db.Query("""
            SELECT m.*, MIN(l.audio_local) AS link_signature FROM meetings m
            JOIN cloud_links l ON l.meeting_id = m.id AND l.excluded = 0
            WHERE m.audio_file <> '' AND m.cloud_excluded = 0 AND m.meeting_date < ? AND COALESCE(m.audio_used_at, m.created_at) < ?
            GROUP BY m.id
            HAVING SUM(l.dirty <> 0) = 0 AND SUM(l.audio_sha IS NULL) = 0 AND SUM(l.audio_local IS NULL) = 0
               AND MIN(l.audio_local) = MAX(l.audio_local) AND MIN(l.audio_local) NOT IN (?, ?)
            """, date, Stamp(cutoff), CloudAudioPending, CloudAudioOffloaded).Select(r => (ToMeeting(r), r.Str("link_signature"))).ToList());
    }

    /// <summary>
    /// 移走這場的錄音（錄音檔由呼叫的人在這之後刪）。audio_file 清空會被 trigger 標成要上傳、換內容版本：
    /// 這是雲端已經有的那份，不用再傳，同 SetCloudAudioFile 還原。這之間又改了、簽章不對就不動，回傳 false
    /// </summary>
    public bool SetCloudAudioOffloaded(long id, string signature) => Write(db =>
    {
        var links = db.Query("SELECT dirty, audio_sha, audio_local FROM cloud_links WHERE meeting_id = ? AND excluded = 0", id);
        if (links.Count == 0 || !links.All(l => l.Int("dirty") == 0 && l.StrOrNull("audio_sha") is not null && l.StrOrNull("audio_local") == signature)) return false;
        var version = db.Scalar("SELECT cloud_version FROM meetings WHERE id = ?", id) as string;
        var editedAt = db.Scalar("SELECT cloud_edited_at FROM meetings WHERE id = ?", id) as string;
        db.Execute("UPDATE meetings SET audio_file = '' WHERE id = ?", id);
        db.Execute("UPDATE meetings SET cloud_version = ? WHERE id = ?", version, id);
        db.Execute("UPDATE meetings SET cloud_edited_at = ? WHERE id = ?", editedAt, id);
        db.Execute("UPDATE cloud_links SET dirty = 0, audio_local = ? WHERE meeting_id = ? AND excluded = 0", CloudAudioOffloaded, id);
        return true;
    });

    /// <summary>這場的錄音只在雲端（移走了，或等著下載）</summary>
    public bool AudioInCloud(long id) => Read(db =>
        (long)db.Scalar("SELECT EXISTS (SELECT 1 FROM cloud_links WHERE meeting_id = ? AND excluded = 0 AND audio_local IN (?, ?))",
            id, CloudAudioOffloaded, CloudAudioPending)! != 0);

    /// <summary>錄音只在雲端的會議（id、長度、聲道）：省了多少空間、刪除雲端上的紀錄前列出來；account 是 null 時不分帳號</summary>
    public List<(long Id, int Seconds, string Channels)> OffloadedMeetings(string? account = null) => Read(db => db.Query("""
        SELECT m.id, COALESCE(m.duration_seconds, 0) AS seconds, m.channels FROM meetings m
        WHERE EXISTS (SELECT 1 FROM cloud_links l WHERE l.meeting_id = m.id AND l.excluded = 0 AND l.audio_local = ?
                      AND (? IS NULL OR l.account = ?))
        """, CloudAudioOffloaded, account, account).Select(r => (r.Long("id"), r.Int("seconds"), r.Str("channels"))).ToList());

    /// <summary>要聽了：移走的錄音改成等著下載（背景下載會照「打開的那場先」拉回來）；回傳有沒有要下載的</summary>
    public bool RequestCloudAudio(IReadOnlyCollection<long> ids)
    {
        if (ids.Count == 0) return false;
        return Write(db => db.Execute(
            $"UPDATE cloud_links SET audio_local = ? WHERE audio_local = ? AND meeting_id IN ({string.Join(",", ids.Select(_ => "?"))})",  // l10n-skip
            [CloudAudioPending, CloudAudioOffloaded, .. ids.Cast<object?>()]) > 0);
    }

    /// <summary>這台最後一次用到這場錄音的時間（沒有是 null；DEBUG 的 cloud state、測試）</summary>
    public string? AudioUsedAt(long id) => Read(db => db.Scalar("SELECT audio_used_at FROM meetings WHERE id = ?", id) as string);

    /// <summary>這台用到這場的錄音（播放、下載回來）：本機只留最近的錄音從這時候算；一天最多寫一次（always：下載完一定寫）</summary>
    public void TouchAudio(long id, DateTimeOffset? now = null, bool always = false)
    {
        var at = now ?? Clock.Source();
        Write(db => db.Execute("UPDATE meetings SET audio_used_at = ? WHERE id = ? AND (? OR audio_used_at IS NULL OR audio_used_at < ?)",
            Stamp(at), id, always, Stamp(at.AddDays(-1))));
    }

    /// <summary>這台永久刪掉的（trigger 記的），要通知雲端</summary>
    public List<(string CloudId, int BaseRevision)> CloudDeletes(string account) => Read(db =>
        db.Query("SELECT cloud_id, base_revision FROM cloud_deletes WHERE account = ?", account).Select(r => (r.Str("cloud_id"), r.Int("base_revision"))).ToList());

    public void RemoveCloudDelete(string account, string cloudId) =>
        Write(db => db.Execute("DELETE FROM cloud_deletes WHERE account = ? AND cloud_id = ?", account, cloudId));

    // MARK: 資料夾

    /// <summary>自己的資料夾：ParentId 是上層（R153.8，推的時候寫上層的雲端 id）</summary>
    public sealed record CloudFolder(long Id, string Name, string? CloudId, long? ParentId = null);

    /// <summary>自己的資料夾（推上去的清單）：我加入的共用資料夾不算（別人的，由 GET shared 決定，M§126.2）</summary>
    public List<CloudFolder> CloudFolders() =>
        Read(db => db.Query("SELECT id, name, cloud_id, parent_id FROM folders WHERE shared <> 2 ORDER BY id")
            .Select(r => new CloudFolder(r.Long("id"), r.Str("name"), r.StrOrNull("cloud_id"), r.LongOrNull("parent_id"))).ToList());

    /// <summary>這個資料夾是不是共用的（拉到別台刪掉、改名的資料夾時，共用的不動：由 GET shared 決定）</summary>
    public bool FolderIsShared(long id) => Read(db => db.Scalar("SELECT shared <> 0 FROM folders WHERE id = ?", id) is long v && v != 0);

    public void SetFolderCloudId(long id, string cloudId) => Write(db => db.Execute("UPDATE folders SET cloud_id = ? WHERE id = ?", cloudId, id));

    /// <summary>
    /// 兩台各自替同一個資料夾給了不同的雲端 id：照清單的改。不改的話這台把自己的 id 推上去，另一台會當成「原本那個被刪了」，
    /// 整個資料夾刪掉、裡面的會議都移出來（2026-12-22 審查）。裡面的會議傳上去時帶的是舊的 id，標成要重傳
    ///（內容版本、改的時間不變，不算新的修改；同 Mac 的 replaceFolderCloudId）
    /// </summary>
    public void ReplaceFolderCloudId(long id, string cloudId) => Write(db =>
    {
        db.Execute("UPDATE folders SET cloud_id = ? WHERE id = ?", cloudId, id);
        db.Execute("UPDATE cloud_links SET dirty = 1 WHERE excluded = 0 AND meeting_id IN (SELECT id FROM meetings WHERE folder_id = ?)", id);
    });

    public long? FolderIdByCloudId(string cloudId) => Read(db => db.Scalar("SELECT id FROM folders WHERE cloud_id = ?", cloudId) as long?);

    public string? FolderCloudId(long? id) => id is { } folder ? Read(db => db.Scalar("SELECT cloud_id FROM folders WHERE id = ?", folder) as string) : null;

    /// <summary>套用雲端的版本時：會議的資料夾直接設（不算使用者決定的，trigger 照樣會標，套用完再清）</summary>
    public void SetFolderForSync(long id, long? folderId) => Write(db => db.Execute("UPDATE meetings SET folder_id = ? WHERE id = ?", folderId, id));

    /// <summary>套用雲端的版本時：垃圾桶的狀態</summary>
    public void SetTrashedForSync(long id, string? deletedAt) => Write(db => db.Execute("UPDATE meetings SET deleted_at = ? WHERE id = ?", deletedAt, id));
}
