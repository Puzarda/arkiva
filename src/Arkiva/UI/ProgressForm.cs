using System.Diagnostics;
using Arkiva.Engine;
using Arkiva.Shell;

namespace Arkiva.UI;

/// <summary>Modal progress window that runs work on a background thread and implements IProgressSink.</summary>
public sealed class ProgressForm : Form, IProgressSink
{
    readonly CancellationTokenSource _cts = new();
    readonly Label _stage = new() { AutoSize = false, Dock = DockStyle.Top, Height = 24, Font = new Font("Segoe UI Semibold", 10f) };
    readonly Label _item = new() { AutoSize = false, Dock = DockStyle.Top, Height = 22, AutoEllipsis = true, ForeColor = SystemColors.GrayText };
    readonly ProgressBar _bar = new() { Dock = DockStyle.Top, Height = 20, Maximum = 1000, Style = ProgressBarStyle.Continuous };
    readonly Label _stats = new() { AutoSize = false, Dock = DockStyle.Top, Height = 24 };
    readonly Button _cancel = new() { Text = "Отмена" };
    readonly Button _background = new() { Text = "В фоне" };
    readonly Stopwatch _sw = new();
    readonly Action<IProgressSink> _work;
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 200 };
    double _fraction;
    string? _currentItem;
    public Exception? Error { get; private set; }
    public bool Cancelled => _cts.IsCancellationRequested;

    ProgressForm(string title, Action<IProgressSink> work, bool standalone)
    {
        _work = work;
        Ui.Prepare(this, title);
        if (standalone) { ShowInTaskbar = true; StartPosition = FormStartPosition.CenterScreen; MinimizeBox = true; }
        ClientSize = new Size(520, 170);
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 14, 16, 0) };
        _stage.Text = title;
        body.Controls.Add(_stats);
        body.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 8 });
        body.Controls.Add(_bar);
        body.Controls.Add(_item);
        body.Controls.Add(_stage);
        Controls.Add(body);
        Controls.Add(Ui.Buttons(_cancel, _background));
        _cancel.Click += (_, _) => { _cts.Cancel(); _cancel.Enabled = false; _stage.Text = "Отмена…"; };
        _background.Click += (_, _) =>
        {
            try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            WindowState = FormWindowState.Minimized;
            _background.Enabled = false;
        };
        _background.Visible = standalone;
        _timer.Tick += (_, _) => Refresh_();
        FormClosing += (_, e) =>
        {
            if (_running) { e.Cancel = true; _cts.Cancel(); _cancel.Enabled = false; }
        };
    }

    bool _running;

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _running = true;
        _sw.Start();
        _timer.Start();
        try { await Task.Run(() => _work(this)); }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (_cts.IsCancellationRequested) { _ = ex; }
        catch (Exception ex) { Error = ex; }
        _running = false;
        _timer.Stop();
        Native.TaskbarProgress(Handle, -1);
        DialogResult = Error == null && !_cts.IsCancellationRequested ? DialogResult.OK : DialogResult.Cancel;
        Close();
    }

    void Refresh_()
    {
        var f = Math.Clamp(_fraction, 0, 1);
        _bar.Value = (int)(f * 1000);
        _item.Text = _currentItem ?? "";
        var el = _sw.Elapsed;
        var text = $"Прошло: {Fmt.Duration(el)}";
        if (f > 0.01 && el.TotalSeconds > 1)
            text += $"     Осталось: {Fmt.Duration(TimeSpan.FromSeconds(el.TotalSeconds / f * (1 - f)))}";
        text += $"     {f * 100:0}%";
        _stats.Text = text;
        Native.TaskbarProgress(Handle, f);
        if (WindowState == FormWindowState.Minimized) Text = $"{f * 100:0}% — Arkiva";
    }

    // ---- IProgressSink (called from worker thread)
    public CancellationToken Token => _cts.Token;
    public void Report(double fraction, string? currentItem = null) { _fraction = fraction; if (currentItem != null) _currentItem = currentItem; }
    public void SetStage(string text) => BeginInvoke(() => _stage.Text = text);

    public OverwriteAnswer AskOverwrite(string targetPath, ArchiveEntry incoming) =>
        (OverwriteAnswer)Invoke(() => OverwriteDialog.Ask(this, targetPath, incoming));

    public string? AskPassword(string archiveName, bool retry) =>
        (string?)Invoke(() => PasswordDialog.Ask(this, archiveName, retry));

    /// <summary>Runs the work with a progress window. Returns true on success; shows the error otherwise.</summary>
    public static bool Run(IWin32Window? owner, string title, Action<IProgressSink> work, bool standalone = false)
    {
        using var f = new ProgressForm(title, work, standalone || owner == null);
        f.ShowDialog(owner);
        if (f.Error != null)
        {
            Ui.Error(owner, Ui.Describe(f.Error));
            return false;
        }
        return !f.Cancelled;
    }
}

public static class PasswordDialog
{
    public static string? Ask(IWin32Window? owner, string archiveName, bool retry)
    {
        using var f = new Form();
        Ui.Prepare(f, "Введите пароль");
        if (owner == null) f.StartPosition = FormStartPosition.CenterScreen;
        var grid = Ui.Grid(1);
        var label = new Label { AutoSize = true, MaximumSize = new Size(380, 0), Text = (retry ? "Неверный пароль. " : "") + $"Архив «{archiveName}» защищён паролем:" };
        if (retry) label.ForeColor = Color.Firebrick;
        var box = new TextBox { Width = 380, UseSystemPasswordChar = true };
        var show = new CheckBox { Text = "Показать пароль", AutoSize = true };
        show.CheckedChanged += (_, _) => box.UseSystemPasswordChar = !show.Checked;
        grid.Controls.Add(label); grid.Controls.Add(box); grid.Controls.Add(show);
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Отмена", DialogResult = DialogResult.Cancel };
        f.Controls.Add(grid); f.Controls.Add(Ui.Buttons(cancel, ok));
        f.AcceptButton = ok; f.CancelButton = cancel;
        f.AutoSize = true; f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        return f.ShowDialog(owner) == DialogResult.OK ? box.Text : null;
    }
}

public static class OverwriteDialog
{
    public static OverwriteAnswer Ask(IWin32Window owner, string path, ArchiveEntry incoming)
    {
        using var f = new Form();
        Ui.Prepare(f, "Подтверждение замены файла");
        var existing = new FileInfo(path);
        var grid = Ui.Grid(1);
        grid.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(460, 0), Text = $"Файл уже существует:\n{path}" });
        grid.Controls.Add(new Label { AutoSize = true, Margin = new Padding(3, 10, 3, 3),
            Text = $"Существующий:  {Fmt.Size((ulong)existing.Length)},  {existing.LastWriteTime:g}\nИз архива:          {Fmt.Size(incoming.Size)},  {incoming.Modified:g}" });
        var result = OverwriteAnswer.Cancel;
        Button B(string t, OverwriteAnswer a) { var b = new Button { Text = t }; b.Click += (_, _) => { result = a; f.Close(); }; return b; }
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(10) };
        foreach (var b in new[] { B("Да", OverwriteAnswer.Yes), B("Да для всех", OverwriteAnswer.YesAll), B("Нет", OverwriteAnswer.No),
                     B("Нет для всех", OverwriteAnswer.NoAll), B("Переименовать", OverwriteAnswer.Rename), B("Отмена", OverwriteAnswer.Cancel) })
        { b.AutoSize = true; b.MinimumSize = new Size(70, 30); buttons.Controls.Add(b); }
        f.Controls.Add(grid); f.Controls.Add(buttons);
        f.AutoSize = true; f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        f.ShowDialog(owner);
        return result;
    }
}
