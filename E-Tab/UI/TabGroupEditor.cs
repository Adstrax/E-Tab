using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using ETab.Helpers;
using ETab.Managers;
using ETab.WinAPI;
using static ETab.Helpers.UiText;

namespace ETab.UI;

internal sealed class TabGroupEditor : Form
{
    private readonly TextBox _name = new() { Dock = DockStyle.Top, AccessibleName = T("Group name", "组名") };
    private readonly TextBox _path = new() { Dock = DockStyle.Top, AccessibleName = T("Folder path", "文件夹路径") };
    private readonly ListBox _list = new()
    {
        Dock = DockStyle.Fill, HorizontalScrollbar = true, AccessibleName = T("Folders in tab order", "按标签顺序排列的文件夹"),
        IntegralHeight = false,
    };
    private readonly Label _status = new() { AutoSize = true, Dock = DockStyle.Fill, ForeColor = SystemColors.GrayText };
    private readonly List<string> _folders;
    private readonly Func<string, bool> _nameExists;
    private int _dragIndex = -1;
    private Point _dragStart;

    internal TabGroup? Result { get; private set; }

    internal TabGroupEditor(TabGroup group, Func<string, bool> nameExists)
    {
        _folders = new List<string>(group.Folders);
        _nameExists = nameExists;
        Text = "E-Tab · " + (group.Name.Length == 0 ? T("New tab group", "新建标签组") : T("Edit tab group", "编辑标签组"));
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(530, 350);
        MinimumSize = new Size(390, 300);
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        _name.Text = group.Name;
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1 };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Controls.Add(panel);

        AddRow(new Label { Text = T("Group name", "组名"), AutoSize = true });
        AddRow(_name);
        AddRow(_list, SizeType.Percent);
        var order = AddButtons();
        AddButton(order, T("Up", "上移"), () => MoveFolder(_list.SelectedIndex, _list.SelectedIndex - 1));
        AddButton(order, T("Down", "下移"), () => MoveFolder(_list.SelectedIndex, _list.SelectedIndex + 1));
        AddButton(order, T("Remove", "移除"), RemoveFolder);
        AddRow(new Label { Text = T("Folder path", "文件夹路径"), AutoSize = true });
        AddRow(_path);
        var folders = AddButtons();
        AddButton(folders, T("Add path", "添加路径"), () => AddFolder(_path.Text));
        AddButton(folders, T("Browse…", "浏览…"), Browse);
        AddRow(_status);
        var actions = AddButtons();
        AcceptButton = AddButton(actions, T("Save", "保存"), Save);
        CancelButton = AddButton(actions, T("Cancel", "取消"), () => DialogResult = DialogResult.Cancel);
        var dark = ThemeManager.IsDark;
        BackColor = TrayIcon.FluentMenuRenderer.Background;
        ForeColor = TrayIcon.FluentMenuRenderer.Text;
        _status.ForeColor = TrayIcon.FluentMenuRenderer.TextDisabled;
        foreach (var field in new Control[] { _name, _path, _list })
        {
            field.BackColor = dark ? Color.FromArgb(34, 34, 34) : Color.White;
            field.ForeColor = ForeColor;
        }
        HandleCreated += (_, _) =>
        {
            var enabled = dark ? 1 : 0;
            WinApi.DwmSetWindowAttribute(Handle, 20, ref enabled, sizeof(int));
        };

        _path.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            AddFolder(_path.Text);
        };
        _list.AllowDrop = true;
        _list.MouseDown += (_, e) =>
        {
            _dragIndex = e.Button == MouseButtons.Left ? _list.IndexFromPoint(e.Location) : -1;
            _dragStart = e.Location;
        };
        _list.MouseMove += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || _dragIndex < 0 ||
                Math.Abs(e.Y - _dragStart.Y) < SystemInformation.DragSize.Height / 2) return;
            var from = _dragIndex;
            _dragIndex = -1;
            _list.DoDragDrop(from, DragDropEffects.Move);
        };
        _list.DragOver += (_, e) =>
            e.Effect = e.Data?.GetDataPresent(typeof(int)) == true ? DragDropEffects.Move : DragDropEffects.None;
        _list.DragDrop += (_, e) =>
        {
            if (e.Data?.GetData(typeof(int)) is not int from) return;
            var target = _list.IndexFromPoint(_list.PointToClient(new Point(e.X, e.Y)));
            MoveFolder(from, target < 0 ? _folders.Count - 1 : target);
        };
        RefreshList(0);
        Shown += (_, _) => _name.Focus();

        void AddRow(Control control, SizeType sizing = SizeType.AutoSize)
        {
            var row = panel.RowCount++;
            panel.RowStyles.Add(new RowStyle(sizing, sizing == SizeType.Percent ? 100 : 0));
            panel.Controls.Add(control, 0, row);
        }

        FlowLayoutPanel AddButtons()
        {
            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
            AddRow(buttons);
            return buttons;
        }
    }

    private static Button AddButton(FlowLayoutPanel panel, string title, Action click)
    {
        var button = new Button { Text = title, AutoSize = true };
        button.UseVisualStyleBackColor = false;
        button.FlatStyle = FlatStyle.Flat;
        button.BackColor = ThemeManager.IsDark ? Color.FromArgb(57, 57, 57) : Color.FromArgb(236, 236, 236);
        button.ForeColor = TrayIcon.FluentMenuRenderer.Text;
        button.Click += (_, _) => click();
        panel.Controls.Add(button);
        return button;
    }

    private void AddFolder(string entered)
    {
        var folder = Helper.NormalizeLocation(entered);
        if ((!Path.IsPathFullyQualified(folder) && !folder.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) ||
            File.Exists(folder))
        {
            _status.Text = T("Enter an absolute folder path or a shell folder location.", "请输入文件夹的绝对路径或 Shell 文件夹位置。");
            return;
        }

        _folders.Add(folder);
        RefreshList(_folders.Count - 1);
        _path.Clear();
        _status.Text = "";
    }

    private void Browse()
    {
        using var picker = new FolderBrowserDialog { Multiselect = true };
        if (picker.ShowDialog(this) != DialogResult.OK) return;
        foreach (var folder in picker.SelectedPaths) AddFolder(folder);
    }

    private void MoveFolder(int from, int to)
    {
        if (from < 0 || from >= _folders.Count || to < 0 || to >= _folders.Count || from == to) return;
        var folder = _folders[from];
        _folders.RemoveAt(from);
        _folders.Insert(to, folder);
        RefreshList(to);
    }

    private void RemoveFolder()
    {
        var index = _list.SelectedIndex;
        if (index < 0) return;
        _folders.RemoveAt(index);
        RefreshList(Math.Min(index, _folders.Count - 1));
    }

    private void RefreshList(int selected)
    {
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            for (var i = 0; i < _folders.Count; i++) _list.Items.Add($"{i + 1}.   {_folders[i]}");
            if (selected >= 0 && selected < _list.Items.Count) _list.SelectedIndex = selected;
        }
        finally { _list.EndUpdate(); }
    }

    private void Save()
    {
        var name = _name.Text.Trim();
        if (name.Length == 0 || _folders.Count == 0 || _nameExists(name))
        {
            _status.Text = T("Enter a unique name and add at least one folder.", "请输入未使用的组名，并至少添加一个文件夹。");
            return;
        }

        Result = new TabGroup(name, _folders.ToArray());
        DialogResult = DialogResult.OK;
    }
}
