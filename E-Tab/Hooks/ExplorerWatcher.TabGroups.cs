using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using ETab.Helpers;
using ETab.Models;
using ETab.WinAPI;
using SHDocVw;
using Shell32;
using static ETab.Helpers.UiText;

namespace ETab.Hooks;

public partial class ExplorerWatcher
{
    private sealed record TabGroupOpening(string Location, HashSet<nint> ExistingWindows);
    private volatile TabGroupOpening? _openingTabGroup;

    internal nint GetTabGroupSource()
    {
        var foreground = WinApi.GetForegroundWindow();
        if (Helper.IsFileExplorerWindow(foreground))
            return foreground;

        return Helper.GetAllExplorerWindows().FirstOrDefault(h =>
            WinApi.IsWindowVisible(h) && !Helper.HiddenWindows.ContainsKey(h) &&
            Helper.GetAllExplorerTabs(h).Any());
    }

    internal async Task<string[]> CaptureTabGroupAsync(nint frame)
    {
        if (!Helper.IsFileExplorerWindow(frame))
            throw new InvalidOperationException(T("Open a File Explorer window before saving its tabs.", "请先打开一个文件资源管理器窗口。"));

        await _toOpenWindowsLock.WaitAsync();
        var originalTab = GetActiveTabHandle(frame);
        try
        {
            var count = Helper.GetAllExplorerTabs(frame).Count();
            if (count == 0)
                throw new InvalidOperationException(T("Explorer has not exposed any tabs for this window.", "暂时无法读取此窗口的标签页。"));

            var folders = new List<string>(count);
            var visited = new HashSet<nint>();
            for (var index = 0; index < count; index++)
            {
                SelectTabByIndex(frame, index);
                var tab = await Helper.DoUntilNotDefaultAsync(() =>
                {
                    var active = GetActiveTabHandle(frame);
                    return visited.Contains(active) ? 0 : active;
                }, 900, 30);
                if (tab == 0 || Helper.GetAllExplorerTabs(frame).Count() != count)
                    throw new InvalidOperationException(T("Explorer's tab order could not be read. Keep the window open and try again.", "无法读取标签顺序，请保持窗口打开后重试。"));

                var browser = await Helper.DoUntilNotDefaultAsync(() => FindGroupTabAsync(frame, tab), 900, 40);
                var location = browser == null ? null : TryReadGroupLocation(browser);
                if (string.IsNullOrWhiteSpace(location))
                    throw new InvalidOperationException(T($"The location of tab {index + 1} could not be read.", $"无法读取第 {index + 1} 个标签页的位置。"));

                visited.Add(tab);
                folders.Add(location);
            }

            return folders.ToArray();
        }
        finally
        {
            try
            {
                if (originalTab != 0 && GetActiveTabHandle(frame) != originalTab)
                    await SelectTabByHandle(frame, originalTab);
            }
            finally
            {
                _toOpenWindowsLock.Release();
            }
        }
    }

    internal async Task<IReadOnlyList<string>> RestoreTabGroupAsync(IReadOnlyList<string> folders)
    {
        var failures = new List<string>();
        await _toOpenWindowsLock.WaitAsync();
        try
        {
            nint frame = 0;
            foreach (var folder in folders)
            {
                MarkActivity();
                try
                {
                    if (Path.IsPathFullyQualified(folder) &&
                        !await Task.Run(() => Directory.Exists(folder)).WaitAsync(TimeSpan.FromSeconds(3)))
                    {
                        failures.Add(folder);
                        continue;
                    }

                    if (frame == 0)
                    {
                        frame = await OpenTabGroupWindowAsync(folder);
                        if (frame != 0) continue;
                    }
                    else if (Helper.IsFileExplorerWindow(frame) && await AppendGroupTabAsync(frame, folder))
                    {
                        continue;
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn($"Restoring tab group folder '{folder}' failed: {ex.Message}");
                }

                failures.Add(folder);
            }

            if (frame != 0 && WinApi.IsWindow(frame))
                WinApi.RestoreWindowToForeground(frame);
            return failures;
        }
        finally
        {
            _toOpenWindowsLock.Release();
        }
    }

    private async Task<nint> OpenTabGroupWindowAsync(string folder)
    {
        // Explorer can recycle a hidden standby frame when asked for a new window.
        var opening = new TabGroupOpening(folder,
            Helper.GetAllExplorerWindows().Where(WinApi.IsWindowVisible).ToHashSet());
        _openingTabGroup = opening;
        try
        {
            Helper.BypassWinForegroundRestrictions();
            var shell = new Shell();
            try { shell.ShellExecute(folder, "", "", "opennewwindow"); }
            finally { Marshal.ReleaseComObject(shell); }
            return await Helper.DoUntilNotDefaultAsync(() =>
            {
                foreach (var (browser, info) in SnapshotGroupBrowsers())
                {
                    if (info.Handle != 0 && !opening.ExistingWindows.Contains(info.Handle) &&
                        WinApi.IsWindowVisible(info.Handle) &&
                        IsGroupLocation(TryReadGroupLocation(browser), folder))
                        return info.Handle;
                }

                return 0;
            }, 4_000, 50);
        }
        finally
        {
            _openingTabGroup = null;
        }
    }

    private async Task<bool> AppendGroupTabAsync(nint frame, string folder)
    {
        var existing = SnapshotGroupBrowsers().Select(entry => entry.Browser).ToHashSet();
        var currentTabs = Helper.GetAllExplorerTabs(frame).ToHashSet();
        await RequestToOpenNewTab(frame, lockToOpenWindows: false);
        var browser = await Helper.DoUntilNotDefaultAsync(async () =>
        {
            foreach (var (candidate, info) in SnapshotGroupBrowsers())
            {
                if (info.Handle != frame || existing.Contains(candidate)) continue;
                var handle = await GetTabHandle(candidate, refresh: true);
                if (handle != 0 && !currentTabs.Contains(handle) && WinApi.GetParent(handle) == frame)
                    return candidate;
            }

            return null;
        }, 4_000, 50);
        if (browser == null) return false;

        await Navigate(browser, folder);
        return await Helper.DoUntilNotDefaultAsync(
            () => IsGroupLocation(TryReadGroupLocation(browser), folder), 4_000, 100);
    }

    private async Task<InternetExplorer?> FindGroupTabAsync(nint frame, nint tab)
    {
        foreach (var (browser, info) in SnapshotGroupBrowsers())
        {
            if (info.Handle == frame && await GetTabHandle(browser, refresh: true) == tab)
                return browser;
        }

        return null;
    }

    private (InternetExplorer Browser, WindowInfo Info)[] SnapshotGroupBrowsers()
    {
        lock (_windowEntryDictLock)
            return _windowEntryDict.Keys.Select(browser => (browser, _windowEntryDict[browser].Value)).ToArray();
    }

    private static string? TryReadGroupLocation(InternetExplorer browser)
    {
        try { return GetLocation(browser); }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException or NullReferenceException) { return null; }
    }

    private bool IsGroupLocation(string? actual, string expected) =>
        !string.IsNullOrWhiteSpace(actual) &&
        (StringComparer.OrdinalIgnoreCase.Equals(actual, expected) ||
         _shellPathComparer.IsEquivalent(actual, expected));
}
