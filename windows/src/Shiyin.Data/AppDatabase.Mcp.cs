using Microsoft.Data.Sqlite;
using Shiyin.Model;

namespace Shiyin.Data;

/// <summary>資料庫的版本跟這版程式不同（本地 MCP 的連線，M§44.1、§133.3）</summary>
public sealed class ReadOnlyDatabaseException(bool needsUpgrade) : Exception(needsUpgrade ? "needs upgrade" : "newer database")
{
    /// <summary>true：還有沒跑的 migration（更新後還沒開過拾音）；false：資料庫比這版程式新</summary>
    public bool NeedsUpgrade { get; } = needsUpgrade;
}

public sealed partial class AppDatabase
{
    /// <summary>
    /// 只讀（本地 MCP，M§44.1）：不跑 migration、不備份；版本不同丟出 <see cref="ReadOnlyDatabaseException"/>。
    /// 旁邊沒有 -wal、-shm 時唯讀連線打不開（SQLite 14），改用一般連線：一樣只讀，SQLite 自己建那兩個檔
    /// </summary>
    public static AppDatabase OpenReadOnly(string path)
    {
        try { return new AppDatabase(path, SqliteOpenMode.ReadOnly); }
        catch (SqliteException e) when (e.SqliteErrorCode == 14) { return new AppDatabase(path, SqliteOpenMode.ReadWrite); }
    }

    /// <summary>
    /// 可以寫、但不跑 migration、不備份（本地 MCP 的修改工具，M§133.3、design-windows §11.80）：版本檢查同 <see cref="OpenReadOnly"/>。
    /// app 可能同時開著：寫入時等一下再寫（DefaultTimeout，同 app 的連線）
    /// </summary>
    public static AppDatabase OpenWritable(string path) => new(path, SqliteOpenMode.ReadWrite, openWriter: true);

    AppDatabase(string path, SqliteOpenMode mode, bool openWriter = false)
    {
        Path = path;
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = mode, ForeignKeys = true, Pooling = true, DefaultTimeout = 30,
        }.ToString();
        // 唯讀時不打開（Write 會失敗）；可以寫的連線先檢查版本再打開
        writer = new SqliteConnection(connectionString);
        var applied = Read(db =>
            db.Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'grdb_migrations'") is long n && n > 0
                ? db.Query("SELECT identifier FROM grdb_migrations").Select(r => r.Str("identifier")).ToHashSet()
                : []);
        if (applied.Any(id => !MigrationIds.Contains(id))) throw new ReadOnlyDatabaseException(needsUpgrade: false);
        if (MigrationIds.Any(id => !applied.Contains(id))) throw new ReadOnlyDatabaseException(needsUpgrade: true);
        if (openWriter) writer.Open();
    }

    /// <summary>
    /// 給 AI 讀的會議（M§44.2）：不在垃圾桶、不是正在錄的，新的在前（同列表）；日期含頭尾；folder 是資料夾的名字或完整路徑「A / B」
    /// （對外照舊用名字，M§92.4；只給名字時所有同名的），含子孫資料夾（R153.8、M§128.4）
    /// </summary>
    public List<Meeting> MeetingsForAi(string? from, string? to, string? folder) => Read(db =>
    {
        var sql = "SELECT * FROM meetings WHERE deleted_at IS NULL AND NOT (source = 'recording' AND audio_file = '')";
        var args = new List<object?>();
        if (from is not null) { sql += " AND substr(meeting_date, 1, 10) >= ?"; args.Add(from); }
        if (to is not null) { sql += " AND substr(meeting_date, 1, 10) <= ?"; args.Add(to); }
        if (folder is not null)
        {
            var tree = Tree(db);
            var ids = tree.Find(folder).SelectMany(tree.WithDescendants).Distinct().ToList();
            sql += $" AND folder_id IN ({string.Join(", ", ids.DefaultIfEmpty(-1))})";
        }
        sql += " ORDER BY meeting_date DESC, id DESC";
        return db.Query(sql, args.ToArray()).Select(ToMeeting).ToList();
    });
}
