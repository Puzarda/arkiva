using System.Diagnostics;
using Arkiva.Engine;
using Arkiva.Shell;

namespace Arkiva.UI;

sealed class Row
{
    public string Name = "";
    public bool IsDir, IsUp, IsDrive;
    public ulong? Size;
    public DateTime? Modified;
    public string Type = "";
    public string Crc = "";
    public string? FsPath;
    public ArchiveNode? Node;
    public int Icon = -1;
}

public sealed class MainForm : Form
{
    readonly ListView _list = new()
    {
        Dock = DockStyle.Fill, View = View.Details, VirtualMode = true, FullRowSelect = true, HideSelection = false,
        BorderStyle = BorderStyle.None, AllowDrop = true, LabelEdit = false,
    };
    readonly TextBox _address = new() { BorderStyle = BorderStyle.FixedSingle };
    readonly ToolStrip _tools = new() { GripStyle = ToolStripGripStyle.Hidden, ImageScalingSize = new Size(28, 28), Padding = new Padding(6, 4, 6, 4) };
    readonly StatusStrip _status = new();
    readonly ToolStripStatusLabel _statusLeft = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly ToolStripStatusLabel _statusRight = new();
    readonly Dictionary<string, ToolStripItem> _cmd = new();
    TableLayoutPanel _addressBar = null!;

    List<Row> _rows = new();
    ArchiveModel? _archive;          // null => file-system mode
    string _archiveFolder = "";      // current folder inside the archive
    string _fsFolder = "";           // current folder in file-system mode ("" = This PC)
    int _sortCol;
    bool _sortDesc;
    readonly List<string> _tempDirs = new();

    public MainForm()
    {
        Text = "Arkiva";
        Font = Ui.Base;
        Icon = Icons.AppIcon;
        AutoScaleMode = AutoScaleMode.Dpi;
        KeyPreview = true;
        var s = AppSettings.Current;
        Size = new Size(Math.Max(700, s.WindowWidth), Math.Max(400, s.WindowHeight));
        StartPosition = FormStartPosition.CenterScreen;
        if (s.Maximized) WindowState = FormWindowState.Maximized;

        BuildMenu();
        BuildToolbar();
        BuildAddressBar();
        BuildList();
        _status.Items.AddRange(new ToolStripItem[] { _statusLeft, _statusRight });
        Controls.Add(_list);
        Controls.Add(_status);
        // Dock order: the control last in z-order docks first (outermost).
        _addressBar.SendToBack();
        _tools.SendToBack();
        MainMenuStrip!.SendToBack();
        _list.BringToFront();

        AllowDrop = true;
        FormClosing += (_, _) => SaveLayout();
        FormClosed += (_, _) => { foreach (var d in _tempDirs) ArchiveEngine.TryDeleteDir(d); };
    }

    // ================================================================ layout

    void BuildMenu()
    {
        var menu = new MenuStrip();
        var file = new ToolStripMenuItem("&Файл");
        file.DropDownItems.Add(Item("Открыть архив…", Keys.Control | Keys.O, (_, _) => OpenArchiveDialog()));
        file.DropDownItems.Add(Item("Создать архив из файлов…", Keys.Control | Keys.N, (_, _) => CreateFromDialog()));
        file.DropDownItems.Add(Item("Закрыть архив", Keys.Control | Keys.W, (_, _) => CloseArchive()));
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add(Item("Выход", Keys.Alt | Keys.F4, (_, _) => Close()));
        var cmd = new ToolStripMenuItem("&Команды");
        cmd.DropDownItems.Add(Item("Добавить…", Keys.Alt | Keys.A, (_, _) => CmdAdd()));
        cmd.DropDownItems.Add(Item("Извлечь…", Keys.Alt | Keys.E, (_, _) => CmdExtract()));
        cmd.DropDownItems.Add(Item("Проверить", Keys.Alt | Keys.T, (_, _) => CmdTest()));
        cmd.DropDownItems.Add(Item("Удалить", Keys.Delete, (_, _) => CmdDelete(), showShortcut: true));
        cmd.DropDownItems.Add(Item("Переименовать", Keys.F2, (_, _) => CmdRename()));
        cmd.DropDownItems.Add(new ToolStripSeparator());
        cmd.DropDownItems.Add(Item("Свойства", Keys.Alt | Keys.Enter, (_, _) => CmdInfo()));
        cmd.DropDownItems.Add(Item("Обновить", Keys.F5, (_, _) => Reload()));
        var tools = new ToolStripMenuItem("&Сервис");
        tools.DropDownItems.Add(Item("Интеграция с Windows…", Keys.None, (_, _) => { using var f = new SettingsForm(); f.ShowDialog(this); }));
        var help = new ToolStripMenuItem("&Справка");
        help.DropDownItems.Add(Item("О программе", Keys.F1, (_, _) => About()));
        menu.Items.AddRange(new ToolStripItem[] { file, cmd, tools, help });
        MainMenuStrip = menu;
        Controls.Add(menu);
    }

    static ToolStripMenuItem Item(string text, Keys keys, EventHandler onClick, bool showShortcut = true)
    {
        var i = new ToolStripMenuItem(text, null, onClick);
        if (keys != Keys.None)
        {
            if (keys == Keys.Delete) i.ShortcutKeyDisplayString = "Del";
            else i.ShortcutKeys = keys;
            i.ShowShortcutKeys = showShortcut;
        }
        return i;
    }

    void BuildToolbar()
    {
        int px = LogicalToDeviceUnits(28);
        _tools.ImageScalingSize = new Size(px, px);
        void B(string key, string text, char glyph, Color c, Action a)
        {
            var b = new ToolStripButton(text, Icons.Glyph(glyph, c, px), (_, _) => a())
            {
                TextImageRelation = TextImageRelation.ImageAboveText, AutoSize = true, Padding = new Padding(8, 2, 8, 2),
            };
            _tools.Items.Add(b);
            _cmd[key] = b;
        }
        B("add", "Добавить", '\uE710', Color.FromArgb(16, 124, 16), CmdAdd);
        B("extract", "Извлечь", '\uE896', Color.FromArgb(0, 103, 192), CmdExtract);
        B("test", "Проверить", '\uE73E', Color.FromArgb(0, 140, 140), CmdTest);
        _tools.Items.Add(new ToolStripSeparator());
        B("delete", "Удалить", '\uE74D', Color.FromArgb(196, 43, 28), CmdDelete);
        B("info", "Свойства", '\uE946', Color.FromArgb(90, 90, 90), CmdInfo);
        _tools.Items.Add(new ToolStripSeparator());
        B("settings", "Интеграция", '\uE713', Color.FromArgb(90, 90, 90), () => { using var f = new SettingsForm(); f.ShowDialog(this); });
        Controls.Add(_tools);
    }

    void BuildAddressBar()
    {
        var bar = _addressBar = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, Height = LogicalToDeviceUnits(34), Padding = new Padding(6, 3, 6, 3) };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        int px = LogicalToDeviceUnits(18);
        var up = new Button { Image = Icons.Glyph('\uE74A', Color.FromArgb(60, 60, 60), px), Width = LogicalToDeviceUnits(30), Height = LogicalToDeviceUnits(26), FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 0, 4, 0) };
        up.FlatAppearance.BorderSize = 0;
        new ToolTip().SetToolTip(up, "Вверх (Backspace)");
        up.Click += (_, _) => GoUp();
        _address.Dock = DockStyle.Fill;
        _address.Font = new Font("Segoe UI", 10f);
        _address.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            var p = _address.Text.Trim().Trim('"');
            if (Directory.Exists(p)) ShowFolder(p);
            else if (File.Exists(p)) OpenPath(p);
            else Ui.Error(this, "Путь не найден.");
        };
        bar.Controls.Add(up, 0, 0);
        bar.Controls.Add(_address, 1, 0);
        Controls.Add(bar);
    }

    void BuildList()
    {
        Icons.Init(LogicalToDeviceUnits(16));
        _list.SmallImageList = Icons.Small;
        string[] cols = { "Имя", "Размер", "Изменён", "Тип", "CRC" };
        int[] widths = { 380, 110, 150, 150, 90 };
        var saved = AppSettings.Current.ColumnWidths;
        for (int i = 0; i < cols.Length; i++)
            _list.Columns.Add(cols[i], LogicalToDeviceUnits(saved.Count == cols.Length ? saved[i] : widths[i]), i == 1 ? HorizontalAlignment.Right : HorizontalAlignment.Left);
        _list.HandleCreated += (_, _) => Native.SetWindowTheme(_list.Handle, "Explorer", null);
        _list.RetrieveVirtualItem += (_, e) =>
            e.Item = e.ItemIndex >= 0 && e.ItemIndex < _rows.Count ? MakeItem(_rows[e.ItemIndex]) : new ListViewItem(new[] { "", "", "", "", "" });
        _list.DoubleClick += (_, _) => ActivateSelected();
        _list.KeyDown += ListKeyDown;
        _list.ColumnClick += (_, e) => { if (_sortCol == e.Column) _sortDesc = !_sortDesc; else { _sortCol = e.Column; _sortDesc = false; } SortRows(); };
        _list.SelectedIndexChanged += (_, _) => UpdateStatus();
        _list.VirtualItemsSelectionRangeChanged += (_, _) => UpdateStatus();
        _list.ItemDrag += (_, _) => DragOut();
        _list.DragEnter += (_, e) => e.Effect = e.Data!.GetDataPresent(DataFormats.FileDrop) && !_draggingOut ? DragDropEffects.Copy : DragDropEffects.None;
        _list.DragDrop += (_, e) => { if (e.Data!.GetData(DataFormats.FileDrop) is string[] files) DropIn(files); };
        DragEnter += (_, e) => e.Effect = e.Data!.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        DragDrop += (_, e) => { if (e.Data!.GetData(DataFormats.FileDrop) is string[] files) DropIn(files); };

        var ctx = new ContextMenuStrip();
        ctx.Items.Add("Открыть", null, (_, _) => ActivateSelected());
        ctx.Items.Add("Извлечь…", null, (_, _) => CmdExtract());
        ctx.Items.Add("Добавить в архив…", null, (_, _) => CmdAdd());
        ctx.Items.Add("Проверить", null, (_, _) => CmdTest());
        ctx.Items.Add(new ToolStripSeparator());
        ctx.Items.Add("Переименовать", null, (_, _) => CmdRename());
        ctx.Items.Add("Удалить", null, (_, _) => CmdDelete());
        ctx.Items.Add(new ToolStripSeparator());
        ctx.Items.Add("Свойства", null, (_, _) => CmdInfo());
        _list.ContextMenuStrip = ctx;
    }

    ListViewItem MakeItem(Row r)
    {
        var it = new ListViewItem(r.Name, r.Icon);
        it.SubItems.Add(r.Size.HasValue && !r.IsUp ? Fmt.Size(r.Size.Value) : "");
        it.SubItems.Add(r.Modified is { } m && m != default ? m.ToString("dd.MM.yyyy HH:mm") : "");
        it.SubItems.Add(r.Type);
        it.SubItems.Add(r.Crc);
        return it;
    }

    void SaveLayout()
    {
        var s = AppSettings.Current;
        s.Maximized = WindowState == FormWindowState.Maximized;
        if (WindowState == FormWindowState.Normal) { s.WindowWidth = Width; s.WindowHeight = Height; }
        s.ColumnWidths = _list.Columns.Cast<ColumnHeader>().Select(c => c.Width * 96 / DeviceDpi).ToList();
        if (_archive == null && _fsFolder.Length > 0) s.LastFolder = _fsFolder;
        else if (_archive != null) s.LastFolder = Path.GetDirectoryName(RootArchive(_archive).FilePath) ?? "";
        s.Save();
    }

    static ArchiveModel RootArchive(ArchiveModel m) { while (m.ParentArchive != null) m = m.ParentArchive; return m; }

    // ================================================================ navigation

    public void ShowStart(string? path)
    {
        if (path != null && File.Exists(path)) { OpenPath(path); return; }
        if (path != null && Directory.Exists(path)) { ShowFolder(path); return; }
        var last = AppSettings.Current.LastFolder;
        ShowFolder(Directory.Exists(last) ? last : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    }

    void ShowFolder(string folder, string? select = null)
    {
        _archive = null;
        _fsFolder = folder;
        var rows = new List<Row>();
        if (folder.Length == 0)
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                string label = d.Name;
                try { if (d.IsReady) label = $"{d.VolumeLabel} ({d.Name.TrimEnd('\\')})"; } catch { }
                ulong? free = null; try { if (d.IsReady) free = (ulong)d.TotalFreeSpace; } catch { }
                rows.Add(new Row { Name = label, IsDir = true, IsDrive = true, FsPath = d.Name, Size = free, Type = "Диск (свободно)", Icon = Icons.For(d.Name, false, d.Name) });
            }
        }
        else
        {
            rows.Add(new Row { Name = "..", IsUp = true, IsDir = true, Icon = Icons.For("", true) });
            try
            {
                var di = new DirectoryInfo(folder);
                foreach (var d in di.EnumerateDirectories())
                {
                    if ((d.Attributes & FileAttributes.Hidden) != 0 && (d.Attributes & FileAttributes.System) != 0) continue;
                    rows.Add(new Row { Name = d.Name, IsDir = true, FsPath = d.FullName, Modified = d.LastWriteTime, Type = "Папка", Icon = Icons.For(d.Name, true) });
                }
                foreach (var f in di.EnumerateFiles())
                {
                    if ((f.Attributes & FileAttributes.Hidden) != 0 && (f.Attributes & FileAttributes.System) != 0) continue;
                    rows.Add(new Row
                    {
                        Name = f.Name, FsPath = f.FullName, Size = (ulong)f.Length, Modified = f.LastWriteTime,
                        Type = Formats.LooksLikeArchive(f.Name) ? "Архив " + f.Extension.TrimStart('.').ToUpperInvariant() : f.Extension.TrimStart('.').ToUpperInvariant(),
                        Icon = Icons.For(f.Name, false, f.FullName),
                    });
                }
            }
            catch (Exception ex) { Ui.Error(this, ex.Message); }
        }
        _address.Text = folder.Length == 0 ? "Этот компьютер" : folder;
        Text = (folder.Length == 0 ? "Этот компьютер" : folder) + " — Arkiva";
        SetRows(rows, select);
        UpdateCommands();
    }

    void ShowArchiveFolder(string folder, string? select = null)
    {
        if (_archive == null) return;
        var node = _archive.Find(folder) ?? _archive.Root;
        _archiveFolder = node.FullPath;
        var rows = new List<Row> { new() { Name = "..", IsUp = true, IsDir = true, Icon = Icons.For("", true) } };
        foreach (var c in node.Children.Values)
        {
            rows.Add(new Row
            {
                Name = c.Name, IsDir = c.IsDir, Node = c, Size = c.TotalSize, Modified = c.Modified,
                Type = c.IsDir ? $"Папка ({c.FileCount})" : (c.Entry?.Method ?? "") + (c.Entry?.Encrypted == true ? " 🔒" : ""),
                Crc = c.Entry != null && !c.IsDir && c.Entry.Crc != 0 ? c.Entry.Crc.ToString("X8") : "",
                Icon = Icons.For(c.Name, c.IsDir),
            });
        }
        var disp = _archive.DisplayPath + (_archiveFolder.Length > 0 ? "\\" + _archiveFolder : "");
        _address.Text = disp;
        Text = Path.GetFileName(_archive.DisplayPath) + (_archiveFolder.Length > 0 ? "\\" + _archiveFolder : "") + " — Arkiva";
        SetRows(rows, select);
        UpdateCommands();
    }

    void SetRows(List<Row> rows, string? select)
    {
        // Shrink the virtual list before swapping data: otherwise the ListView may ask
        // for an old index that no longer exists in the new (shorter) list.
        _list.BeginUpdate();
        try
        {
            _list.SelectedIndices.Clear();
            _list.VirtualListSize = 0;
            _rows = rows;
            SortRows(false);
            _list.VirtualListSize = _rows.Count;
        }
        finally { _list.EndUpdate(); }
        _list.Invalidate();
        int idx = select == null ? -1 : _rows.FindIndex(r => r.Name.Equals(select, StringComparison.OrdinalIgnoreCase));
        if (idx < 0 && _rows.Count > 0) idx = 0;
        if (idx >= 0)
        {
            _list.FocusedItem = _list.Items[idx];
            _list.SelectedIndices.Add(idx);
            _list.EnsureVisible(idx);
        }
        UpdateStatus();
    }

    void SortRows(bool refresh = true)
    {
        int Cmp(Row a, Row b)
        {
            if (a.IsUp != b.IsUp) return a.IsUp ? -1 : 1;
            if (a.IsDir != b.IsDir) return a.IsDir ? -1 : 1;
            int r = _sortCol switch
            {
                1 => Nullable.Compare(a.Size, b.Size),
                2 => Nullable.Compare(a.Modified, b.Modified),
                3 => string.Compare(a.Type, b.Type, StringComparison.CurrentCultureIgnoreCase),
                4 => string.CompareOrdinal(a.Crc, b.Crc),
                _ => 0,
            };
            if (r == 0) r = NaturalCompare(a.Name, b.Name);
            return _sortDesc ? -r : r;
        }
        _rows.Sort(Cmp);
        if (refresh) _list.Invalidate();
    }

    [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int StrCmpLogicalW(string a, string b);
    static int NaturalCompare(string a, string b) => StrCmpLogicalW(a, b);

    void GoUp()
    {
        if (_archive != null)
        {
            if (_archiveFolder.Length > 0)
            {
                var name = Path.GetFileName(_archiveFolder);
                ShowArchiveFolder(Path.GetDirectoryName(_archiveFolder) ?? "", name);
            }
            else if (_archive.ParentArchive != null)
            {
                var nested = _archive.NestedName!;
                _archive = _archive.ParentArchive;
                ShowArchiveFolder(Path.GetDirectoryName(nested) ?? "", Path.GetFileName(nested));
            }
            else
            {
                var p = _archive.FilePath;
                ShowFolder(Path.GetDirectoryName(p) ?? "", Path.GetFileName(p));
            }
        }
        else if (_fsFolder.Length > 0)
        {
            var parent = Directory.GetParent(_fsFolder);
            ShowFolder(parent?.FullName ?? "", parent == null ? null : new DirectoryInfo(_fsFolder).Name);
        }
    }

    List<Row> Selected() => _list.SelectedIndices.Cast<int>().Where(i => i >= 0 && i < _rows.Count).Select(i => _rows[i]).Where(r => !r.IsUp).ToList();

    void ActivateSelected()
    {
        var sel = _list.SelectedIndices.Cast<int>().Where(i => i >= 0 && i < _rows.Count).Select(i => _rows[i]).ToList();
        if (sel.Count != 1) return;
        var r = sel[0];
        if (r.IsUp) { GoUp(); return; }
        if (_archive == null)
        {
            if (r.IsDir) ShowFolder(r.FsPath!);
            else OpenPath(r.FsPath!);
            return;
        }
        if (r.IsDir) { ShowArchiveFolder(r.Node!.FullPath); return; }
        OpenEntry(r.Node!);
    }

    /// <summary>Opens a file: archives inside Arkiva, everything else with the default program.</summary>
    public void OpenPath(string path)
    {
        if (Formats.LooksLikeArchive(path) || Formats.Sniff(path) != null)
        {
            if (TryOpenArchive(path, out var model))
            {
                _archive = model;
                ShowArchiveFolder("");
                return;
            }
            if (!Formats.LooksLikeArchive(path)) ShellOpen(path);
            return;
        }
        ShellOpen(path);
    }

    bool TryOpenArchive(string path, out ArchiveModel? model)
    {
        model = null;
        ArchiveModel? result = null;
        Exception? error = null;
        Cursor = Cursors.WaitCursor;
        try
        {
            var task = Task.Run(() => ArchiveEngine.Open(path, retry => (string?)Invoke(() => PasswordDialog.Ask(this, Path.GetFileName(path), retry))));
            while (!task.IsCompleted) { Application.DoEvents(); Thread.Sleep(10); }
            result = task.IsFaulted ? null : task.Result;
            error = task.Exception?.InnerException;
        }
        finally { Cursor = Cursors.Default; }
        if (error is OperationCanceledException) return false;
        if (error != null)
        {
            Ui.Error(this, $"Не удалось открыть «{Path.GetFileName(path)}» как архив.\n{Ui.Describe(error)}");
            return false;
        }
        model = result;
        return true;
    }

    void OpenEntry(ArchiveNode node)
    {
        string? tmp = null;
        var model = _archive!;
        if (!ProgressForm.Run(this, "Извлечение " + node.Name, sink => tmp = ArchiveEngine.ExtractToTemp(model, new[] { node }, node.Parent?.FullPath ?? "", sink)) || tmp == null)
            return;
        _tempDirs.Add(tmp);
        var file = Path.Combine(tmp, ArchiveEngine.SafeRelativePath(node.Name));
        if (!File.Exists(file)) return;
        // Nested archive -> browse it inside Arkiva
        if ((Formats.LooksLikeArchive(file) || Formats.Sniff(file) != null) && TryOpenArchive(file, out var nested) && nested != null)
        {
            nested.ParentArchive = model;
            nested.NestedName = node.FullPath;
            _archive = nested;
            ShowArchiveFolder("");
            return;
        }
        ShellOpen(file);
    }

    void ShellOpen(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1155)
        {
            Process.Start("rundll32.exe", $"shell32.dll,OpenAs_RunDLL {path}");
        }
        catch (Exception ex) { Ui.Error(this, ex.Message); }
    }

    void CloseArchive()
    {
        if (_archive == null) return;
        var p = RootArchive(_archive).FilePath;
        ShowFolder(Path.GetDirectoryName(p) ?? "", Path.GetFileName(p));
    }

    void Reload()
    {
        if (_archive == null) { ShowFolder(_fsFolder); return; }
        ReopenArchive();
    }

    void ReopenArchive()
    {
        if (_archive == null) return;
        var folder = _archiveFolder;
        var pwd = _archive.Password;
        try
        {
            var m = ArchiveEngine.Open(_archive.FilePath, _ => pwd);
            m.Password = pwd;
            _archive = m;
            ShowArchiveFolder(m.Find(folder) != null ? folder : "");
        }
        catch (Exception ex) { Ui.Error(this, Ui.Describe(ex)); CloseArchive(); }
    }

    void ListKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Enter when !e.Alt: ActivateSelected(); e.Handled = true; break;
            case Keys.Back: GoUp(); e.Handled = true; break;
            case Keys.A when e.Control:
                for (int i = 0; i < _rows.Count; i++) if (!_rows[i].IsUp) _list.SelectedIndices.Add(i);
                e.Handled = true; break;
        }
    }

    // ================================================================ commands

    void UpdateCommands()
    {
        bool inArchive = _archive != null;
        _cmd["delete"].Enabled = !inArchive || _archive!.CanModify;
        _cmd["add"].Enabled = !inArchive || _archive!.CanModify;
    }

    void UpdateStatus()
    {
        var sel = Selected();
        ulong size = 0; foreach (var r in sel) size += r.Size ?? 0;
        _statusLeft.Text = sel.Count > 0 ? $"Выбрано: {sel.Count}  ({Fmt.Size(size)})" : $"Объектов: {_rows.Count(r => !r.IsUp)}";
        if (_archive != null)
        {
            var a = _archive;
            double ratio = a.UnpackedSize > 0 ? 100.0 * a.PackedSize / a.UnpackedSize : 0;
            _statusRight.Text = $"{Formats.FormatName(a.Format)}  •  {a.Entries.Count(e => !e.IsDir)} файлов  •  {Fmt.Size(a.UnpackedSize)} → {Fmt.Size((ulong)a.PackedSize)} ({ratio:0.#}%)" +
                                (a.IsSolid ? "  •  solid" : "") + (a.HasEncrypted ? "  •  🔒" : "");
        }
        else _statusRight.Text = "";
    }

    void OpenArchiveDialog()
    {
        using var d = new OpenFileDialog
        {
            Title = "Открыть архив",
            Filter = "Архивы|" + string.Join(";", Formats.Associable.Select(a => "*" + a.Ext).Concat(Formats.ZipFamily.Select(z => "*" + z)).Distinct()) + "|Все файлы|*.*",
            InitialDirectory = _archive == null ? _fsFolder : Path.GetDirectoryName(RootArchive(_archive).FilePath),
        };
        if (d.ShowDialog(this) == DialogResult.OK) OpenPath(d.FileName);
    }

    void CreateFromDialog()
    {
        using var d = new OpenFileDialog { Title = "Выберите файлы для архивации", Multiselect = true, InitialDirectory = _fsFolder };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        var result = AddDialog.Run(this, d.FileNames);
        if (result != null) ShowFolder(Path.GetDirectoryName(result)!, Path.GetFileName(result));
    }

    void CmdAdd()
    {
        if (_archive == null)
        {
            var sel = Selected().Where(r => r.FsPath != null && !r.IsDrive).Select(r => r.FsPath!).ToList();
            if (sel.Count == 0) { CreateFromDialog(); return; }
            var result = AddDialog.Run(this, sel);
            if (result != null) ShowFolder(Path.GetDirectoryName(result)!, Path.GetFileName(result));
            return;
        }
        if (!_archive.CanModify) { Ui.Error(this, "В этот архив нельзя добавлять файлы (поддерживаются 7z, zip, tar, wim)."); return; }
        using var d = new OpenFileDialog { Title = "Добавить файлы в архив", Multiselect = true };
        if (d.ShowDialog(this) == DialogResult.OK) AddToArchive(d.FileNames);
    }

    void AddToArchive(string[] files)
    {
        var model = _archive!;
        var folder = _archiveFolder;
        if (ProgressForm.Run(this, "Добавление в " + Path.GetFileName(model.FilePath), sink => ArchiveEngine.Add(model, files, folder, sink)))
            ReopenArchive();
        else ReopenArchive();
    }

    void DropIn(string[] files)
    {
        if (files.Length == 0) return;
        if (_archive != null)
        {
            if (!_archive.CanModify) { Ui.Error(this, "В этот архив нельзя добавлять файлы."); return; }
            if (MessageBox.Show(this, $"Добавить {files.Length} объект(ов) в архив «{Path.GetFileName(_archive.FilePath)}»?", "Arkiva",
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
                AddToArchive(files);
            return;
        }
        if (files.Length == 1 && File.Exists(files[0]) && Formats.LooksLikeArchive(files[0])) { OpenPath(files[0]); return; }
        var result = AddDialog.Run(this, files);
        if (result != null) ShowFolder(Path.GetDirectoryName(result)!, Path.GetFileName(result));
    }

    void CmdExtract()
    {
        if (_archive == null)
        {
            var archives = Selected().Where(r => !r.IsDir && r.FsPath != null).Select(r => r.FsPath!).ToList();
            if (archives.Count == 0) { Ui.Error(this, "Выберите архив(ы) для извлечения."); return; }
            ExtractFiles(this, archives, dialog: true);
            ShowFolder(_fsFolder);
            return;
        }
        var model = _archive;
        var sel = Selected();
        var root = RootArchive(model);
        var suggested = Path.Combine(Path.GetDirectoryName(root.FilePath)!, ArchiveEngine.SmartFolderName(root.FilePath));
        using var d = new ExtractDialog(suggested, model.HasEncrypted && string.IsNullOrEmpty(model.Password));
        if (d.ShowDialog(this) != DialogResult.OK) return;
        if (d.Password != null) model.Password = d.Password;
        var dest = d.Destination;
        var mode = d.Mode;
        var folder = _archiveFolder;
        List<int>? idx = sel.Count == 0 ? null : sel.SelectMany(r => r.Node!.AllIndexes()).Distinct().ToList();
        bool ok = ProgressForm.Run(this, "Извлечение: " + Path.GetFileName(model.FilePath), sink =>
        {
            if (idx == null && folder.Length == 0) ArchiveEngine.ExtractAll(model, dest, mode, sink);
            else ArchiveEngine.Extract(model, dest, idx ?? model.Find(folder)!.AllIndexes().ToList(), folder, mode, sink);
        });
        if (ok && d.OpenAfter) ShellOpen(dest);
    }

    /// <summary>Extracts several archives (used by the toolbar in file mode and by Explorer verbs).</summary>
    public static void ExtractFiles(IWin32Window? owner, IReadOnlyList<string> archives, bool dialog, bool smart = false)
    {
        string? baseDest = null;
        OverwriteMode mode = OverwriteMode.Ask;
        string? password = null;
        bool openAfter = false;
        if (dialog)
        {
            var first = archives[0];
            var suggest = archives.Count == 1 ? Path.Combine(Path.GetDirectoryName(first)!, ArchiveEngine.SmartFolderName(first)) : Path.GetDirectoryName(first)!;
            using var d = new ExtractDialog(suggest, false);
            if (owner == null) d.StartPosition = FormStartPosition.CenterScreen;
            if (d.ShowDialog(owner) != DialogResult.OK) return;
            baseDest = d.Destination; mode = d.Mode; password = d.Password; openAfter = d.OpenAfter;
        }
        string? lastDest = null;
        foreach (var a in archives)
        {
            string dest = baseDest != null
                ? (archives.Count == 1 ? baseDest : Path.Combine(baseDest, ArchiveEngine.SmartFolderName(a)))
                : smart ? Path.Combine(Path.GetDirectoryName(a)!, ArchiveEngine.SmartFolderName(a)) : Path.GetDirectoryName(a)!;
            lastDest = dest;
            if (!ProgressForm.Run(owner, "Извлечение: " + Path.GetFileName(a), sink =>
                {
                    var m = ArchiveEngine.Open(a, retry => sink.AskPassword(Path.GetFileName(a), retry));
                    if (password != null) m.Password = password;
                    ArchiveEngine.ExtractAll(m, dest, mode, sink);
                }, standalone: owner == null))
                break;
        }
        if (openAfter && lastDest != null) Process.Start(new ProcessStartInfo(lastDest) { UseShellExecute = true });
    }

    public static void TestFiles(IWin32Window? owner, IReadOnlyList<string> archives)
    {
        var results = new List<string>();
        foreach (var a in archives)
        {
            bool okResult = false;
            if (!ProgressForm.Run(owner, "Проверка: " + Path.GetFileName(a), sink =>
                {
                    var m = ArchiveEngine.Open(a, retry => sink.AskPassword(Path.GetFileName(a), retry));
                    okResult = ArchiveEngine.Test(m, sink);
                }, standalone: owner == null))
            {
                results.Add($"✖ {Path.GetFileName(a)}: проверка прервана или ошибка");
                continue;
            }
            results.Add(okResult ? $"✔ {Path.GetFileName(a)}: ошибок не найдено" : $"✖ {Path.GetFileName(a)}: архив повреждён");
        }
        bool allOk = results.All(r => r.StartsWith('✔'));
        MessageBox.Show(owner, string.Join("\n", results), "Проверка архива", MessageBoxButtons.OK, allOk ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    void CmdTest()
    {
        if (_archive != null)
        {
            var model = _archive;
            bool okResult = false;
            if (ProgressForm.Run(this, "Проверка: " + Path.GetFileName(model.FilePath), sink => okResult = ArchiveEngine.Test(model, sink)))
                MessageBox.Show(this, okResult ? "Ошибок не найдено." : "Архив повреждён или пароль неверен.", "Проверка архива",
                    MessageBoxButtons.OK, okResult ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            return;
        }
        var archives = Selected().Where(r => !r.IsDir && r.FsPath != null).Select(r => r.FsPath!).ToList();
        if (archives.Count == 0) { Ui.Error(this, "Выберите архив(ы) для проверки."); return; }
        TestFiles(this, archives);
    }

    void CmdDelete()
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        if (_archive == null)
        {
            if (sel.Any(r => r.IsDrive)) return;
            if (MessageBox.Show(this, $"Переместить в корзину объектов: {sel.Count}?", "Удаление", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            foreach (var r in sel)
            {
                try
                {
                    if (r.IsDir) Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(r.FsPath!, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    else Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(r.FsPath!, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { Ui.Error(this, ex.Message); }
            }
            ShowFolder(_fsFolder);
            return;
        }
        if (!_archive.CanModify) { Ui.Error(this, "Из этого архива нельзя удалять файлы (поддерживаются 7z, zip, tar, wim)."); return; }
        if (MessageBox.Show(this, $"Удалить из архива объектов: {sel.Count}? Это действие нельзя отменить.", "Удаление из архива",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        var model = _archive;
        var idx = sel.SelectMany(r => r.Node!.AllIndexes()).Distinct().ToList();
        ProgressForm.Run(this, "Удаление из архива", sink => ArchiveEngine.Delete(model, idx, sink));
        ReopenArchive();
    }

    void CmdRename()
    {
        var sel = Selected();
        if (sel.Count != 1 || sel[0].IsDrive) return;
        var r = sel[0];
        var newName = Prompt("Переименовать", "Новое имя:", r.Name);
        if (string.IsNullOrWhiteSpace(newName) || newName == r.Name) return;
        if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { Ui.Error(this, "Имя содержит недопустимые символы."); return; }
        if (_archive == null)
        {
            try
            {
                var target = Path.Combine(Path.GetDirectoryName(r.FsPath!)!, newName);
                if (r.IsDir) Directory.Move(r.FsPath!, target); else File.Move(r.FsPath!, target);
                ShowFolder(_fsFolder, newName);
            }
            catch (Exception ex) { Ui.Error(this, ex.Message); }
            return;
        }
        if (!_archive.CanModify) { Ui.Error(this, "Этот архив нельзя изменять."); return; }
        var model = _archive;
        ProgressForm.Run(this, "Переименование", sink => ArchiveEngine.Rename(model, r.Node!, newName, sink));
        ReopenArchive();
    }

    string? Prompt(string title, string label, string value)
    {
        using var f = new Form();
        Ui.Prepare(f, title);
        var grid = Ui.Grid(1);
        var box = new TextBox { Width = 380, Text = value };
        grid.Controls.Add(new Label { Text = label, AutoSize = true });
        grid.Controls.Add(box);
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Отмена", DialogResult = DialogResult.Cancel };
        f.Controls.Add(grid); f.Controls.Add(Ui.Buttons(cancel, ok));
        f.AcceptButton = ok; f.CancelButton = cancel;
        f.AutoSize = true; f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        f.Shown += (_, _) => { var dot = value.LastIndexOf('.'); box.Select(0, dot > 0 ? dot : value.Length); };
        return f.ShowDialog(this) == DialogResult.OK ? box.Text.Trim() : null;
    }

    void CmdInfo()
    {
        if (_archive != null && Selected().Count == 0)
        {
            var a = _archive;
            double ratio = a.UnpackedSize > 0 ? 100.0 * a.PackedSize / a.UnpackedSize : 0;
            MessageBox.Show(this,
                $"Архив:\t{a.DisplayPath}\nФормат:\t{Formats.FormatName(a.Format)}\nФайлов:\t{a.Entries.Count(e => !e.IsDir)}\nПапок:\t{a.Root.Descendants().Count(n => n.IsDir)}\n" +
                $"Размер:\t{Fmt.Size(a.UnpackedSize)} ({Fmt.Exact(a.UnpackedSize)} байт)\nСжатый:\t{Fmt.Size((ulong)a.PackedSize)} ({Fmt.Exact((ulong)a.PackedSize)} байт)\n" +
                $"Степень:\t{ratio:0.0}%\nНепрерывный:\t{(a.IsSolid ? "да" : "нет")}\nШифрование:\t{(a.HasEncrypted ? "да" : "нет")}\n" +
                $"Методы:\t{string.Join(", ", a.Entries.Select(e => e.Method).Where(m => m.Length > 0).Distinct().Take(6))}",
                "Свойства архива", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var sel = Selected();
        if (sel.Count == 0) return;
        if (sel.Count == 1 && sel[0].Node is { } n)
        {
            var e = n.Entry;
            MessageBox.Show(this,
                $"Имя:\t{n.FullPath}\nРазмер:\t{Fmt.Size(n.TotalSize)} ({Fmt.Exact(n.TotalSize)} байт)\n" +
                (n.IsDir ? $"Файлов:\t{n.FileCount}\n" : "") +
                $"Изменён:\t{n.Modified:g}\n" +
                (e != null && !n.IsDir ? $"CRC32:\t{e.Crc:X8}\nМетод:\t{e.Method}\nЗашифрован:\t{(e.Encrypted ? "да" : "нет")}\n" : ""),
                "Свойства", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        ulong total = 0; foreach (var r in sel) total += r.Size ?? 0;
        MessageBox.Show(this, $"Объектов: {sel.Count}\nРазмер: {Fmt.Size(total)} ({Fmt.Exact(total)} байт)", "Свойства", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    bool _draggingOut;

    void DragOut()
    {
        if (_archive == null)
        {
            var paths = Selected().Where(r => r.FsPath != null && !r.IsDrive).Select(r => r.FsPath!).ToArray();
            if (paths.Length > 0) { _draggingOut = true; DoDragDrop(new DataObject(DataFormats.FileDrop, paths), DragDropEffects.Copy | DragDropEffects.Move); _draggingOut = false; }
            return;
        }
        var sel = Selected();
        if (sel.Count == 0) return;
        var model = _archive;
        var folder = _archiveFolder;
        string? tmp = null;
        if (!ProgressForm.Run(this, "Подготовка файлов…", sink => tmp = ArchiveEngine.ExtractToTemp(model, sel.Select(r => r.Node!).ToList(), folder, sink)) || tmp == null) return;
        _tempDirs.Add(tmp);
        var items = sel.Select(r => Path.Combine(tmp, ArchiveEngine.SafeRelativePath(r.Name))).Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
        if (items.Length == 0) return;
        _draggingOut = true;
        try { DoDragDrop(new DataObject(DataFormats.FileDrop, items), DragDropEffects.Copy); }
        finally { _draggingOut = false; }
    }

    void About()
    {
        MessageBox.Show(this,
            $"Arkiva {Application.ProductVersion.Split('+')[0]}\nБыстрый архиватор для Windows.\n\n" +
            "Открывает: 7z, ZIP, RAR/RAR5, TAR, GZ, BZ2, XZ, LZMA, CAB, ISO, UDF, WIM, ARJ, LZH, CPIO, RPM, DEB, DMG, VHD, MSI, CHM,\n" +
            "а также контейнеры на основе ZIP: 3MF, JAR, APK, DOCX/XLSX/PPTX, EPUB, NUPKG, CBZ и др.\n" +
            "Создаёт: 7z, ZIP, TAR, TAR.GZ, TAR.XZ, TAR.BZ2, GZ, XZ, BZ2, WIM.\n\n" +
            "Движок сжатия: 7-Zip (7z.dll), © Igor Pavlov, лицензия GNU LGPL + unRAR restriction.",
            "О программе", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Delete && _list.Focused) { CmdDelete(); return true; }
        if (keyData == (Keys.Alt | Keys.Enter)) { CmdInfo(); return true; }
        if (keyData == Keys.F2 && _list.Focused) { CmdRename(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}
