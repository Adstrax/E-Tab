using ETab.Helpers;
using ETab.Hooks;
using ETab.Managers;
using ETab.WinAPI;
using System.IO;
using System.Windows.Forms;

internal static class TabGroupSmoke
{
    public static int Run()
    {
        var result = 1;
        var thread = new Thread(() =>
        {
            var original = Helper.GetAllExplorerWindows().Where(WinApi.IsWindowVisible).ToHashSet();
            var root = Directory.CreateTempSubdirectory("ETabTabGroups");
            var paths = new[] { "Third", "First", "Third", "Second" }
                .Select(name => root.CreateSubdirectory(name).FullName).ToArray();
            var started = false;
            Application.Idle += async (_, _) =>
            {
                if (started) return;
                started = true;
                nint frame = 0;
                try
                {
                    using var watcher = new ExplorerWatcher();
                    if (SettingsManager.AutoMerge) watcher.StartHook();
                    var missing = Path.Combine(root.FullName, "Missing");
                    var failed = await watcher.RestoreTabGroupAsync([missing, .. paths]);
                    if (!failed.SequenceEqual([missing]))
                        throw new InvalidOperationException("Unexpected restore result: " + string.Join(", ", failed));

                    frame = Helper.GetAllExplorerWindows().Single(h =>
                        !original.Contains(h) && Helper.GetAllExplorerTabs(h).Count() == paths.Length);
                    watcher.SelectTabByIndex(frame, 2);
                    await Task.Delay(200);
                    var active = WinApi.FindWindowEx(frame, 0, "ShellTabWindowClass", null);
                    var restored = await watcher.CaptureTabGroupAsync(frame);
                    if (!restored.SequenceEqual(paths, StringComparer.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Wrong tab order: " + string.Join(", ", restored));
                    if (WinApi.FindWindowEx(frame, 0, "ShellTabWindowClass", null) != active)
                        throw new InvalidOperationException("Capture did not restore the active tab.");

                    Console.WriteLine("PASS restore and capture ordered Explorer tabs with a repeated and a missing folder");
                    result = 0;
                }
                catch (Exception ex) { Console.Error.WriteLine(ex); }
                finally
                {
                    if (frame != 0) WinApi.PostMessage(frame, WinApi.WM_CLOSE, 0, 0);
                    Application.ExitThread();
                }
            };
            Application.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }
}
