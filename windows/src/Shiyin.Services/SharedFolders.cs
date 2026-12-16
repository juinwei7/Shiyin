using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shiyin.Localization;
using Shiyin.Model;

namespace Shiyin.Services;

/// <summary>
/// 共用資料夾的 API（R151、M§126.1，同 Mac 的 SharedFolders）：/api/v1/records/shared。建在雲端紀錄上，只有公司的伺服器有（info 的 sharedFolders）；
/// 會議照樣是放的人自己的那一份，共用只是讓成員也讀得到。403 的 not_member、not_owner 不是登入失效（EnterpriseServer.Failure 照種類處理），寫出伺服器的訊息
/// </summary>
public sealed class SharedFolders(EnterpriseServer server)
{
    /// <summary>GET shared 的一筆：我建立的（owner）或我加入的。Members 不含建立的人、不列停用的帳號；WebPath 是網頁版的位置（相對路徑）</summary>
    public sealed record Remote(string Id, string Name, bool IsOwner, EnterpriseShares.Person Owner, IReadOnlyList<EnterpriseShares.Person> Members,
                                int Mine, int Others, string WebPath);

    /// <summary>不在員工名單、帳號停用的信箱（400 unknown_member）：訊息是伺服器寫的，另外帶是哪幾個（視窗裡留在輸入框）</summary>
    public sealed class UnknownMembersException(IReadOnlyList<string> emails, string message) : Exception(message)
    {
        public IReadOnlyList<string> Emails { get; } = emails;
    }

    // MARK: 解析（純函式，測試用）

    public static List<Remote> ParseList(JsonNode? value) =>
        ((value as JsonObject)?["folders"] as JsonArray ?? []).Select(ParseFolder).OfType<Remote>().ToList();

    public static Remote? ParseFolder(JsonNode? value)
    {
        if (value is not JsonObject json || Str(json["id"]) is not { Length: > 0 } rawId || Str(json["name"]) is not { } name) return null;
        var id = rawId.ToLowerInvariant();
        var meetings = json["meetings"] as JsonObject;
        return new Remote(id, name, Str(json["role"]) == "owner",
            EnterpriseShares.ParsePerson(json["owner"]) ?? new EnterpriseShares.Person("", null),
            (json["members"] as JsonArray ?? []).Select(EnterpriseShares.ParsePerson).OfType<EnterpriseShares.Person>().ToList(),
            Int(meetings?["mine"]), Int(meetings?["others"]), Str(json["webUrl"]) ?? $"/records/shared/{id}");
    }

    /// <summary>400 unknown_member：不在員工名單、帳號停用的是哪幾個信箱</summary>
    public static List<string> UnknownEmails(string body)
    {
        try
        {
            var error = (JsonNode.Parse(body) as JsonObject)?["error"] as JsonObject;
            if (Str(error?["kind"]) != "unknown_member") return [];
            return (error?["emails"] as JsonArray ?? []).Select(Str).OfType<string>().ToList();
        }
        catch (JsonException) { return []; }
    }

    /// <summary>網頁版：伺服器網址＋webUrl（相對路徑）</summary>
    public static Uri WebUrl(Uri baseUrl, string path) => new(baseUrl, path.TrimStart('/'));

    /// <summary>我加入的資料夾的名稱被這台別的資料夾用掉時：「專案（王小明）」；建立的人沒有名字時用信箱，連信箱都沒有時「專案（共用）」</summary>
    public static string FallbackName(Remote folder)
    {
        var owner = folder.Owner.Display;
        return owner.Length == 0 ? MeetingLanguages.Ui($"{folder.Name}（共用）", $"{folder.Name} (shared)")  // l10n-skip
            : MeetingLanguages.Ui($"{folder.Name}（{owner}）", $"{folder.Name} ({owner})");  // l10n-skip
    }

    static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    static int Int(JsonNode? node) => node is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;

    // MARK: 呼叫

    async Task<JsonNode?> Call(HttpMethod method, string path, JsonObject? body = null, CancellationToken cancel = default)
    {
        HttpContent? content = body is null ? null : new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        if (content is not null) content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        var response = await server.CallRaw(method, path, content, timeout: TimeSpan.FromSeconds(30), cancel: cancel, expireOnForbidden: false);
        if (response.Status is < 200 or >= 300)
        {
            var failure = EnterpriseServer.Failure(response.Status, response.Text, server.IsCloud);
            if (UnknownEmails(response.Text) is { Count: > 0 } unknown) throw new UnknownMembersException(unknown, failure.Message);
            throw failure;
        }
        try { return response.Text.Length == 0 ? null : JsonNode.Parse(response.Text); }
        catch (JsonException) { return null; }
    }

    EnterpriseException BadResponse() => new(EnterpriseFailure.Server, server.Named(L.T("企業伺服器的回應不對"), ServerNames.CloudBusy), "bad_response");

    /// <summary>我建立的和我加入的；公司關掉了這個模組（404 module_off）回 null</summary>
    public async Task<List<Remote>?> List(CancellationToken cancel = default)
    {
        try { return ParseList(await Call(HttpMethod.Get, "api/v1/records/shared", cancel: cancel)); }
        catch (EnterpriseException e) when (e.ServerKind == "module_off") { return null; }
    }

    /// <summary>共用（id 用本機資料夾的 cloud_id）；同一個 id 重送是把名稱、成員換成這次的</summary>
    public async Task<Remote> Create(string id, string name, IReadOnlyList<string> members, CancellationToken cancel = default) =>
        ParseFolder(await Call(HttpMethod.Post, "api/v1/records/shared", new JsonObject
        {
            ["id"] = id, ["name"] = name, ["members"] = new JsonArray([.. members.Select(m => (JsonNode)m)]),
        }, cancel)) ?? throw BadResponse();

    /// <summary>改名、加人、移除人（只有建立的人）</summary>
    public async Task<Remote> Update(string id, string? name = null, IReadOnlyList<string>? add = null, IReadOnlyList<string>? remove = null,
                                     CancellationToken cancel = default)
    {
        var body = new JsonObject();
        if (name is not null) body["name"] = name;
        if (add is { Count: > 0 }) body["add"] = new JsonArray([.. add.Select(m => (JsonNode)m)]);
        if (remove is { Count: > 0 }) body["remove"] = new JsonArray([.. remove.Select(m => (JsonNode)m)]);
        return ParseFolder(await Call(HttpMethod.Patch, $"api/v1/records/shared/{id}", body, cancel)) ?? throw BadResponse();
    }

    /// <summary>停止共用（建立的人）；已經不在了（404）也算停了</summary>
    public async Task Stop(string id, CancellationToken cancel = default)
    {
        try { await Call(HttpMethod.Delete, $"api/v1/records/shared/{id}", cancel: cancel); }
        catch (EnterpriseException e) when (e.ServerKind == "not_found") { }
    }

    /// <summary>離開（成員）；已經不是成員（404）也算離開了</summary>
    public async Task Leave(string id, CancellationToken cancel = default)
    {
        try { await Call(HttpMethod.Post, $"api/v1/records/shared/{id}/leave", cancel: cancel); }
        catch (EnterpriseException e) when (e.ServerKind == "not_found") { }
    }
}
