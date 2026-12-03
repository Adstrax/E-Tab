using System.Windows.Forms;
using ETab;
using ETab.Helpers;
using ETab.Hooks;
using ETab.Managers;
using ETab.UI;
using ETab.WinAPI;
using static ETab.Helpers.UiText;

internal static class TraySubmenuSmoke
{
    public static int Run()
    {
        var result = 1;
        var thread = new Thread(() =>
        {
            var started = false;
            Application.Idle += (_, _) =>
            {
                if (started) return;
                started = true;
                try
                {
                    ThemeManager.Initialize();
                    using var watcher = new ExplorerWatcher();
                    using var menu = new ContextMenuStrip { Renderer = new TrayIcon.FluentMenuRenderer() };
                    TrayIcon.ConfigureDropDown(menu);
                    var groups = new TabGroupMenu(watcher, menu.Renderer).CreateItem();
                    menu.Items.Add(groups);
                    menu.Show(Screen.PrimaryScreen!.WorkingArea.Location);
                    groups.ShowDropDown();
                    if (!groups.DropDown.Visible ||
                        !groups.DropDownItems.Cast<ToolStripItem>().Any(item => item.Text == T("New group…", "新建标签组…")))
                        throw new InvalidOperationException("The native tab groups submenu did not open.");
                    var popup = groups.DropDown;
                    if (popup.Region == null || popup.Region.IsVisible(0, 0) ||
                        !popup.Region.IsVisible(popup.Width / 2, popup.Height / 2))
                        throw new InvalidOperationException("The submenu was not clipped to rounded corners.");
                    if (Math.Abs(popup.ForeColor.GetBrightness() - popup.BackColor.GetBrightness()) < 0.55)
                        throw new InvalidOperationException("The submenu foreground and background have insufficient contrast.");
                    var submenuRows = groups.DropDownItems.OfType<ToolStripMenuItem>().Take(2).ToArray();
                    if (submenuRows.Length != 2 || submenuRows[0].Padding != submenuRows[1].Padding ||
                        submenuRows[0].Padding.Vertical <= 0 || submenuRows[0].Padding.Horizontal <= 0 ||
                        submenuRows[1].Bounds.Top <= submenuRows[0].Bounds.Bottom)
                        throw new InvalidOperationException("The submenu rows do not have consistent padding and spacing.");
                    menu.Close();

                    using var editor = new TabGroupEditor(new TabGroup("", [@"C:\One", @"C:\Two"]), _ => false);
                    Exception? failure = null;
                    editor.Shown += (_, _) => editor.BeginInvoke(() =>
                    {
                        try
                        {
                            var controls = Descendants(editor).ToArray();
                            var input = controls.OfType<TextBox>().Single(box => box.AccessibleName == T("Group name", "组名"));
                            editor.Activate();
                            if (!input.Focus())
                                throw new InvalidOperationException("The group name field did not get keyboard focus.");
                            if (WinApi.GetForegroundWindow() == editor.Handle)
                            {
                                var english = InputLanguage.InstalledInputLanguages.Cast<InputLanguage>()
                                    .FirstOrDefault(language => language.Culture.Name == "en-US");
                                if (english != null) InputLanguage.CurrentInputLanguage = english;
                                SendKeys.SendWait("12!@#_-.{+}&");
                            }
                            else
                            {
                                // A background test session cannot safely send global keys.
                                const uint wmChar = 0x0102;
                                foreach (var character in "12!@#_-.+&")
                                    WinApi.SendMessage(input.Handle, wmChar, character, 1);
                            }
                            if (input.Text != "12!@#_-.+&")
                                throw new InvalidOperationException($"Typed name was '{input.Text}'.");
                            var rows = controls.OfType<ListBox>().Single();
                            rows.SelectedIndex = 1;
                            controls.OfType<Button>().Single(button => button.Text == T("Up", "上移")).PerformClick();
                            if (rows.Items[0] as string != @"1.   C:\Two" || rows.Items[1] as string != @"2.   C:\One")
                                throw new InvalidOperationException("The visible numbers did not follow the moved folders.");
                            controls.OfType<Button>().Single(button => button.Text == T("Save", "保存")).PerformClick();
                        }
                        catch (Exception ex)
                        {
                            failure = ex;
                            editor.Close();
                        }
                    });
                    var accepted = editor.ShowDialog() == DialogResult.OK;
                    if (failure != null) throw failure;
                    if (!accepted || editor.Result is not { } group ||
                        group.Name != "12!@#_-.+&" || !group.Folders.SequenceEqual([@"C:\Two", @"C:\One"]))
                        throw new InvalidOperationException("The native editor did not save the expected result.");

                    Console.WriteLine("PASS native submenu rounding, contrast and spacing, localized editor input, numbering and save");
                    result = 0;
                }
                catch (Exception ex) { Console.Error.WriteLine(ex); }
                finally { Application.ExitThread(); }
            };
            Application.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var item in Descendants(child)) yield return item;
        }
    }
}
