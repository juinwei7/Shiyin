#if DEBUG
using System.Text.Json.Nodes;
using Shiyin.Services;

namespace Shiyin.App.Debug;

/// <summary>子資料夾（R153、M§128.5，名稱同 Mac 的 DebugControl）：資料夾參數、folderstate</summary>
public static partial class ControlPipe
{
    /// <summary>資料夾參數：#&lt;id&gt;、名稱（同名的有好幾個時照路徑排第一個）、完整路徑「A / B」（同 Mac 的 named）</summary>
    static long? FolderNamed(AppHost host, string text)
    {
        var tree = host.Db.LoadFolderTree();
        if (text.StartsWith('#') && long.TryParse(text[1..], out var id)) return tree.Contains(id) ? id : null;
        return tree.Find(text) is [var found, ..] ? found : null;
    }

    /// <summary>
    /// folderstate（同 Mac；Mac 寫到檔案，這裡直接回 JSON）：每個資料夾照路徑（id、名稱、上層、完整路徑、層、子樹高度、場數〔直接放的、含子資料夾的〕、
    /// 展開了沒、能不能新增子資料夾、能不能共用、「⋯」選單的項目），側欄看得到的行、側欄的順序、選到的會議和它的選單、分組、只看資料夾時的列表、
    /// 會議的資料夾路徑、開著的改名彈窗和確認、底部的提示
    /// </summary>
    static JsonObject FolderState(AppHost host, MainWindow? main)
    {
        var tree = host.Db.LoadFolderTree();
        var meetings = host.Db.MeetingRows();
        var state = main?.State;
        int Total(long id)
        {
            var scope = tree.WithDescendants(id);
            return meetings.Count(m => m.Meeting.FolderId is long f && scope.Contains(f));
        }
        static JsonArray Strings(IEnumerable<string> items) => new([.. items.Select(x => (JsonNode)x)]);
        return new JsonObject
        {
            ["folders"] = new JsonArray([.. tree.Ordered().Select(x =>
            {
                var id = x.Folder.Id;
                return (JsonNode)new JsonObject
                {
                    ["id"] = id, ["name"] = x.Folder.Name, ["parent"] = tree.Parent(id), ["path"] = tree.PathText(id), ["depth"] = tree.Depth(id),
                    ["height"] = tree.Height(id), ["shared"] = x.Folder.Shared, ["cloudId"] = x.Folder.CloudId ?? "",
                    ["count"] = meetings.Count(m => m.Meeting.FolderId == id), ["total"] = Total(id),
                    ["expanded"] = SidebarCollapse.IsRowExpanded(host.Settings, SidebarCollapse.FolderKey(id)),
                    ["canAddSubfolder"] = tree.CreateProblem(id) is null, ["canShare"] = tree.CanShare(id),
                    ["menu"] = main is null ? new JsonArray() : Strings(main.DebugFolderMenu(id)),
                };
            })]),
            ["sidebar"] = main is null ? new JsonArray() : Strings(main.DebugSidebarLines()),
            ["sidebarOrder"] = main is null ? new JsonArray() : Strings(main.SidebarKeys()),
            ["selection"] = state?.Selection,
            ["meetingMenu"] = main is not null && state?.Selection is long selected ? Strings(main.DebugMeetingMenu(selected)) : new JsonArray(),
            ["grouping"] = state?.EffectiveGrouping.Code() ?? "",
            ["groups"] = new JsonArray([.. (state?.Groups ?? []).Select(g => (JsonNode)new JsonObject
            {
                ["id"] = g.Id, ["title"] = g.Title, ["rows"] = new JsonArray([.. g.Rows.Select(r => (JsonNode)r.Id)]),
            })]),
            ["folderFilter"] = state?.FolderFilter,
            ["folderFilterPath"] = tree.PathText(state?.FolderFilter),
            ["filtered"] = new JsonArray([.. (state?.FilteredMeetings ?? []).Select(r => (JsonNode)r.Id)]),
            ["meetings"] = new JsonArray([.. meetings.Select(m => (JsonNode)new JsonObject
            {
                ["id"] = m.Id, ["title"] = m.Meeting.DisplayTitle, ["folderId"] = m.Meeting.FolderId, ["folderPath"] = tree.PathText(m.Meeting.FolderId),
            })]),
            ["rename"] = Dialogs.RenamingTarget?.Key ?? "",
            ["confirmation"] = new JsonObject { ["title"] = Dialogs.OpenSheet ?? "", ["deletingFolder"] = main?.DeletingFolder },
            ["noticeMessage"] = main?.DebugNotice ?? "",
            ["errorMessage"] = "",
        };
    }
}
#endif
