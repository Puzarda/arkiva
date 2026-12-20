using System.IO.Pipes;
using Arkiva.Engine;
using Arkiva.Shell;
using Arkiva.UI;

namespace Arkiva;

static class Program
{
    /*
     * Command line:
     *   Arkiva.exe [path]                      open archive or folder in the manager
     *   Arkiva.exe --open <archive>
     *   Arkiva.exe --extract-here <archive>... extract next to the archive
     *   Arkiva.exe --extract-smart <archive>.. extract into "<name>\"
     *   Arkiva.exe --extract-dialog <archive>. ask for destination
     *   Arkiva.exe --test <archive>...
     *   Arkiva.exe --add <files>...            "Add to archive" dialog
     *   Arkiva.exe --add-7z|--add-zip <files>  quick archive named after the selection
     *   Arkiva.exe --register [--default] | --unregister | --settings
     *
     * Explorer starts one process per selected file; the first process of a verb collects
     * the paths of the others over a named pipe so a multi-selection becomes one operation.
     */
    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
            MessageBox.Show("An error occurred:\n" + e.Exception.Message, "Arkiva", MessageBoxButtons.OK, MessageBoxIcon.Error);


        var verb = args.Length > 0 && args[0].StartsWith("--") ? args[0].ToLowerInvariant() : "";
        var files = (verb.Length > 0 ? args.Skip(1) : args).Where(a => !a.StartsWith("--")).ToList();

        try
        {
            switch (verb)
            {
                case "--register":
                {
                    var cur = ShellIntegration.Current();
                    ShellIntegration.Register(cur.Exts, cur.ContextMenu, cur.SendTo, args.Contains("--default"));
                    return 0;
                }
                case "--unregister":
                    ShellIntegration.UnregisterAll();
                    return 0;
                case "--settings":
                    Application.Run(new SettingsForm { StartPosition = FormStartPosition.CenterScreen, ShowInTaskbar = true });
                    return 0;
            }

            ArchiveEngine.Init();
            ArchiveEngine.CleanupTemp();

            if (verb is "--extract-here" or "--extract-smart" or "--extract-dialog" or "--test" or "--add" or "--add-7z" or "--add-zip")
            {
                files = Collect(verb, files);
                if (files.Count == 0) return 0; // handed over to the collecting instance
            }

            switch (verb)
            {
                case "--extract-here": MainForm.ExtractFiles(null, files, dialog: false); return 0;
                case "--extract-smart": MainForm.ExtractFiles(null, files, dialog: false, smart: true); return 0;
                case "--extract-dialog": MainForm.ExtractFiles(null, files, dialog: true); return 0;
                case "--test": MainForm.TestFiles(null, files); return 0;
                case "--add": AddDialog.Run(null, files); return 0;
                case "--add-7z":
                case "--add-zip":
                {
                    var fmt = verb == "--add-7z" ? "7z" : "zip";
                    var o = new CreateOptions { Format = fmt, Level = 5, OutPath = AddDialog.SuggestName(files, fmt) };
                    if (File.Exists(o.OutPath)) o.OutPath = ArchiveEngine.UniqueName(o.OutPath);
                    ProgressForm.Run(null, "Compressing: " + Path.GetFileName(o.OutPath), sink => ArchiveEngine.Create(o, files, sink), standalone: true);
                    return 0;
                }
            }

            var main = new MainForm();
            main.Shown += (_, _) => main.ShowStart(files.FirstOrDefault());
            Application.Run(main);
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Arkiva", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    /// <summary>
    /// Returns all paths for this verb (ours + those sent by sibling processes), or an empty list if
    /// another instance is collecting and our paths were handed to it.
    /// </summary>
    static List<string> Collect(string verb, List<string> mine)
    {
        var id = $"Arkiva.{verb.TrimStart('-')}.{Environment.UserName}.{System.Diagnostics.Process.GetCurrentProcess().SessionId}";
        using var mutex = new Mutex(true, "Local\\" + id, out bool first);
        if (!first)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", id, PipeDirection.Out);
                client.Connect(3000);
                using var w = new StreamWriter(client);
                foreach (var f in mine) w.WriteLine(f);
                w.Flush();
                return new List<string>();
            }
            catch { return mine; } // collector gone: handle ourselves
        }

        var all = new List<string>(mine);
        var lockObj = new object();
        var lastActivity = DateTime.UtcNow;
        var cts = new CancellationTokenSource();
        var server = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    using var pipe = new NamedPipeServerStream(id, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await pipe.WaitForConnectionAsync(cts.Token);
                    using var r = new StreamReader(pipe);
                    string? line;
                    while ((line = await r.ReadLineAsync()) != null)
                        if (line.Length > 0) lock (lockObj) { all.Add(line); lastActivity = DateTime.UtcNow; }
                }
                catch (OperationCanceledException) { break; }
                catch { }
            }
        });
        // Wait until no new paths arrive for a moment.
        while ((DateTime.UtcNow - lastActivity).TotalMilliseconds < 450) Thread.Sleep(50);
        cts.Cancel();
        try { server.Wait(500); } catch { }
        mutex.ReleaseMutex();
        lock (lockObj) return all.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
