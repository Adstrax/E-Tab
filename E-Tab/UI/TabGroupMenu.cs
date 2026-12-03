using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Forms;
using ETab.Helpers;
using ETab.Hooks;
using ETab.Managers;
using static ETab.Helpers.UiText;

namespace ETab.UI;

internal sealed class TabGroupMenu(ExplorerWatcher watcher, ToolStripRenderer renderer)
{
    private bool _busy;

    internal ToolStripMenuItem CreateItem()
    {
        var item = new ToolStripMenuItem(T("Tab groups…", "标签组…")) { DropDown = CreateDropDown() };
        item.DropDownItems.Add(new ToolStripMenuItem(T("Loading…", "正在加载…")) { Enabled = false });
        item.DropDownOpening += (_, _) => Populate(item);
        return item;
    }

    private ToolStripDropDownMenu CreateDropDown()
    {
        var menu = new ToolStripDropDownMenu
        {
            Renderer = renderer, ShowCheckMargin = false, ShowImageMargin = false,
        };
        TrayIcon.ConfigureDropDown(menu, isSubmenu: true);
        return menu;
    }

    private void Populate(ToolStripMenuItem item)
    {
        while (item.DropDownItems.Count > 0)
        {
            var previous = item.DropDownItems[0];
            item.DropDownItems.RemoveAt(0);
            previous.Dispose();
        }

        if (_busy)
        {
            item.DropDownItems.Add(new ToolStripMenuItem(T("Working…", "正在处理…")) { Enabled = false });
            return;
        }

        try
        {
            var source = watcher.GetTabGroupSource();
            var groups = TabGroupStore.Load();
            var save = ActionItem(T("Save current window…", "保存当前窗口…"), () => RunAsync(async () =>
            {
                var folders = await watcher.CaptureTabGroupAsync(source);
                Edit(groups, -1, new TabGroup("", folders));
            }));
            save.Enabled = source != 0;
            item.DropDownItems.Add(save);
            item.DropDownItems.Add(ActionItem(T("New group…", "新建标签组…"),
                () => Run(() => Edit(groups, -1, new TabGroup("", [])))));

            if (groups.Count == 0) return;

            var manage = new ToolStripMenuItem(T("Manage groups…", "管理标签组…")) { DropDown = CreateDropDown() };
            for (var i = 0; i < groups.Count; i++)
            {
                var index = i;
                var group = groups[index];
                var actions = new ToolStripMenuItem(MenuName(group.Name)) { DropDown = CreateDropDown() };
                actions.DropDownItems.Add(ActionItem(T("Edit folders and order…", "编辑文件夹和顺序…"),
                    () => Run(() => Edit(groups, index, group))));
                var update = ActionItem(T("Update from window…", "从当前窗口更新…"), () => RunAsync(async () =>
                {
                    var folders = await watcher.CaptureTabGroupAsync(source);
                    Edit(groups, index, new TabGroup(group.Name, folders));
                }));
                update.Enabled = source != 0;
                actions.DropDownItems.Add(update);
                actions.DropDownItems.Add(ActionItem(T("Delete…", "删除…"), () => Run(() =>
                {
                    if (MessageBox.Show(T($"Delete '{group.Name}'?", $"删除“{group.Name}”？"), Caption,
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    {
                        groups.RemoveAt(index);
                        TabGroupStore.Save(groups);
                    }
                })));
                manage.DropDownItems.Add(actions);
            }

            item.DropDownItems.Add(manage);
            item.DropDownItems.Add(new ToolStripSeparator());
            foreach (var group in groups)
            {
                var restore = ActionItem(MenuName(group.Name), () => RunAsync(async () =>
                {
                    var failed = await watcher.RestoreTabGroupAsync(group.Folders);
                    if (failed.Count > 0)
                        MessageBox.Show(T("Could not restore:\n\n", "以下文件夹未能恢复：\n\n") + string.Join("\n", failed),
                            Caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }));
                restore.ShortcutKeyDisplayString = group.Folders.Length.ToString();
                item.DropDownItems.Add(restore);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Loading tab groups failed: " + ex.Message);
            item.DropDownItems.Add(new ToolStripMenuItem(T("Could not load tab groups", "无法加载标签组"))
                { Enabled = false, ToolTipText = ex.Message });
        }
    }

    private static string MenuName(string name) => name.Replace("&", "&&");
    private static string Caption => T("E-Tab · Tab groups", "E-Tab · 标签组");

    private static ToolStripMenuItem ActionItem(string title, Action action)
    {
        var item = new ToolStripMenuItem(title);
        item.Click += (_, _) => action();
        return item;
    }

    private static void Edit(List<TabGroup> groups, int index, TabGroup group)
    {
        using var editor = new TabGroupEditor(group, name => groups.Exists(candidate =>
            !ReferenceEquals(candidate, index >= 0 ? groups[index] : null) &&
            string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase)));
        if (editor.ShowDialog() != DialogResult.OK || editor.Result is not { } updated) return;
        if (index < 0) groups.Add(updated);
        else groups[index] = updated;
        TabGroupStore.Save(groups);
    }

    private void Run(Action action) => RunAsync(() =>
    {
        action();
        return Task.CompletedTask;
    });

    private async void RunAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        try { await action(); }
        catch (Exception ex)
        {
            Log.Warn("Tab group operation failed: " + ex.Message);
            MessageBox.Show(ex.Message, Caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { _busy = false; }
    }
}
