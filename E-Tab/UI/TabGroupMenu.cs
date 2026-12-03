using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ETab.Helpers;
using ETab.Hooks;
using ETab.Managers;
using FolderPicker = System.Windows.Forms.FolderBrowserDialog;

namespace ETab.UI;

internal sealed class TabGroupMenu(TrayMenuWindow menu, ExplorerWatcher watcher)
{
    private readonly nint _source = watcher.GetTabGroupSource();
    private List<TabGroup> _groups = [];

    internal void Open()
    {
        try
        {
            _groups = TabGroupStore.Load();
            ShowGroups();
        }
        catch (Exception ex) { ShowMessage("Could not load tab groups", ex.Message, Open); }
    }

    private void ShowGroups()
    {
        var entries = new List<TrayMenuEntry>
        {
            Row("Save current window…", () => _ = CaptureAsync(-1), _source != 0),
            Row("New group…", () => ShowEditor(-1, new TabGroup("", []), ShowGroups)),
        };
        if (_groups.Count != 0)
        {
            entries.Add(Row("Manage groups…", ShowManage));
            entries.Add(TrayMenuEntry.Separator());
            entries.AddRange(_groups.Select(group => new TrayMenuEntry
            {
                Header = group.Name,
                Icon = FluentGlyph.Folder,
                Shortcut = group.Folders.Length.ToString(),
                KeepOpen = true,
                Command = () => _ = RestoreAsync(group),
            }));
        }

        menu.ShowSubmenuPage("Tab groups", entries);
    }

    private void ShowManage()
    {
        var entries = new List<TrayMenuEntry> { Row("‹  Back", ShowGroups) };
        entries.AddRange(_groups.Select((group, index) => Row($"{group.Name}  ›", () => ShowGroup(index))));
        menu.ShowSubmenuPage("Manage groups", entries);
    }

    private void ShowGroup(int index)
    {
        var group = _groups[index];
        menu.ShowSubmenuPage(group.Name,
        [
            Row("‹  Back", ShowManage),
            Row("Edit folders and order…", () => ShowEditor(index, group, () => ShowGroup(index))),
            Row("Update from window…", () => _ = CaptureAsync(index), _source != 0),
            new TrayMenuEntry
            {
                Header = "Delete…", IsDanger = true, KeepOpen = true,
                Command = () => ConfirmDelete(index),
            },
        ]);
    }

    private void ConfirmDelete(int index)
    {
        var group = _groups[index];
        menu.ShowSubmenuPage($"Delete {group.Name}?",
        [
            Row("‹  Cancel", () => ShowGroup(index)),
            new TrayMenuEntry
            {
                Header = "Delete group", IsDanger = true, KeepOpen = true,
                Command = () =>
                {
                    var updated = new List<TabGroup>(_groups);
                    updated.RemoveAt(index);
                    if (TrySave(updated, out var error)) ShowGroups();
                    else ShowMessage("Could not delete group", error, () => ShowGroup(index));
                },
            },
        ]);
    }

    private async Task CaptureAsync(int index)
    {
        Action back = index < 0 ? ShowGroups : () => ShowGroup(index);
        menu.ShowSubmenuPage("Tab groups", [Row("Reading Explorer tabs…", null)]);
        try
        {
            var paths = await watcher.CaptureTabGroupAsync(_source);
            if (menu.IsVisible)
                ShowEditor(index, new TabGroup(index < 0 ? "" : _groups[index].Name, paths), back);
        }
        catch (Exception ex)
        {
            if (menu.IsVisible) ShowMessage("Could not read Explorer tabs", ex.Message, back);
        }
    }

    private async Task RestoreAsync(TabGroup group)
    {
        menu.ShowSubmenuPage(group.Name, [Row("Opening tabs…", null)]);
        try
        {
            var failed = await watcher.RestoreTabGroupAsync(group.Folders);
            if (failed.Count == 0)
            {
                if (menu.IsVisible) TrayMenuWindow.CloseCurrent();
                return;
            }

            if (menu.IsVisible)
            {
                var entries = new List<TrayMenuEntry> { Row("‹  Back", ShowGroups) };
                entries.AddRange(failed.Select(folder => Row(folder, null)));
                menu.ShowSubmenuPage("Folders that could not be restored", entries);
            }
        }
        catch (Exception ex)
        {
            if (menu.IsVisible) ShowMessage("Could not restore group", ex.Message, ShowGroups);
        }
    }

    private void ShowEditor(int index, TabGroup group, Action back)
    {
        var editor = new StackPanel { Margin = new Thickness(10, 4, 10, 8) };
        var name = NewTextBox("Group name", group.Name);
        var path = NewTextBox("Folder path", "");
        var folders = new ListBox
        {
            Height = 116, Margin = new Thickness(0, 4, 0, 4),
            Background = Brushes.Transparent, Foreground = menu.MenuText,
            BorderBrush = menu.MenuBorder, BorderThickness = new Thickness(1),
            Padding = new Thickness(3), AllowDrop = true,
            Template = TrayEditorStyle.FolderList(menu),
        };
        System.Windows.Automation.AutomationProperties.SetName(folders, "Folders in tab order");
        var rowTemplate = TrayEditorStyle.FolderRow(menu);
        ListBoxItem FolderRow(string folder)
        {
            var content = new Grid();
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            content.Children.Add(new TextBlock { Foreground = menu.MenuSecondaryText });
            var label = new TextBlock { Text = folder, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(label, 1);
            content.Children.Add(label);
            var row = new ListBoxItem
            {
                Content = content, Tag = folder, ToolTip = folder, Template = rowTemplate,
                Foreground = menu.MenuText, Padding = new Thickness(7, 4, 6, 4),
                BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(1), FocusVisualStyle = null,
                Margin = new Thickness(0, 1, 0, 1),
            };
            System.Windows.Automation.AutomationProperties.SetName(row, folder);
            return row;
        }

        void RefreshNumbers()
        {
            for (var i = 0; i < folders.Items.Count; i++)
            {
                var row = (ListBoxItem)folders.Items[i];
                var number = (TextBlock)((Grid)row.Content).Children[0];
                number.Text = $"{i + 1}.";
            }
        }

        foreach (var folder in group.Folders) folders.Items.Add(FolderRow(folder));
        RefreshNumbers();
        if (folders.Items.Count > 0) folders.SelectedIndex = 0;
        var status = new TextBlock { Foreground = menu.MenuSecondaryText, TextWrapping = TextWrapping.Wrap };
        editor.Children.Add(Label("Group name"));
        editor.Children.Add(name);
        editor.Children.Add(folders);

        void Move(int from, int to)
        {
            if (from < 0 || to < 0 || to >= folders.Items.Count || from == to) return;
            var value = folders.Items[from];
            folders.Items.RemoveAt(from);
            folders.Items.Insert(to, value);
            RefreshNumbers();
            folders.SelectedIndex = to;
            folders.ScrollIntoView(value);
        }

        int drag = -1;
        Point start = default;
        int RowAt(object source) => source is DependencyObject element &&
            ItemsControl.ContainerFromElement(folders, element) is ListBoxItem item
                ? folders.ItemContainerGenerator.IndexFromContainer(item) : -1;
        folders.PreviewMouseLeftButtonDown += (_, e) =>
        {
            drag = RowAt(e.OriginalSource);
            start = e.GetPosition(folders);
        };
        folders.MouseMove += (_, e) =>
        {
            if (drag < 0 || e.LeftButton != MouseButtonState.Pressed ||
                Math.Abs(e.GetPosition(folders).Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            var from = drag;
            drag = -1;
            DragDrop.DoDragDrop(folders, from, DragDropEffects.Move);
        };
        folders.Drop += (_, e) =>
        {
            if (e.Data.GetData(typeof(int)) is int from)
            {
                var to = RowAt(e.OriginalSource);
                Move(from, to < 0 ? folders.Items.Count - 1 : to);
            }
        };

        void AddFolder(string entered)
        {
            var folder = Helper.NormalizeLocation(entered);
            if ((!Path.IsPathFullyQualified(folder) && !folder.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) ||
                File.Exists(folder))
            {
                status.Text = "Enter an absolute folder path or a shell folder location.";
                return;
            }
            var row = FolderRow(folder);
            folders.SelectedIndex = folders.Items.Add(row);
            RefreshNumbers();
            folders.ScrollIntoView(row);
            path.Clear();
            status.Text = "";
        }

        void Browse()
        {
            using var picker = new FolderPicker { Multiselect = true };
            if (menu.ShowFolderPicker(picker))
                foreach (var selected in picker.SelectedPaths) AddFolder(selected);
        }

        void Save()
        {
            var title = name.Text.Trim();
            if (title.Length == 0 || folders.Items.Count == 0 ||
                _groups.Where((_, i) => i != index).Any(g => string.Equals(g.Name, title, StringComparison.OrdinalIgnoreCase)))
            {
                status.Text = "Enter a unique name and add at least one folder.";
                return;
            }

            var updated = new List<TabGroup>(_groups);
            var edited = new TabGroup(title, folders.Items.Cast<ListBoxItem>().Select(row => (string)row.Tag).ToArray());
            if (index < 0) updated.Add(edited);
            else updated[index] = edited;
            if (TrySave(updated, out var error)) ShowGroups();
            else status.Text = error;
        }

        editor.Children.Add(Buttons(
            ("Up", () => Move(folders.SelectedIndex, folders.SelectedIndex - 1)),
            ("Down", () => Move(folders.SelectedIndex, folders.SelectedIndex + 1)),
            ("Remove", () =>
            {
                if (folders.SelectedIndex < 0) return;
                var indexToRemove = folders.SelectedIndex;
                folders.Items.RemoveAt(indexToRemove);
                folders.SelectedIndex = Math.Min(indexToRemove, folders.Items.Count - 1);
                RefreshNumbers();
            })));
        editor.Children.Add(Label("Folder path"));
        editor.Children.Add(path);
        path.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            AddFolder(path.Text);
            e.Handled = true;
        };
        editor.Children.Add(Buttons(("Add path", () => AddFolder(path.Text)), ("Browse…", Browse)));
        editor.Children.Add(status);
        editor.Children.Add(Buttons(("Save", Save), ("Cancel", back)));
        menu.ShowSubmenuEditor(index < 0 ? "New tab group" : "Edit tab group", editor, name);
    }

    private bool TrySave(List<TabGroup> updated, out string error)
    {
        try
        {
            TabGroupStore.Save(updated);
            _groups = updated;
            error = "";
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private TextBlock Label(string text) => new()
    {
        Text = text, Foreground = menu.MenuSecondaryText, Margin = new Thickness(0, 2, 0, 3),
    };

    private TextBox NewTextBox(string label, string value)
    {
        var box = new TextBox
        {
            Text = value, Foreground = menu.MenuText, Background = menu.MenuHover,
            CaretBrush = menu.MenuText, BorderBrush = menu.MenuBorder, Padding = new Thickness(7, 4, 7, 4),
            BorderThickness = new Thickness(1), Template = TrayEditorStyle.Input(menu),
        };
        System.Windows.Automation.AutomationProperties.SetName(box, label);
        return box;
    }

    private WrapPanel Buttons(params (string Label, Action Click)[] buttons)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 3, 0, 2) };
        var template = TrayEditorStyle.ActionButton(menu);
        foreach (var (label, click) in buttons)
        {
            var button = new Button
            {
                Content = label, Foreground = menu.MenuText, Background = menu.MenuHover,
                BorderBrush = menu.MenuBorder, Padding = new Thickness(7, 3, 7, 3),
                Margin = new Thickness(0, 0, 5, 2), BorderThickness = new Thickness(1),
                Template = template, FocusVisualStyle = null,
            };
            button.Click += (_, _) => click();
            row.Children.Add(button);
        }

        return row;
    }

    private void ShowMessage(string title, string message, Action back) =>
        menu.ShowSubmenuPage(title, [Row("‹  Back", back), Row(message, null)]);

    private static TrayMenuEntry Row(string text, Action? action, bool enabled = true) => new()
    {
        Header = text, Command = action, IsEnabled = enabled && action != null, KeepOpen = true,
    };
}
