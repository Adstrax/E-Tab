using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ETab.Helpers;
using ETab.Hooks;
using ETab.Managers;
using ETab.UI;
using ETab.WinAPI;
using static ETab.Helpers.UiText;

namespace ETab;

/// <summary>
/// Minimal WinForms tray icon. The tray menu is rarely inspected, so the menu
/// is a plain system-themed context menu. The tray icon itself is drawn at the
/// exact physical size the notification area uses at the current DPI so it
/// stays crisp (no downscaling) and fills the cell (not small).
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private static readonly TimeSpan FirstAutomaticUpdateCheckDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan AutomaticUpdateCheckInterval = TimeSpan.FromHours(6);

    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _icon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _autoStartItem;
    private readonly ToolStripMenuItem _autoMergeItem;
    private readonly ToolStripMenuItem _autoUpdateItem;
    private readonly ToolStripMenuItem _installUpdateItem;
    private readonly ToolStripMenuItem _updateItem;
    private readonly HotkeyWindow? _hotkey;
    private readonly ExplorerWatcher _watcher;
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private CancellationTokenSource? _automaticUpdateCancellation;
    private Task? _automaticUpdateTask;
    private UpdateInfo? _downloadedUpdate;
    private string? _downloadedUpdatePath;
    private bool _updateOperationInProgress;
    private bool _disposed;

    public TrayIcon(ExplorerWatcher watcher)
    {
        _watcher = watcher;
        _icon = LoadTrayIcon();
        var version = UpdateManager.DisplayVersion;
        var isPreviewBuild = UpdateManager.IsPreviewVersion;
        _notifyIcon = new NotifyIcon
        {
            Icon = _icon,
            Text = TrayTooltip(),
            Visible = true,
        };

        _autoStartItem = new ToolStripMenuItem("Start with Windows") { CheckOnClick = true };
        _autoStartItem.Click += (_, _) => AutoStartManager.SetEnabled(_autoStartItem.Checked);

        _autoMergeItem = new ToolStripMenuItem("Auto-merge new windows") { CheckOnClick = true };
        _autoMergeItem.Checked = _watcher.IsHookActive;
        _autoMergeItem.Click += (_, _) =>
        {
            if (_autoMergeItem.Checked) _watcher.StartHook();
            else _watcher.StopHook();
            Log.Info("Auto-merge setting changed to " + _autoMergeItem.Checked);
        };

        _autoUpdateItem = new ToolStripMenuItem("Automatic updates")
        {
            CheckOnClick = true,
            Checked = SettingsManager.AutoUpdate,
        };
        _autoUpdateItem.Click += (_, _) =>
        {
            SettingsManager.AutoUpdate = _autoUpdateItem.Checked;
            Log.Info("Automatic update setting changed to " + _autoUpdateItem.Checked);

            if (_autoUpdateItem.Checked)
                StartAutomaticUpdates();
            else
                StopAutomaticUpdates();
        };

        var mergeAllItem = new ToolStripMenuItem("Merge all windows (Ctrl+Shift+E)");
        mergeAllItem.Click += (_, _) => _watcher.MergeAllWindowsNow();

        _installUpdateItem = new ToolStripMenuItem
        {
            Visible = false,
        };
        _installUpdateItem.Click += (_, _) => InstallDownloadedUpdate();

        _updateItem = new ToolStripMenuItem("Check for updates...");
        _updateItem.Click += async (_, _) => await CheckForUpdatesAsync();

        var exitItem = new ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => ExitApplication();

        var titleItem = new ToolStripMenuItem()
        {
            Enabled = false,
        };
        ApplyItemStyle(titleItem, isTitle: true);

        _menu = new ContextMenuStrip
        {
            ShowImageMargin = false,
            ShowCheckMargin = true,
            BackColor = FluentMenuRenderer.Background,
            ForeColor = FluentMenuRenderer.Text,
            Padding = new Padding(4),
        };
        _menu.Renderer = new FluentMenuRenderer();
        ConfigureDropDown(_menu);

        ApplyItemStyle(_autoStartItem, isTitle: false);
        ApplyItemStyle(_autoMergeItem, isTitle: false);
        ApplyItemStyle(_autoUpdateItem, isTitle: false);
        ApplyItemStyle(mergeAllItem, isTitle: false);
        ApplyItemStyle(_installUpdateItem, isTitle: false);
        ApplyItemStyle(_updateItem, isTitle: false);
        ApplyItemStyle(exitItem, isTitle: false);

        _menu.Items.Add(titleItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_autoStartItem);
        _menu.Items.Add(_autoMergeItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(mergeAllItem);
        var tabGroups = new TabGroupMenu(_watcher, _menu.Renderer).CreateItem();
        ApplyItemStyle(tabGroups, isTitle: false);
        _menu.Items.Add(tabGroups);
        var language = CreateChoiceMenu(
            () => SettingsManager.Language, value => SettingsManager.Language = value,
            (InterfaceLanguage.System, () => T("Follow system", "跟随系统")),
            (InterfaceLanguage.English, () => "English"),
            (InterfaceLanguage.SimplifiedChinese, () => "简体中文"));
        var appearance = CreateChoiceMenu(
            () => SettingsManager.Theme, value => SettingsManager.Theme = value,
            (InterfaceTheme.System, () => T("Follow system", "跟随系统")),
            (InterfaceTheme.Light, () => T("Light", "浅色")),
            (InterfaceTheme.Dark, () => T("Dark", "深色")));
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(language);
        _menu.Items.Add(appearance);
        _menu.Items.Add(_autoUpdateItem);
        _menu.Items.Add(_installUpdateItem);
        _menu.Items.Add(_updateItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);
        _menu.Opening += (_, _) => _autoStartItem.Checked = AutoStartManager.IsEnabled();
        _menu.Opening += (_, _) => _autoMergeItem.Checked = _watcher.IsHookActive;
        _menu.Opening += (_, _) => UpdateMenuState();
        _menu.Opening += (_, _) => RefreshLabels();
        RefreshLabels();

        _notifyIcon.ContextMenuStrip = _menu;
        _notifyIcon.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                _menu.Show(Cursor.Position);
        };

        _hotkey = new HotkeyWindow(_watcher, RestoreTrayIcon);
        StartAutomaticUpdates();

        string TrayTooltip() => isPreviewBuild
            ? T($"E-Tab {version} - Preview build", $"E-Tab {version} - 测试版")
            : T($"E-Tab {version} - Open folders in new tabs", $"E-Tab {version} - 在标签页中打开文件夹");

        void RefreshLabels()
        {
            _notifyIcon.Text = TrayTooltip();
            titleItem.Text = isPreviewBuild ? T($"E-Tab  v{version}  [PREVIEW]", $"E-Tab  v{version}  [测试版]") : $"E-Tab  v{version}";
            _autoStartItem.Text = T("Start with Windows", "开机自启");
            _autoMergeItem.Text = T("Auto-merge new windows", "自动合并新窗口");
            _autoUpdateItem.Text = T("Automatic updates", "自动更新");
            mergeAllItem.Text = T("Merge all windows (Ctrl+Shift+E)", "合并所有窗口 (Ctrl+Shift+E)");
            tabGroups.Text = T("Tab groups…", "标签组…");
            language.Text = T("Language", "语言");
            appearance.Text = T("Appearance", "外观");
            exitItem.Text = T("Exit", "退出");
            if (!_updateOperationInProgress) _updateItem.Text = T("Check for updates…", "检查更新…");
            if (_downloadedUpdate is { } update)
                _installUpdateItem.Text = T($"Restart to install v{update.Version.ToString(3)}", $"重启并安装 v{update.Version.ToString(3)}");
        }

        ToolStripMenuItem CreateChoiceMenu<TChoice>(Func<TChoice> current, Action<TChoice> set,
            params (TChoice Value, Func<string> Label)[] choices) where TChoice : struct, Enum
        {
            var popup = new ToolStripDropDownMenu
            {
                Renderer = _menu.Renderer, ShowImageMargin = false, ShowCheckMargin = true,
            };
            ConfigureDropDown(popup, isSubmenu: true);
            var parent = new ToolStripMenuItem { DropDown = popup };
            ApplyItemStyle(parent, isTitle: false);
            foreach (var (value, label) in choices)
            {
                var choice = new ToolStripMenuItem { Text = label() };
                choice.Click += (_, _) =>
                {
                    set(value);
                    _notifyIcon.Text = TrayTooltip();
                };
                popup.Opening += (_, _) =>
                {
                    choice.Text = label();
                    choice.Checked = current().Equals(value);
                };
                parent.DropDownItems.Add(choice);
            }
            return parent;
        }
    }

    /// <summary>
    /// Builds the tray icon at the exact physical pixel size for the current DPI.
    /// Pixel-snapped, hard-edged two-folder mark (back folder + front folder)
    /// matching the app icon, with a green status dot at 24px and up.
    /// </summary>
    private static Icon LoadTrayIcon()
    {
        try
        {
            using var bmp = DrawTrayIcon(GetTrayIconSize());
            var hicon = bmp.GetHicon();
            try
            {
                using var temp = Icon.FromHandle(hicon);
                return (Icon)temp.Clone();
            }
            finally
            {
                DestroyIcon(hicon);
            }
        }
        catch
        {
            // Fall back to the default application icon if drawing fails.
            return (Icon)SystemIcons.Application.Clone();
        }
    }

    /// <summary>
    /// Physical pixel size of the tray icon for the current system DPI
    /// (16 logical px at 100%, scaled up on high-DPI displays).
    /// </summary>
    private static int GetTrayIconSize()
    {
        var dpi = GetDpiForSystem();
        if (dpi == 0)
            return Math.Max(32, SystemInformation.SmallIconSize.Width);
        // Draw at least 32px so the shell downscales (crisp) instead of
        // upscaling a tiny bitmap (blurry) for the tray/flyout cell.
        return Math.Max(32, (int)Math.Round(16.0 * dpi / 96.0));
    }


    private static Bitmap DrawTrayIcon(int size)
    {
        var scale = size / 256.0d;
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        // C2: a deck of two stacked tabs; mid-blue back peeks up-right, white
        // front sits on top. Anti-aliased and auto-centred so it fills the
        // square cell at any DPI and never looks small.
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);

        const double tab = 220, dx = 36, dy = -36, radius = 24; // ~92% fill
        var minX = Math.Min(0, dx);
        var minY = Math.Min(0, dy);
        var maxX = Math.Max(tab, dx + tab);
        var maxY = Math.Max(tab, dy + tab);
        var tx = size / 2.0 - (minX + maxX) / 2.0 * scale;
        var ty = size / 2.0 - (minY + maxY) / 2.0 * scale;

        using (var back = new SolidBrush(Color.FromArgb(255, 0, 120, 212)))
            FillRoundedRect(g, tx + dx * scale, ty + dy * scale, tab * scale, tab * scale, radius * scale, back);

        using (var front = new SolidBrush(Color.White))
            FillRoundedRect(g, tx, ty, tab * scale, tab * scale, radius * scale, front);

        return bmp;
    }

    private static void FillRoundedRect(Graphics g, double x, double y, double w, double h, double r, Brush brush)
    {
        using var path = RoundedRectPath((float)x, (float)y, (float)w, (float)h, (float)r);
        g.FillPath(brush, path);
    }

    private static GraphicsPath RoundedRectPath(float x, float y, float w, float h, float r)
    {
        var maxR = Math.Min(w / 2f, h / 2f);
        r = Math.Clamp(r, 1f, maxR);
        var path = new GraphicsPath();
        var d = r * 2f;
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint handle);

    private void ExitApplication()
    {
        // Never leave Explorer windows hidden when the app goes away.
        Helper.RestoreAllHiddenWindows();

        Log.Info("Exit requested from tray menu.");
        // Graceful exit so the watcher, hooks, COM objects and the single-instance
        // mutex are released (ApplicationContext.ExitThreadCore runs).
        Application.ExitThread();
    }

    private async Task CheckForUpdatesAsync()
    {
        if (_disposed || _updateOperationInProgress) return;
        if (_downloadedUpdate is not null)
        {
            PromptToInstallDownloadedUpdate();
            return;
        }

        _updateOperationInProgress = true;
        UpdateMenuState();
        try
        {
            _updateItem.Text = T("Checking for updates…", "正在检查更新…");

            var update = await UpdateManager.CheckAsync(_lifetimeCancellation.Token);
            if (update is null)
            {
                MessageBox.Show(
                    T($"E-Tab {UpdateManager.DisplayVersion} is up to date.", $"E-Tab {UpdateManager.DisplayVersion} 已是最新版本。"),
                    UpdateCaption,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            var answer = MessageBox.Show(
                T($"{update.DisplayName} is available.\n\nInstalled: {UpdateManager.DisplayVersion}\nLatest: {update.Version.ToString(3)}\n\nDownload it now? E-Tab will restart after installing the update.",
                  $"发现新版本 {update.DisplayName}。\n\n当前版本：{UpdateManager.DisplayVersion}\n最新版本：{update.Version.ToString(3)}\n\n现在下载吗？更新安装后 E-Tab 会重启。"),
                UpdateCaption,
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;

            _updateItem.Text = T("Downloading update…", "正在下载更新…");
            var downloadedExecutable = await UpdateManager.DownloadExecutableAsync(
                update,
                _lifetimeCancellation.Token);

            StoreDownloadedUpdate(update, downloadedExecutable, notifyUser: false);

            _updateItem.Text = T("Restarting to update…", "正在重启以安装更新…");
            UpdateManager.StartUpdater(downloadedExecutable);
            Log.Info($"Update {update.Version} was downloaded; restarting to install it.");
            ExitApplication();
        }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested)
        {
            // The app is exiting; there is nobody to show an error to.
        }
        catch (Exception ex)
        {
            Log.Error("Checking for or downloading an update failed.", ex);
            MessageBox.Show(
                T("E-Tab could not check for or download the update.\n\n", "E-Tab 无法检查或下载更新。\n\n") + ex.Message,
                UpdateCaption,
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        finally
        {
            _updateOperationInProgress = false;
            if (!_disposed)
            {
                _updateItem.Text = T("Check for updates…", "检查更新…");
                UpdateMenuState();
            }
        }
    }

    private void StartAutomaticUpdates()
    {
        if (_disposed || !SettingsManager.AutoUpdate)
            return;
        if (_automaticUpdateTask is { IsCompleted: false })
            return;

        _automaticUpdateCancellation?.Cancel();
        _automaticUpdateCancellation?.Dispose();
        _automaticUpdateCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            _lifetimeCancellation.Token);
        _automaticUpdateTask = RunAutomaticUpdateLoopAsync(
            _automaticUpdateCancellation.Token);
    }

    private void StopAutomaticUpdates()
    {
        var cancellation = _automaticUpdateCancellation;
        _automaticUpdateCancellation = null;
        _automaticUpdateTask = null;
        cancellation?.Cancel();
        cancellation?.Dispose();
    }

    private async Task RunAutomaticUpdateLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(FirstAutomaticUpdateCheckDelay, cancellationToken);

            while (!cancellationToken.IsCancellationRequested && !_disposed)
            {
                await CheckAndDownloadAutomaticallyAsync(cancellationToken);
                await Task.Delay(AutomaticUpdateCheckInterval, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Disabling automatic updates or exiting stops the loop promptly.
        }
        catch (Exception ex)
        {
            Log.Warn("The automatic update loop stopped unexpectedly: " + ex.Message);
        }
    }

    private async Task CheckAndDownloadAutomaticallyAsync(CancellationToken cancellationToken)
    {
        if (!SettingsManager.AutoUpdate ||
            _downloadedUpdate is not null ||
            _updateOperationInProgress)
        {
            return;
        }

        _updateOperationInProgress = true;
        UpdateMenuState();
        try
        {
            _updateItem.Text = T("Checking for updates…", "正在检查更新…");
            var update = await UpdateManager.CheckAsync(cancellationToken);
            if (update is null)
            {
                Log.Info("Automatic update check found no newer stable release.");
                return;
            }

            Log.Info($"Automatic update check found {update.Version}; downloading it.");
            _updateItem.Text = T("Downloading update…", "正在下载更新…");
            var downloadedExecutable = await UpdateManager.DownloadExecutableAsync(
                update,
                cancellationToken);

            if (!SettingsManager.AutoUpdate || cancellationToken.IsCancellationRequested)
                return;

            StoreDownloadedUpdate(update, downloadedExecutable, notifyUser: true);
            Log.Info($"Update {update.Version} was downloaded and is ready to install.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Expected when the user turns automatic updates off or exits.
        }
        catch (Exception ex)
        {
            // Background failures are expected to include being offline. Keep
            // them out of the user's way and retry on the next scheduled check.
            Log.Warn("Automatic update check or download failed; will retry later: " + ex.Message);
        }
        finally
        {
            _updateOperationInProgress = false;
            if (!_disposed)
            {
                _updateItem.Text = T("Check for updates…", "检查更新…");
                UpdateMenuState();
            }
        }
    }

    private void StoreDownloadedUpdate(
        UpdateInfo update,
        string downloadedExecutable,
        bool notifyUser)
    {
        _downloadedUpdate = update;
        _downloadedUpdatePath = downloadedExecutable;
        _installUpdateItem.Text =
            T($"Restart to install v{update.Version.ToString(3)}", $"重启并安装 v{update.Version.ToString(3)}");
        UpdateMenuState();

        if (!notifyUser || _disposed)
            return;

        _notifyIcon.BalloonTipTitle = T("E-Tab update ready", "E-Tab 更新已就绪");
        _notifyIcon.BalloonTipText =
            T($"Version {update.Version.ToString(3)} was downloaded and verified. Open the tray menu and choose Restart to install.",
              $"版本 {update.Version.ToString(3)} 已下载并校验。打开托盘菜单并选择重启安装。");
        _notifyIcon.BalloonTipIcon = ToolTipIcon.Info;
        _notifyIcon.ShowBalloonTip(10_000);
    }

    private void PromptToInstallDownloadedUpdate()
    {
        var version = _downloadedUpdate?.Version.ToString(3) ?? "";
        var answer = MessageBox.Show(
            T($"E-Tab {version} has been downloaded and verified.\n\nRestart E-Tab now to install it?",
              $"E-Tab {version} 已下载并校验。\n\n现在重启并安装吗？"),
            UpdateCaption,
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);
        if (answer == DialogResult.Yes)
            InstallDownloadedUpdate();
    }

    private void InstallDownloadedUpdate()
    {
        var downloadedExecutable = _downloadedUpdatePath;
        if (!string.IsNullOrWhiteSpace(downloadedExecutable) &&
            System.IO.File.Exists(downloadedExecutable))
        {
            try
            {
                UpdateManager.StartUpdater(downloadedExecutable);
                Log.Info("Restarting to install the downloaded update.");
                ExitApplication();
            }
            catch (Exception ex)
            {
                Log.Error("Starting the downloaded update failed.", ex);
                MessageBox.Show(
                    T("E-Tab could not start the update installer.\n\n", "E-Tab 无法启动更新安装程序。\n\n") + ex.Message,
                    UpdateCaption,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }

            return;
        }

        _downloadedUpdate = null;
        _downloadedUpdatePath = null;
        UpdateMenuState();
        MessageBox.Show(
            T("The downloaded update is no longer available. E-Tab will check for it again later.",
              "已下载的更新文件不可用，E-Tab 稍后会重新检查。"),
            UpdateCaption,
            MessageBoxButtons.OK,
            MessageBoxIcon.Warning);
    }

    private static string UpdateCaption => T("E-Tab update", "E-Tab 更新");

    private void UpdateMenuState()
    {
        if (_disposed)
            return;

        _autoUpdateItem.Checked = SettingsManager.AutoUpdate;
        _installUpdateItem.Visible = _downloadedUpdatePath is not null;
        _updateItem.Enabled = !_updateOperationInProgress;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _lifetimeCancellation.Cancel();
        StopAutomaticUpdates();
        _notifyIcon.ContextMenuStrip = null;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _icon.Dispose();
        _hotkey?.Dispose();
        _lifetimeCancellation.Dispose();
    }

    internal static void ConfigureDropDown(ToolStripDropDownMenu menu, bool isSubmenu = false)
    {
        menu.Padding = new Padding(isSubmenu ? 5 : 4);
        menu.Opening += (_, _) =>
        {
            menu.BackColor = FluentMenuRenderer.Background;
            menu.ForeColor = FluentMenuRenderer.Text;
            if (isSubmenu)
            {
                menu.Padding = new Padding(Scale(5));
                foreach (ToolStripItem item in menu.Items) ApplySubmenuSpacing(item);
            }
        };
        if (isSubmenu)
            menu.ItemAdded += (_, e) => ApplySubmenuSpacing(e.Item);
        menu.HandleCreated += (_, _) =>
        {
            var corner = WinApi.DWMWCP_ROUND;
            WinApi.DwmSetWindowAttribute(menu.Handle, WinApi.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
            ApplyRoundedRegion(menu);
        };
        menu.Resize += (_, _) => ApplyRoundedRegion(menu);

        int Scale(int size) => (int)Math.Round(size * menu.DeviceDpi / 96d);

        void ApplySubmenuSpacing(ToolStripItem? item)
        {
            if (item is ToolStripSeparator separator)
            {
                separator.Margin = new Padding(0, Scale(3), 0, Scale(3));
            }
            else if (item is ToolStripMenuItem row)
            {
                row.Padding = new Padding(Scale(10), Scale(5), Scale(10), Scale(5));
                row.Margin = new Padding(0, Scale(1), 0, Scale(1));
            }
        }
    }

    private static void ApplyRoundedRegion(ToolStripDropDownMenu menu)
    {
        if (!menu.IsHandleCreated || menu.Width < 2 || menu.Height < 2) return;
        var diameter = Math.Min(Math.Min(menu.Width, menu.Height), 16f * menu.DeviceDpi / 96);
        var w = menu.Width;
        var h = menu.Height;
        using var path = new GraphicsPath();
        path.AddArc(0, 0, diameter, diameter, 180, 90);
        path.AddArc(w - diameter, 0, diameter, diameter, 270, 90);
        path.AddArc(w - diameter, h - diameter, diameter, diameter, 0, 90);
        path.AddArc(0, h - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        menu.Region = new Region(path);
    }

    private static void ApplyItemStyle(ToolStripMenuItem item, bool isTitle)
    {
        item.ForeColor = isTitle ? FluentMenuRenderer.TextDisabled : FluentMenuRenderer.Text;
        item.Padding = new Padding(10, 7, 10, 7);
    }

    internal sealed class FluentMenuRenderer : ToolStripProfessionalRenderer
    {
        private static bool Dark => ThemeManager.IsDark;

        public static Color Background => Dark ? Color.FromArgb(44, 44, 44) : Color.FromArgb(251, 251, 251);
        public static Color Text => Dark ? Color.FromArgb(240, 240, 240) : Color.FromArgb(26, 26, 26);
        public static Color TextDisabled => Dark ? Color.FromArgb(169, 169, 169) : Color.FromArgb(104, 104, 104);
        private static Color Hover => Dark ? Color.FromArgb(62, 62, 62) : Color.FromArgb(232, 232, 232);
        private static Color Separator => Dark ? Color.FromArgb(70, 70, 70) : Color.FromArgb(226, 226, 226);

        public FluentMenuRenderer() : base(new FluentColorTable())
        {
            RoundedEdges = false;
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            var bounds = new Rectangle(0, 0, e.Item.Width, e.Item.Height);
            using var brush = new SolidBrush(Hover);
            FilledRoundRect(e.Graphics, bounds, 6f, brush);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Text : TextDisabled;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item?.Enabled == true ? Text : TextDisabled;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var item = e.Item as ToolStripMenuItem;
            if (item == null || !item.Checked) return;

            var r = e.ImageRectangle;
            if (r.Width <= 0 || r.Height <= 0) return;

            var cx = r.X + r.Width / 2f;
            var cy = r.Y + r.Height / 2f;
            var w = Math.Min(r.Width, r.Height) * 0.62f;

            using var pen = new Pen(Text, Math.Max(2f, w * 0.16f))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round,
            };

            var p1 = new PointF(cx - w * 0.42f, cy - w * 0.02f);
            var p2 = new PointF(cx - w * 0.12f, cy + w * 0.28f);
            var p3 = new PointF(cx + w * 0.46f, cy - w * 0.34f);
            e.Graphics.DrawLines(pen, new[] { p1, p2, p3 });
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(Separator);
            var y = e.Item.Height / 2;
            e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
        }

        private static void FilledRoundRect(Graphics g, Rectangle r, float radius, Brush brush)
        {
            using var path = new GraphicsPath();
            var d = radius * 2f;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            g.FillPath(brush, path);
        }
    }

    private sealed class FluentColorTable : ProfessionalColorTable
    {
        private static bool Dark => ThemeManager.IsDark;
        private static Color Bg => Dark ? Color.FromArgb(44, 44, 44) : Color.FromArgb(251, 251, 251);
        private static Color Hover => Dark ? Color.FromArgb(62, 62, 62) : Color.FromArgb(232, 232, 232);
        private static Color Sep => Dark ? Color.FromArgb(70, 70, 70) : Color.FromArgb(226, 226, 226);

        public override Color ToolStripDropDownBackground => Bg;
        public override Color MenuBorder => Bg;
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemBorder => Hover;
        public override Color SeparatorDark => Sep;
        public override Color SeparatorLight => Sep;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color CheckBackground => Bg;
        public override Color CheckSelectedBackground => Hover;
        public override Color CheckPressedBackground => Hover;
        public override Color ButtonSelectedHighlight => Hover;
        public override Color ButtonSelectedHighlightBorder => Hover;

    }

    /// <summary>
    /// Puts the tray icon back after Explorer has restarted.
    ///
    /// The notification area belongs to Explorer: when it restarts - and on this
    /// machine it does, several times a day - every icon in it disappears, and
    /// an application only learns about it from this message. Without this the
    /// icon never came back at all: the app kept running, but from the user's
    /// side it looked like it had not started.
    /// </summary>
    private void RestoreTrayIcon()
    {
        if (_disposed) return;

        try
        {
            // Toggling it makes the icon be added to the new taskbar even when
            // this object still believes it is showing one.
            _notifyIcon.Visible = false;
            _notifyIcon.Visible = true;
            Log.Info("The taskbar was recreated; the tray icon was put back.");
        }
        catch (Exception ex)
        {
            Log.Warn($"The tray icon could not be put back: {ex.Message}");
        }
    }

    private sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        private const int HotkeyId = 0xE01;
        private readonly ExplorerWatcher _watcher;
        private readonly Action _onTaskbarCreated;
        private readonly int _taskbarCreatedMessage = WinApi.RegisterWindowMessage("TaskbarCreated");

        public HotkeyWindow(ExplorerWatcher watcher, Action onTaskbarCreated)
        {
            _watcher = watcher;
            _onTaskbarCreated = onTaskbarCreated;
            CreateHandle(new CreateParams());
            if (!WinApi.RegisterHotKey(Handle, HotkeyId, WinApi.MOD_CONTROL | WinApi.MOD_SHIFT, WinApi.VK_E))
                Log.Warn("Failed to register Ctrl+Shift+E hotkey.");
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WinApi.WM_HOTKEY && m.WParam.ToInt32() == HotkeyId)
            {
                _watcher.MergeAllWindowsNow();
                return;
            }

            if (_taskbarCreatedMessage != 0 && m.Msg == _taskbarCreatedMessage)
            {
                _onTaskbarCreated();
                return;
            }

            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (Handle != 0)
                WinApi.UnregisterHotKey(Handle, HotkeyId);
            DestroyHandle();
        }
    }
}
