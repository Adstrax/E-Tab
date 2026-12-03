using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using System.Globalization;
using ETab.Hooks;
using ETab.UI;
using ETab.WinAPI;
using Application = System.Windows.Application;
using Control = System.Windows.Controls.Control;
using Point = System.Windows.Point;
using ScrollBar = System.Windows.Controls.Primitives.ScrollBar;
using TextBox = System.Windows.Controls.TextBox;

internal static class TraySubmenuSmoke
{
    public static int Run()
    {
        var exitCode = 1;
        var thread = new Thread(() =>
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    // WPF looks up the keyboard LCID when the first editor receives focus.
                    var chinese = CultureInfo.GetCultureInfo(0x0804);
                    var installed = System.Windows.Forms.InputLanguage.InstalledInputLanguages
                        .Cast<System.Windows.Forms.InputLanguage>()
                        .FirstOrDefault(language => language.Culture.LCID == chinese.LCID);
                    using var watcher = new ExplorerWatcher();
                    var work = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
                    TrayMenuWindow.ShowMenu(new Point(work.Right - 40, work.Bottom - 40),
                    [
                        new TrayMenuEntry
                        {
                            Header = "Tab groups…",
                            Submenu = child => new TabGroupMenu(child, watcher).Open(),
                        },
                    ], "test", true);
                    var root = app.Windows.OfType<TrayMenuWindow>().Single();
                    ClickRow(root, "Tab groups…");
                    var submenu = root.OwnedWindows.OfType<TrayMenuWindow>().Single();
                    if (!submenu.IsVisible || !root.IsVisible || submenu.Left >= root.Left)
                        throw new InvalidOperationException(
                            $"The submenu did not flip at the screen edge (parent {root.Left}, child {submenu.Left}).");

                    if (installed != null)
                        InputLanguageManager.Current.CurrentInputLanguage = installed.Culture;
                    ClickRow(submenu, "New group…");
                    await Task.Delay(200);
                    if (!ReferenceEquals(root.OwnedWindows.OfType<TrayMenuWindow>().Single(), submenu))
                        throw new InvalidOperationException("The editor opened an independent window.");

                    var textBoxes = Descendants(submenu).OfType<TextBox>().ToArray();
                    if (textBoxes.Length != 2 || !textBoxes[0].IsKeyboardFocusWithin)
                        throw new InvalidOperationException("The inline editor did not focus the group name.");

                    var editorLanguage = InputLanguageManager.Current.CurrentInputLanguage.Name;
                    var english = System.Windows.Forms.InputLanguage.InstalledInputLanguages
                        .Cast<System.Windows.Forms.InputLanguage>().FirstOrDefault(language => language.Culture.Name == "en-US");
                    if (english != null)
                        InputLanguageManager.Current.CurrentInputLanguage = english.Culture;
                    if (WinApi.GetForegroundWindow() != new WindowInteropHelper(submenu).Handle)
                        throw new InvalidOperationException("The editor lost foreground focus before the keyboard test.");
                    System.Windows.Forms.SendKeys.SendWait("12!@#_-.{+}");
                    await Task.Delay(150);
                    if (textBoxes[0].Text != "12!@#_-.+")
                        throw new InvalidOperationException($"Keyboard input arrived as '{textBoxes[0].Text}'.");

                    var list = Descendants(submenu).OfType<System.Windows.Controls.ListBox>().Single();
                    var first = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "First");
                    var second = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Second");
                    textBoxes[1].Text = first;
                    ClickButton(submenu, "Add path");
                    textBoxes[1].Text = second;
                    ClickButton(submenu, "Add path");
                    ClickButton(submenu, "Up");
                    submenu.UpdateLayout();

                    var rows = list.Items.Cast<ListBoxItem>().ToArray();
                    if (!rows.Select(row => (string)row.Tag).SequenceEqual(new[] { second, first }))
                        throw new InvalidOperationException("The move did not change the folder order.");
                    for (var i = 0; i < rows.Length; i++)
                    {
                        var firstColumn = (TextBlock)((Grid)rows[i].Content).Children[0];
                        if (firstColumn.Text != $"{i + 1}.")
                            throw new InvalidOperationException("Tab numbers did not update after reordering.");
                    }
                    foreach (var control in textBoxes.Cast<Control>().Append(list).Concat(rows)
                        .Concat(Descendants(submenu).OfType<System.Windows.Controls.Button>()))
                    {
                        control.ApplyTemplate();
                        if (control.Template.FindName("Chrome", control) is not Border chrome ||
                            chrome.CornerRadius.TopLeft <= 0)
                            throw new InvalidOperationException($"{control.GetType().Name} does not have rounded chrome.");
                    }

                    for (var i = 3; i <= 8; i++)
                    {
                        textBoxes[1].Text = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"Folder {i}");
                        ClickButton(submenu, "Add path");
                    }
                    submenu.UpdateLayout();
                    var bar = Descendants(list).OfType<ScrollBar>().Single(item =>
                        item.IsVisible && item.Orientation == System.Windows.Controls.Orientation.Vertical);
                    var track = (Track)bar.Template.FindName("PART_Track", bar);
                    if (bar.Maximum <= 0 || bar.Width != 10 ||
                        track.Thumb.Template.FindName("Grip", track.Thumb) is not Border grip || grip.CornerRadius.TopLeft <= 0)
                        throw new InvalidOperationException("The overflowing list did not show a rounded scrollbar.");
                    var scroll = Descendants(list).OfType<ScrollViewer>().First();
                    scroll.ScrollToTop();
                    submenu.UpdateLayout();
                    if (bar.Value != 0)
                        throw new InvalidOperationException("The scrollbar did not track scroll position.");

                    ClickButton(submenu, "Cancel");
                    if (Descendants(submenu).OfType<TextBox>().Any())
                        throw new InvalidOperationException("Cancel did not return to the tab group list.");

                    TrayMenuWindow.CloseCurrent();
                    if (root.IsVisible || submenu.IsVisible)
                        throw new InvalidOperationException("Closing the tray menu left its submenu open.");

                    Console.WriteLine($"PASS tray placement, editor focus ({editorLanguage}), typed digits and symbols, rounded scrollbar, reordered numbers, cancel, and close");
                    exitCode = 0;
                }
                catch (Exception ex) { Console.Error.WriteLine(ex); }
                finally
                {
                    TrayMenuWindow.CloseCurrent();
                    System.Windows.Forms.Application.ExitThread();
                }
            }), DispatcherPriority.ApplicationIdle);
            System.Windows.Forms.Application.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private static void ClickButton(TrayMenuWindow menu, string label)
    {
        menu.UpdateLayout();
        var button = Descendants(menu).OfType<System.Windows.Controls.Button>()
            .Single(item => Equals(item.Content, label));
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
    }

    private static void ClickRow(TrayMenuWindow window, string label)
    {
        window.UpdateLayout();
        var text = Descendants(window).OfType<TextBlock>().Single(node => node.Text == label);
        var grid = VisualTreeHelper.GetParent(text);
        var row = (Border)VisualTreeHelper.GetParent(grid);
        row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = UIElement.MouseLeftButtonUpEvent,
        });
        window.UpdateLayout();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject item)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(item); index++)
        {
            var child = VisualTreeHelper.GetChild(item, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
