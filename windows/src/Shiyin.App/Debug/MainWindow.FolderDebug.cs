#if DEBUG
using Microsoft.UI.Xaml.Controls;
using Shiyin.Services;

namespace Shiyin.App;

/// <summary>
/// DEBUG 的 folderstate（R153、M§128.5，格式同 Mac 的 MenuEntry.debugTitles、sidebarFolderLines）：選單的項目、側欄「資料夾」那一段看得到的行。
/// 縮排用全形空白（一層一格），打勾加「（✓）」、停用加「（停用）」、紅字加「（紅）」、右邊的提示加「（…）」，子選單寫成「移到… ▸ 項目」
/// </summary>
public sealed partial class MainWindow
{
    public List<string> DebugFolderMenu(long folder)
    {
        var menu = new MenuFlyout();
        FillFolderMenu(menu, folder);
        return DebugTitles(menu.Items, "");
    }

    public List<string> DebugMeetingMenu(long id)
    {
        var menu = new MenuFlyout();
        FillRowMenu(menu, id, single: true);
        return DebugTitles(menu.Items, "");
    }

    /// <summary>底部的提示（開著時）</summary>
    public string DebugNotice => toast.IsOpen ? toast.Message ?? "" : "";

    static List<string> DebugTitles(IEnumerable<MenuFlyoutItemBase> items, string prefix)
    {
        var lines = new List<string>();
        foreach (var item in items)
        {
            switch (item)
            {
                case MenuFlyoutSeparator:
                    lines.Add(prefix + "——");
                    break;
                case MenuFlyoutSubItem sub:
                    lines.Add(prefix + sub.Text + (sub.IsEnabled ? "" : "（停用）"));   // l10n-skip
                    lines.AddRange(DebugTitles(sub.Items, prefix + sub.Text + " ▸ "));
                    break;
                case MenuFlyoutItem row:
                    var indent = (int)Math.Round(Math.Max(0, row.Margin.Left - 4) / LevelIndent);
                    var check = row.Icon is FontIcon { Glyph: "" } || row.Icon is SymbolIcon { Symbol: Symbol.Accept };
                    // 紅字：Ui.DangerItem 自己設了 Foreground（一般的項目照平台）
                    var red = row.ReadLocalValue(Control.ForegroundProperty) != Microsoft.UI.Xaml.DependencyProperty.UnsetValue;
                    lines.Add(prefix + new string('　', indent) + row.Text
                        + (row.KeyboardAcceleratorTextOverride is { Length: > 0 } hint ? $"（{hint}）" : "") + (red ? "（紅）" : "")   // l10n-skip
                        + (check ? "（✓）" : "") + (row.IsEnabled ? "" : "（停用）"));   // l10n-skip
                    break;
            }
        }
        return lines;
    }

    /// <summary>側欄「資料夾」那一段看得到的行（同 BuildFolders 的順序）：▾／▸ 名稱，展開的會議「· 標題」、「顯示全部 N 場」、「（沒有會議）」</summary>
    public List<string> DebugSidebarLines()
    {
        var tree = State.FolderTree;
        var layout = SidebarDrag.Tree(host.Settings, tree);
        var expanded = SidebarCollapse.Expanded(host.Settings);
        var lines = new List<string>();
        string Indent(int level) => new('　', level);
        void Add(long? parent, int level)
        {
            foreach (var (folder, _) in layout.Where(x => tree.Parent(x.Folder.Id) == parent))
            {
                var key = SidebarCollapse.FolderKey(folder.Id);
                var open = expanded.Contains(key);
                lines.Add(Indent(level) + (open ? "▾ " : "▸ ") + folder.Name);
                if (!open) continue;
                Add(folder.Id, level + 1);
                // 「顯示全部 N 場」照連子資料夾的場數（同 AddPeek、Mac 的 folderTotal）
                var rows = SidebarCollapse.PeekRows(State.Meetings, folder.Id);
                var inTree = tree.WithDescendants(folder.Id);
                var total = State.Meetings.Count(m => m.Meeting.FolderId is long f && inTree.Contains(f));
                if (rows.Count == 0 && !tree.HasChildren(folder.Id))
                {
                    lines.Add(Indent(level + 1) + "（沒有會議）");   // l10n-skip
                    continue;
                }
                lines.AddRange(rows.Take(SidebarCollapse.PeekCount).Select(r => Indent(level + 1) + "· " + r.Meeting.DisplayTitle));
                if (total > Math.Min(rows.Count, SidebarCollapse.PeekCount)) lines.Add(Indent(level + 1) + $"顯示全部 {total} 場");   // l10n-skip
            }
        }
        if (SidebarCollapse.IsSectionExpanded(host.Settings, "folders")) Add(null, 0);
        return lines;
    }
}
#endif
