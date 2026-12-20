using Arkiva.Engine;
using Arkiva.Shell;
using SevenZip;
using Formats = Arkiva.Engine.Formats;

namespace Arkiva.UI;

public sealed class AddDialog : Form
{
    static readonly string[] FormatList = { "7z", "zip", "tar", "tar.gz", "tar.xz", "tar.bz2", "gz", "xz", "bz2", "wim" };
    static readonly (string Name, int Level)[] Levels =
        { ("Без сжатия", 0), ("Скоростной", 1), ("Быстрый", 3), ("Нормальный", 5), ("Максимальный", 7), ("Ультра", 9) };

    readonly TextBox _path = new() { Width = 380 };
    readonly ComboBox _format = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
    readonly ComboBox _level = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
    readonly ComboBox _method = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
    readonly NumericUpDown _threads = new() { Minimum = 1, Maximum = 256, Width = 70 };
    readonly ComboBox _volume = new() { Width = 140 };
    readonly CheckBox _solid = new() { Text = "Непрерывный архив (лучше сжатие)", AutoSize = true };
    readonly TextBox _pass = new() { Width = 230, UseSystemPasswordChar = true };
    readonly TextBox _pass2 = new() { Width = 230, UseSystemPasswordChar = true };
    readonly CheckBox _encNames = new() { Text = "Шифровать имена файлов", AutoSize = true };
    readonly CheckBox _delete = new() { Text = "Удалить исходные файлы после упаковки (в корзину)", AutoSize = true };

    public CreateOptions Options { get; } = new();

    public AddDialog(IReadOnlyList<string> sources)
    {
        Ui.Prepare(this, "Добавить в архив");
        if (Owner == null) StartPosition = FormStartPosition.CenterScreen;
        var s = AppSettings.Current;
        var grid = Ui.Grid(3);
        void Row(string label, Control c, Control? extra = null)
        {
            grid.Controls.Add(Ui.Label(label));
            grid.Controls.Add(c);
            if (extra != null) grid.Controls.Add(extra); else grid.SetColumnSpan(c, 2);
        }
        var browse = new Button { Text = "…", Width = 34, Height = 26 };
        Row("Архив:", _path, browse);
        _format.Items.AddRange(FormatList);
        foreach (var l in Levels) _level.Items.Add(l.Name);
        Row("Формат:", _format);
        Row("Уровень сжатия:", _level);
        Row("Метод:", _method);
        Row("Потоков CPU:", _threads);
        _volume.Items.AddRange(new object[] { "", "10M", "100M", "700M", "1G", "4092M" });
        Row("Разбить на тома:", _volume);
        grid.Controls.Add(new Label()); grid.Controls.Add(_solid); grid.SetColumnSpan(_solid, 2);
        var showPass = new CheckBox { Text = "Показать", AutoSize = true };
        showPass.CheckedChanged += (_, _) => { _pass.UseSystemPasswordChar = _pass2.UseSystemPasswordChar = !showPass.Checked; };
        Row("Пароль:", _pass, showPass);
        Row("Повтор пароля:", _pass2);
        grid.Controls.Add(new Label()); grid.Controls.Add(_encNames); grid.SetColumnSpan(_encNames, 2);
        grid.Controls.Add(new Label()); grid.Controls.Add(_delete); grid.SetColumnSpan(_delete, 2);

        var ok = new Button { Text = "OK" };
        var cancel = new Button { Text = "Отмена", DialogResult = DialogResult.Cancel };
        Controls.Add(grid); Controls.Add(Ui.Buttons(cancel, ok));
        AcceptButton = ok; CancelButton = cancel;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;

        _threads.Value = Math.Min(256, Environment.ProcessorCount);
        _format.SelectedItem = FormatList.Contains(s.Format) ? s.Format : "7z";
        _level.SelectedIndex = Math.Max(0, Array.FindIndex(Levels, l => l.Level == s.Level));
        _solid.Checked = s.Solid;
        _path.Text = SuggestName(sources, (string)_format.SelectedItem!);
        UpdateFormat();

        _format.SelectedIndexChanged += (_, _) =>
        {
            _path.Text = ChangeExt(_path.Text, (string)_format.SelectedItem!);
            UpdateFormat();
        };
        browse.Click += (_, _) =>
        {
            using var d = new SaveFileDialog { FileName = Path.GetFileName(_path.Text), InitialDirectory = Path.GetDirectoryName(_path.Text), OverwritePrompt = false,
                Filter = "Все файлы|*.*" };
            if (d.ShowDialog(this) == DialogResult.OK) _path.Text = d.FileName;
        };
        ok.Click += (_, _) => Accept();
    }

    void UpdateFormat()
    {
        var f = (string)_format.SelectedItem!;
        _method.Items.Clear();
        string[] methods = f switch
        {
            "7z" => new[] { "LZMA2", "LZMA", "PPMd", "BZip2" },
            "zip" => new[] { "Deflate", "Deflate64", "BZip2", "LZMA" },
            _ => Array.Empty<string>(),
        };
        _method.Items.AddRange(methods);
        _method.Enabled = methods.Length > 0;
        if (methods.Length > 0) _method.SelectedIndex = 0;
        bool encryptable = f is "7z" or "zip";
        _pass.Enabled = _pass2.Enabled = encryptable;
        _encNames.Enabled = f == "7z";
        _solid.Enabled = f == "7z";
        _volume.Enabled = encryptable;
        _level.Enabled = f is not ("tar" or "wim");
    }

    static string Ext(string fmt) => "." + fmt;

    static string ChangeExt(string path, string fmt)
    {
        var name = path;
        foreach (var e in FormatList.OrderByDescending(x => x.Length))
            if (name.EndsWith("." + e, StringComparison.OrdinalIgnoreCase)) { name = name[..^(e.Length + 1)]; break; }
        return name + Ext(fmt);
    }

    public static string SuggestName(IReadOnlyList<string> sources, string fmt)
    {
        var first = sources[0].TrimEnd('\\');
        var dir = Path.GetDirectoryName(first) ?? first;
        string baseName;
        if (sources.Count == 1)
            baseName = Directory.Exists(first) ? Path.GetFileName(first) : Path.GetFileNameWithoutExtension(first);
        else
            baseName = Path.GetFileName(dir);
        if (string.IsNullOrEmpty(baseName)) baseName = "Архив";
        return Path.Combine(dir, baseName + Ext(fmt));
    }

    void Accept()
    {
        // When the password is shown in clear text the repeat field is optional.
        if (_pass.Enabled && _pass.UseSystemPasswordChar && _pass.Text != _pass2.Text)
        {
            Ui.Error(this, "Пароли не совпадают."); return;
        }
        var vol = Fmt.ParseSize(_volume.Text);
        if (vol == null) { Ui.Error(this, "Неверный размер тома. Пример: 100M, 4G."); return; }
        var path = _path.Text.Trim();
        if (path.Length == 0) return;
        try { path = Path.GetFullPath(path); } catch { Ui.Error(this, "Неверный путь к архиву."); return; }
        if (File.Exists(path) && MessageBox.Show(this, $"Файл {Path.GetFileName(path)} уже существует. Заменить?", "Arkiva",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

        Options.OutPath = path;
        Options.Format = (string)_format.SelectedItem!;
        Options.Level = Levels[_level.SelectedIndex].Level;
        Options.Method = (_method.SelectedItem as string) switch
        {
            "LZMA2" => CompressionMethod.Lzma2, "LZMA" => CompressionMethod.Lzma, "PPMd" => CompressionMethod.Ppmd,
            "BZip2" => CompressionMethod.BZip2, "Deflate" => CompressionMethod.Deflate, "Deflate64" => CompressionMethod.Deflate64,
            _ => CompressionMethod.Default,
        };
        Options.Threads = (int)_threads.Value;
        Options.VolumeSize = vol.Value;
        Options.Solid = _solid.Checked;
        Options.Password = _pass.Enabled && _pass.Text.Length > 0 ? _pass.Text : null;
        Options.EncryptNames = _encNames.Enabled && _encNames.Checked;
        Options.DeleteSources = _delete.Checked;

        var s = AppSettings.Current;
        s.Format = Options.Format; s.Level = Options.Level; s.Solid = Options.Solid; s.Save();
        DialogResult = DialogResult.OK;
    }

    /// <summary>Shows the dialog and creates the archive. Returns the archive path or null.</summary>
    public static string? Run(IWin32Window? owner, IReadOnlyList<string> sources)
    {
        using var d = new AddDialog(sources);
        if (d.ShowDialog(owner) != DialogResult.OK) return null;
        var o = d.Options;
        return ProgressForm.Run(owner, "Сжатие: " + Path.GetFileName(o.OutPath), sink => ArchiveEngine.Create(o, sources, sink)) ? o.OutPath : null;
    }
}

public sealed class ExtractDialog : Form
{
    readonly TextBox _dest = new() { Width = 400 };
    readonly ComboBox _overwrite = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    readonly TextBox _pass = new() { Width = 220, UseSystemPasswordChar = true };
    readonly CheckBox _open = new() { Text = "Открыть папку после извлечения", AutoSize = true };
    public string Destination => _dest.Text.Trim();
    public OverwriteMode Mode => (OverwriteMode)_overwrite.SelectedIndex;
    public string? Password => _pass.Text.Length > 0 ? _pass.Text : null;
    public bool OpenAfter => _open.Checked;

    public ExtractDialog(string suggestedDest, bool needsPassword)
    {
        Ui.Prepare(this, "Извлечь");
        var grid = Ui.Grid(3);
        var browse = new Button { Text = "…", Width = 34, Height = 26 };
        grid.Controls.Add(Ui.Label("Распаковать в:")); grid.Controls.Add(_dest); grid.Controls.Add(browse);
        _overwrite.Items.AddRange(new object[] { "Спрашивать", "Заменять без запроса", "Пропускать существующие", "Переименовывать новые" });
        _overwrite.SelectedIndex = 0;
        grid.Controls.Add(Ui.Label("Перезапись:")); grid.Controls.Add(_overwrite); grid.SetColumnSpan(_overwrite, 2);
        grid.Controls.Add(Ui.Label("Пароль:")); grid.Controls.Add(_pass); grid.SetColumnSpan(_pass, 2);
        _pass.PlaceholderText = needsPassword ? "архив зашифрован" : "если требуется";
        grid.Controls.Add(new Label()); grid.Controls.Add(_open); grid.SetColumnSpan(_open, 2);
        _open.Checked = AppSettings.Current.OpenFolderAfterExtract;
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Отмена", DialogResult = DialogResult.Cancel };
        Controls.Add(grid); Controls.Add(Ui.Buttons(cancel, ok));
        AcceptButton = ok; CancelButton = cancel;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        _dest.Text = suggestedDest;
        browse.Click += (_, _) =>
        {
            using var d = new FolderBrowserDialog { SelectedPath = Directory.Exists(_dest.Text) ? _dest.Text : Path.GetDirectoryName(_dest.Text) ?? "", ShowNewFolderButton = true };
            if (d.ShowDialog(this) == DialogResult.OK) _dest.Text = d.SelectedPath;
        };
        FormClosed += (_, _) => { if (DialogResult == DialogResult.OK) { AppSettings.Current.OpenFolderAfterExtract = _open.Checked; AppSettings.Current.Save(); } };
    }
}

public sealed class SettingsForm : Form
{
    readonly CheckedListBox _list = new() { Width = 360, Height = 300, CheckOnClick = true, MultiColumn = true, ColumnWidth = 170 };
    readonly CheckBox _menu = new() { Text = "Пункты Arkiva в контекстном меню Проводника", AutoSize = true };
    readonly CheckBox _sendTo = new() { Text = "Ярлык в меню «Отправить»", AutoSize = true };
    readonly CheckBox _default = new() { Text = "Сделать Arkiva программой по умолчанию для отмеченных типов (где возможно)", AutoSize = true, Checked = true };

    public SettingsForm()
    {
        Ui.Prepare(this, "Настройки интеграции");
        var (exts, menu, sendTo) = ShellIntegration.Current();
        var grid = Ui.Grid(1);
        grid.Controls.Add(new Label { Text = "Ассоциировать Arkiva с типами файлов:", AutoSize = true });
        foreach (var (ext, desc) in Formats.Associable)
            _list.Items.Add($"{ext}  — {desc}", exts.Contains(ext));
        _list.Width = 560;
        grid.Controls.Add(_list);
        var row = new FlowLayoutPanel { AutoSize = true };
        var all = new Button { Text = "Выбрать все", AutoSize = true };
        var none = new Button { Text = "Снять все", AutoSize = true };
        var winDefaults = new Button { Text = "Приложения по умолчанию Windows…", AutoSize = true };
        all.Click += (_, _) => { for (int i = 0; i < _list.Items.Count; i++) _list.SetItemChecked(i, true); };
        none.Click += (_, _) => { for (int i = 0; i < _list.Items.Count; i++) _list.SetItemChecked(i, false); };
        winDefaults.Click += (_, _) => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true }); } catch { } };
        row.Controls.AddRange(new Control[] { all, none, winDefaults });
        grid.Controls.Add(row);
        _menu.Checked = menu; _sendTo.Checked = sendTo;
        grid.Controls.Add(_menu); grid.Controls.Add(_sendTo); grid.Controls.Add(_default);
        grid.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = SystemColors.GrayText,
            Text = "Windows 10/11 не позволяет программам самим менять выбранную пользователем программу по умолчанию " +
                   "(например, для .zip или .3mf). Arkiva появится в «Открыть с помощью» и в «Приложениях по умолчанию» — выберите её там.\n" +
                   "В Windows 11 пункты Arkiva находятся в «Показать дополнительные параметры» (Shift+F10).",
        });
        var ok = new Button { Text = "Применить", DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Отмена", DialogResult = DialogResult.Cancel };
        Controls.Add(grid); Controls.Add(Ui.Buttons(cancel, ok));
        AcceptButton = ok; CancelButton = cancel;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        ok.Click += (_, _) =>
        {
            var selected = new List<string>();
            for (int i = 0; i < _list.Items.Count; i++)
                if (_list.GetItemChecked(i)) selected.Add(Formats.Associable[i].Ext);
            try
            {
                ShellIntegration.Register(selected, _menu.Checked, _sendTo.Checked, _default.Checked);
                MessageBox.Show(this, "Настройки интеграции применены.", "Arkiva", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex) { Ui.Error(this, ex.Message); }
        };
    }
}
