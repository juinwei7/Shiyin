#if DEBUG
using System.Text.Json.Nodes;
using Shiyin.LLM;
using Shiyin.Services;

namespace Shiyin.App.Debug;

/// <summary>
/// 控制通道：分享會議（M§99.6、design-windows §11.58）。名稱同 Mac 的 DebugControl；Mac 寫到檔案的這裡直接回 JSON（要等網路的等做完才回）
/// </summary>
public static partial class ControlPipe
{
    /// <summary>share … nowait 的結果（shareresult 拿）</summary>
    static JsonNode? lastShare;

    /// <summary>帳號（R136、M§109.6，同 Mac 的 account）：種類、名稱、雲端開放了沒、雲端的帳號資料、工作區、舊用戶的對話框跳過了沒、登入中</summary>
    static JsonObject Account(AppHost host)
    {
        var server = host.Enterprise;
        var cloud = server.CloudAccount;
        return new JsonObject
        {
            ["kind"] = server.Kind.ToString().ToLowerInvariant(), ["displayName"] = server.DisplayName, ["cloudAvailable"] = server.CloudAvailable,
            ["cloudUrl"] = server.CloudUrl.ToString(), ["workspace"] = host.Settings.String(CloudService.WorkspaceKey),
            ["promptShown"] = host.Settings.Flag(CloudService.AccountPromptShownKey, false), ["promptOpen"] = AccountDialog.IsOpen,
            ["promptCloud"] = host.Settings.Flag(CloudService.AccountPromptCloudKey, false),
            ["busy"] = AccountSignIn.Busy?.ToString().ToLowerInvariant(), ["fromCloudOffer"] = AccountSignIn.FromCloudOffer,
            ["errors"] = new JsonObject { ["cloud"] = AccountSignIn.Error(AccountSignIn.Target.Cloud), ["company"] = AccountSignIn.Error(AccountSignIn.Target.Company) },
            ["transcriptionEngine"] = host.Settings.TranscriptionEngine, ["provider"] = host.Settings.ChosenProvider?.Code(),
            ["cloudAccount"] = cloud is null ? null : new JsonObject
            {
                ["email"] = cloud.Email, ["workspace"] = cloud.CurrentWorkspace, ["workspaceName"] = cloud.WorkspaceName, ["plan"] = cloud.PlanName,
                ["workspaces"] = new JsonArray([.. cloud.Workspaces.Select(w => (JsonNode)new JsonObject { ["id"] = w.Id, ["kind"] = w.Kind, ["name"] = w.Name })]),
                ["transcribeMinutes"] = cloud.TranscribeMinutes is { } t ? new JsonObject { ["used"] = t.Used, ["limit"] = t.Limit } : null,
                ["summaries"] = cloud.Summaries is { } m ? new JsonObject { ["used"] = m.Used, ["limit"] = m.Limit } : null,
                ["resetsAt"] = cloud.ResetsAt, ["pricing"] = cloud.PricingUrl, ["accountPage"] = cloud.AccountUrl,
            },
        };
    }

    static JsonNode? Shares(AppHost host, MainWindow? main, string[] args)
    {
        if (args.Length == 0) return null;
        long? Id(int i) => args.Length > i && long.TryParse(args[i], out var v) ? v : null;
        var controller = host.Controller;
        switch (args[0])
        {
            // 帳號（M§109.6）：account（狀態）、accountprompt [reset]（打開舊用戶的對話框；reset 清掉「跳過了」再照規則判斷）、
            // cloudaccount（重拿雲端的帳號資料）、workspace <id>（換工作區）、accountsignin cloud|company [網址]、accountcancel
            case "account": return Account(host);
            case "accountprompt":
                if (args.Length > 1 && args[1] == "reset")
                {
                    host.Settings.Remove(CloudService.AccountPromptShownKey);
                    host.Settings.Remove(CloudService.AccountPromptCloudKey);
                    host.Post(App.Current.PromptAccountIfNeeded);
                }
                else host.Post(() => _ = App.Current.ShowAccountDialog());
                return Ok;
            case "cloudaccount":
                return Later(async () =>
                {
                    await host.Enterprise.RefreshCloudAccount(force: true);
                    return Account(host);
                });
            case "workspace" when args.Length > 1:
            {
                var workspace = args[1];
                return Later(async () =>
                {
                    await host.Enterprise.SelectWorkspace(workspace);
                    return Account(host);
                });
            }
            case "accountsignin" when args.Length > 1:
            {
                var target = args[1] == "cloud" ? AccountSignIn.Target.Cloud : AccountSignIn.Target.Company;
                if (args.Length > 2) AccountSignIn.CompanyUrl = args[2];
                host.Post(() => AccountSignIn.Start(host, target, AccountSignIn.Origin.Settings));
                return Ok;
            }
            case "accountcancel": host.Post(() => AccountSignIn.Cancel(host)); return Ok;
            // cloudoffer <會議 id> [信箱]（R148、M§125.1，同 Mac）：選那場、打開「用拾音雲端整理」的確認（用 dialogui 按）；
            // 有信箱時這次的雲端登入用伺服器開發用的登入（同 enterprise login），不開瀏覽器。結果看 account 的 provider、errors.cloud
            case "cloudoffer" when Id(1) is long offerId && main is not null:
                AccountSignIn.DebugDevEmail = args.Length > 2 ? args[2] : null;
                main.Reveal(offerId);
                host.Post(() => _ = main.NotesTabs.ConfirmCloudOffer(offerId));
                return Ok;
            // cloudspeed <會議 id> [信箱]（R176、W§11.95）：轉得慢時的推薦，同按「用拾音雲端轉錄…」（確認用 dialogui 按）；信箱同 cloudoffer。
            // cloudspeedrow <會議 id>：那一行現在的樣子；cloudspeedno <會議 id>：按「不用」或「知道了」
            case "cloudspeed" when Id(1) is long slowId && main is not null:
                AccountSignIn.DebugDevEmail = args.Length > 2 ? args[2] : null;
                host.Post(() => _ = main.ConfirmCloudSpeed(slowId));
                return Ok;
            case "cloudspeedrow" when Id(1) is long rowId:
            {
                var job = host.Runner.ShownJob(rowId);
                return new JsonObject
                {
                    ["row"] = host.CloudSpeed.For(rowId).ToString(), ["problem"] = host.CloudSpeed.Current?.Text, ["dismissed"] = host.CloudSpeed.Dismissed,
                    ["here"] = job?.Here, ["leftCloud"] = job?.LeftCloud, ["seconds"] = job?.AudioSeconds, ["remaining"] = job?.Remaining?.TotalSeconds,
                    ["progress"] = job?.Progress, ["server"] = job?.Server?.Text, ["engine"] = host.Settings.TranscriptionEngine,
                    ["payload"] = host.Db.LatestJob(rowId)?.Payload, ["busy"] = AccountSignIn.Busy?.ToString(),
                };
            }
            case "cloudspeedno" when Id(1) is long noId:
                host.Post(() => { if (host.CloudSpeed.For(noId) == CloudSpeed.Row.Problem) host.CloudSpeed.Acknowledge(noId); else host.CloudSpeed.Dismiss(); main?.RefreshStatus(); });
                return Ok;
            // share <會議 id> <JSON 選項> [nowait]：同按「分享」（不開對話框）；選項 {"emails": [...], "link": "company|team|password|public", "password": "…",
            // "viewOnly": true, "days": 7, "contents": {...}}。
            // 回傳 ok、error、shareId、notAdded（沒加進名單的信箱）；nowait 時馬上回，結果用 shareresult 拿（測 sharecancel）
            case "share" when Id(1) is long meetingId && args.Length > 2:
            {
                var options = JsonNode.Parse(args[2]) as JsonObject ?? [];
                var emails = (options["emails"] as JsonArray ?? []).Select(e => e?.GetValue<string>() ?? "").Where(e => e.Length > 0).ToList();
                var c = options["contents"] as JsonObject;
                var contents = new EnterpriseShares.Contents(c?["audio"]?.GetValue<bool>() ?? true, c?["userNotes"]?.GetValue<bool>() ?? true, c?["documents"]?.GetValue<bool>() ?? true);
                var link = options["link"]?.GetValue<string>();
                var password = options["password"]?.GetValue<string>();
                var viewOnly = options["viewOnly"]?.GetValue<bool>() ?? false;
                int? days = options["days"] is JsonValue d ? d.GetValue<int>() : null;
                async Task<JsonNode> Run()
                {
                    string? error = null;
                    void Capture(string e) => error = e;
                    controller.Error += Capture;
                    try
                    {
                        var back = await controller.ShareMeeting(meetingId, emails, link, days, contents, password, viewOnly);
                        var id = controller.ShareId(meetingId);
                        return lastShare = new JsonObject
                        {
                            ["ok"] = id is not null, ["error"] = error ?? "", ["shareId"] = id ?? "", ["notAdded"] = new JsonArray([.. back.Select(e => (JsonNode)e)]),
                        };
                    }
                    finally { controller.Error -= Capture; }
                }
                lastShare = null;
                if (args.Length > 3 && args[3] == "nowait")
                {
                    _ = Run();
                    return Ok;
                }
                return Later(Run);
            }
            case "shareresult": return lastShare?.DeepClone() ?? new JsonObject { ["pending"] = true };
            // importlink [文字]：打開「從網址匯入」，有文字就先填好；importlinkstate：對話框的狀態（M§99.6）
            case "importlink" when main is not null:
                host.Post(() => main.ShowLinkImport(string.Join(' ', args.Skip(1))));
                return Ok;
            // dropurl <網址>：同從瀏覽器拖網址進主視窗（M§131.8）
            case "dropurl" when main is not null:
                host.Post(() => main.DropUrl(null, string.Join(' ', args.Skip(1))));
                return Ok;
            case "importlinkstate": return ImportLinkDialog.DebugState?.DeepClone() ?? new JsonObject { ["open"] = false };
            // importlinkpassword <密碼>：等於在「從網址匯入」的密碼欄位輸入、按「確定」（R137.1）
            case "importlinkpassword" when args.Length > 1 && ImportLinkDialog.DebugSubmitPassword is { } submit:
            {
                var secret = args[1];
                host.Post(() => submit(secret));
                return Ok;
            }
            // 從網址匯入（M§131.7，名稱同 Mac）：importlinkgo 等於勾同意再按「同意並繼續」或在預覽按「匯入」；mediaconsent on|off；
            // mediatool install|delete|check：yt-dlp 裝、刪、看版本
            case "importlinkgo" when ImportLinkDialog.DebugGo is { } go:
                host.Post(go);
                return Ok;
            // mediaconsent on|off：off 同設定的「撤回同意」，排著的、下載中的也取消（R156.3）
            case "mediaconsent":
                if (args.Length > 1 && args[1] == "on") MediaImport.SetConsent(host.Settings, true);
                else host.Controller.WithdrawMediaImportConsent();
                return Ok;
            case "mediatool":
            {
                var action = args.Length > 1 ? args[1] : "check";
                async Task<JsonNode> Tool()
                {
                    var result = new JsonObject();
                    try
                    {
                        if (action == "install") { await MediaTool.EnsureReady(host.Http, host.Paths, host.Settings, force: true); result["ok"] = true; }
                        else if (action == "delete") MediaTool.Remove(host.Paths, host.Settings);
                    }
                    catch (Exception e) { result["error"] = e.Message; }
                    result["installed"] = MediaTool.IsInstalled(host.Paths, host.Settings);
                    result["version"] = await MediaTool.InstalledVersion(host.Paths, host.Settings) ?? "";
                    result["size"] = MediaTool.InstalledSize(host.Paths, host.Settings);
                    return result;
                }
                return Later(Tool);
            }
            // sharelink <會議 id> <company|team|password|public|none> [密碼]：換連結的權限、改密碼、停止連結（R137.1）
            case "sharelink" when Id(1) is long linkId && args.Length > 2:
            {
                var access = args[2] == "none" ? null : args[2];
                var secret = args.Length > 3 ? args[3] : null;
                return Later(async () =>
                {
                    await controller.SetShareLink(linkId, access, secret);
                    var d = controller.ShareDetail(linkId);
                    return new JsonObject { ["link"] = d?.Link?.Url ?? "", ["access"] = d?.Link?.Access ?? "" };
                });
            }
            // shareviewonly <會議 id> <on|off>：只能看，不能下載或匯入（R137.2）
            case "shareviewonly" when Id(1) is long viewId && args.Length > 2:
            {
                var on = args[2] == "on";
                return Later(async () =>
                {
                    await controller.SetShareViewOnly(viewId, on);
                    return new JsonObject { ["viewOnly"] = controller.ShareDetail(viewId)?.ViewOnly ?? false };
                });
            }
            case "sharecancel": controller.CancelShare(); return Ok;
            // shareinfo <會議 id>：問伺服器這場的分享（名單、連結、期限、版本）
            case "shareinfo" when Id(1) is long infoId:
                return Later(async () =>
                {
                    await controller.LoadShareDetail(infoId);
                    var d = controller.ShareDetail(infoId);
                    return new JsonObject
                    {
                        ["shareId"] = controller.ShareId(infoId) ?? "", ["version"] = d?.Version ?? 0,
                        ["recipients"] = new JsonArray([.. (d?.Recipients ?? []).Select(r => (JsonNode)new JsonObject
                        {
                            ["email"] = r.Email, ["opened"] = r.OpenedAt is not null, ["imported"] = r.ImportedAt is not null,
                        })]),
                        ["link"] = d?.Link?.Url ?? "", ["access"] = d?.Link?.Access ?? "", ["expiresAt"] = d?.ExpiresAt ?? "", ["uploading"] = d?.Uploading ?? false,
                        ["viewOnly"] = d?.ViewOnly ?? false,
                        ["contents"] = new JsonObject { ["audio"] = d?.Contents.Audio ?? false, ["userNotes"] = d?.Contents.UserNotes ?? false, ["documents"] = d?.Contents.Documents ?? false },
                    };
                });
            case "shareupdate" when Id(1) is long updateId:
                return Later(async () =>
                {
                    await controller.UpdateShareContents(updateId);
                    return new JsonObject { ["version"] = controller.ShareDetail(updateId)?.Version ?? 0 };
                });
            case "sharestop" when Id(1) is long stopId:
                return Later(async () =>
                {
                    await controller.StopSharing(stopId);
                    return new JsonObject { ["ok"] = controller.ShareId(stopId) is null };
                });
            // sharedwithme：查新的分享（同啟動、回到前景），回傳清單
            case "sharedwithme":
                return Later(async () =>
                {
                    await controller.RefreshSharedWithMe();
                    return new JsonObject
                    {
                        ["items"] = new JsonArray([.. controller.SharedWithMe.Select(i => (JsonNode)new JsonObject
                        {
                            ["id"] = i.Id, ["title"] = i.Title, ["from"] = i.From.Email, ["version"] = i.Version, ["importedVersion"] = i.ImportedVersion ?? 0, ["isNew"] = i.IsNew,
                            ["viewOnly"] = i.ViewOnly,
                        })]),
                    };
                });
            // shareselect <分享 id>：側欄點那一場（右邊預覽）
            case "shareselect" when args.Length > 1 && main is not null: main.State.SelectShared(args[1]); return Ok;
            // shareimport <分享 id> [replace|copy]：同按「匯入」，回傳匯入的會議 id。之前匯入過時，replace 取代、copy 另存一份；
            // 沒給就跟按鈕一樣跳出問的對話框（不等結果）
            case "shareimport" when args.Length > 1:
            {
                if (controller.SharedWithMe.FirstOrDefault(i => i.Id == args[1]) is not { } item) return new JsonObject { ["error"] = "no such share" };
                if (args.Length < 3 && main is not null && controller.PreviousImports(item.Id).Count > 0)
                {
                    host.Post(() => main.ImportShared(item));
                    return Ok;
                }
                var replacing = args.Length > 2 && args[2] == "replace" ? controller.PreviousImports(item.Id) : [];
                return Later(async () =>
                {
                    long? revealed = null;
                    void Capture(long id) => revealed = id;
                    controller.Reveal += Capture;
                    try { await controller.ImportShared(item, main?.State.CurrentFolder, replacing); }
                    finally { controller.Reveal -= Capture; }
                    return new JsonObject { ["ok"] = revealed is not null, ["meetingId"] = revealed };
                });
            }
            // shareopen <shiyin://share?…>：等於點網頁的「用拾音打開」（會跳確認）
            case "shareopen" when args.Length > 1:
            {
                var url = args[1];
                host.Post(() => App.Current.OpenLink(url));
                return Ok;
            }
            // shareopensheet <會議 id> [email]：打開分享對話框（email：直接打開「用 email 寄出」那一頁）；
            // shareui add <信箱,…>｜share｜close｜link <權限|none> [密碼]｜viewonly on|off｜state：
            // 對話框裡填信箱、按「分享」、關掉、同時建立連結（R137）、只能看、看狀態
            case "shareopensheet" when Id(1) is long sheetId && main is not null:
                _ = ShareDialog.Show(main, sheetId, args.Length > 2 && args[2] == "email");
                return Ok;
            // shareemail <會議 id> <pdf,docx,shiyin>：做好「用 email 寄出」的附件、不開郵件程式，回傳主旨、內文、附件（R125.11）
            case "shareemail" when Id(1) is long emailId && args.Length > 2 && host.Db.Meeting(emailId) is { } emailMeeting:
            {
                var items = args[2].Split(',').Select(EmailDraft.Parse).OfType<EmailAttachment>().ToHashSet();
                return Later(async () =>
                {
                    var files = await controller.EmailAttachments(emailId, items);
                    return new JsonObject
                    {
                        ["subject"] = EmailDraft.Subject(emailMeeting),
                        ["body"] = EmailDraft.Body(emailMeeting, items.Contains(EmailAttachment.Shiyin)),
                        ["files"] = new JsonArray([.. files.Select(f => (JsonNode)new JsonObject { ["name"] = Path.GetFileName(f), ["bytes"] = new FileInfo(f).Length })]),
                    };
                });
            }
            case "shareui" when args.Length > 1 && ShareDialog.Current is { } dialog:
                switch (args[1])
                {
                    case "add" when args.Length > 2: dialog.DebugAddEmails(args[2].Split(',', StringSplitOptions.RemoveEmptyEntries)); break;
                    case "share": dialog.Share(); break;
                    case "close": dialog.Close(); break;
                    case "link" when args.Length > 2: dialog.DebugLink(args[2] == "none" ? "" : args[2], args.Length > 3 ? args[3] : null, null); break;
                    case "viewonly" when args.Length > 2: dialog.DebugLink(null, null, args[2] == "on"); break;
                    case "state": return dialog.DebugState;
                }
                return Ok;
        }
        return null;
    }
}
#endif
