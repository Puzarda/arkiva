using Arkiva.Engine;
using Microsoft.Win32;

namespace Arkiva.Shell;

/// <summary>Per-user Windows integration: file associations, Explorer context menus, "Send to".</summary>
public static class ShellIntegration
{
    const string Classes = @"Software\Classes";
    const string AppKey = @"Software\Arkiva";
    const string MenuArchive = "Arkiva.Archive";
    const string MenuAdd = "Arkiva.Add";

    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Arkiva.exe");
    static string Q(string s) => "\"" + s + "\"";

    static string ProgId(string ext) => "Arkiva" + ext; // e.g. Arkiva.7z

    public static void Register(IEnumerable<string> extensions, bool contextMenu, bool sendTo, bool makeDefault)
    {
        var exts = extensions.Select(e => e.ToLowerInvariant()).Distinct().ToList();
        using var hkcu = Registry.CurrentUser;
        var exe = ExePath;

        // Remove stale state first so unchecked extensions are cleaned.
        UnregisterAssociations();

        // Capabilities -> app shows up in Windows "Default apps".
        using (var app = hkcu.CreateSubKey(AppKey))
        {
            app.SetValue("InstallPath", AppContext.BaseDirectory);
            app.SetValue("Associations", string.Join(";", exts));
            app.SetValue("ContextMenu", contextMenu ? 1 : 0);
            app.SetValue("SendTo", sendTo ? 1 : 0);
            using var cap = app.CreateSubKey("Capabilities");
            cap.SetValue("ApplicationName", "Arkiva");
            cap.SetValue("ApplicationDescription", "Fast archiver: 7z, ZIP, RAR, TAR, GZ, XZ, ISO, 3MF and more");
            cap.SetValue("ApplicationIcon", exe + ",0");
            using var fa = cap.CreateSubKey("FileAssociations");
            foreach (var e in exts) fa.SetValue(e, ProgId(e));
        }
        using (var ra = hkcu.CreateSubKey(@"Software\RegisteredApplications")) ra.SetValue("Arkiva", AppKey + @"\Capabilities");

        // Applications\Arkiva.exe (for "Open with")
        using (var a = hkcu.CreateSubKey($@"{Classes}\Applications\Arkiva.exe"))
        {
            a.SetValue("FriendlyAppName", "Arkiva");
            using (var c = a.CreateSubKey(@"shell\open\command")) c.SetValue("", $"{Q(exe)} {Q("%1")}");
            using var st = a.CreateSubKey("SupportedTypes");
            foreach (var e in exts) st.SetValue(e, "");
        }

        foreach (var e in exts)
        {
            var desc = Formats.Associable.FirstOrDefault(x => x.Ext == e).Description ?? "Archive";
            using (var p = hkcu.CreateSubKey($@"{Classes}\{ProgId(e)}"))
            {
                p.SetValue("", desc);
                p.SetValue("FriendlyTypeName", desc);
                using (var di = p.CreateSubKey("DefaultIcon")) di.SetValue("", exe + ",0");
                using (var op = p.CreateSubKey(@"shell\open")) op.SetValue("", "Open in Arkiva");
                using (var c = p.CreateSubKey(@"shell\open\command")) c.SetValue("", $"{Q(exe)} {Q("%1")}");
            }
            using (var ek = hkcu.CreateSubKey($@"{Classes}\{e}"))
            {
                using (var ow = ek.CreateSubKey("OpenWithProgids")) ow.SetValue(ProgId(e), Array.Empty<byte>(), RegistryValueKind.None);
                if (makeDefault && Formats.DefaultOn.Contains(e))
                {
                    var prev = ek.GetValue("") as string;
                    if (!string.IsNullOrEmpty(prev) && !prev.StartsWith("Arkiva", StringComparison.Ordinal))
                        using (var app = hkcu.CreateSubKey(AppKey + @"\PreviousDefaults")) app.SetValue(e, prev);
                    ek.SetValue("", ProgId(e));
                }
            }
        }

        if (contextMenu) RegisterContextMenu(exts, exe); else UnregisterContextMenu();
        if (sendTo) CreateSendTo(exe); else RemoveSendTo();

        Native.SHChangeNotify(Native.SHCNE_ASSOCCHANGED, 0, IntPtr.Zero, IntPtr.Zero);
    }

    static void RegisterContextMenu(IEnumerable<string> archiveExts, string exe)
    {
        using var hkcu = Registry.CurrentUser;
        // "Add" menu for any file and folder
        foreach (var target in new[] { "*", "Directory" })
        {
            using var root = hkcu.CreateSubKey($@"{Classes}\{target}\shell\{MenuAdd}");
            root.SetValue("MUIVerb", "Arkiva");
            root.SetValue("Icon", exe + ",0");
            root.SetValue("SubCommands", "");
            root.SetValue("MultiSelectModel", "Player");
            AddVerb(root, "01add", "Add to archive…", exe, "--add");
            AddVerb(root, "02add7z", "Add to \"name.7z\"", exe, "--add-7z");
            AddVerb(root, "03addzip", "Add to \"name.zip\"", exe, "--add-zip");
        }
        // Archive menu, only for archive types (SystemFileAssociations works regardless of default handler)
        var all = Formats.Associable.Select(a => a.Ext).Concat(Formats.ZipFamily).Concat(archiveExts).Distinct();
        foreach (var e in all)
        {
            using var root = hkcu.CreateSubKey($@"{Classes}\SystemFileAssociations\{e}\shell\{MenuArchive}");
            root.SetValue("MUIVerb", "Arkiva — extract");
            root.SetValue("Icon", exe + ",0");
            root.SetValue("SubCommands", "");
            root.SetValue("MultiSelectModel", "Player");
            AddVerb(root, "01open", "Open archive", exe, "--open");
            AddVerb(root, "02here", "Extract here", exe, "--extract-here");
            AddVerb(root, "03smart", "Extract to \"name\\\"", exe, "--extract-smart");
            AddVerb(root, "04dialog", "Extract…", exe, "--extract-dialog");
            AddVerb(root, "05test", "Test archive", exe, "--test");
        }
    }

    static void AddVerb(RegistryKey root, string id, string text, string exe, string verb)
    {
        using var k = root.CreateSubKey($@"shell\{id}");
        k.SetValue("MUIVerb", text);
        k.SetValue("MultiSelectModel", "Player");
        using var c = k.CreateSubKey("command");
        c.SetValue("", $"{Q(exe)} {verb} {Q("%1")}");
    }

    static void UnregisterContextMenu()
    {
        using var hkcu = Registry.CurrentUser;
        foreach (var target in new[] { "*", "Directory" })
            hkcu.DeleteSubKeyTree($@"{Classes}\{target}\shell\{MenuAdd}", false);
        using var sfa = hkcu.OpenSubKey($@"{Classes}\SystemFileAssociations", true);
        if (sfa == null) return;
        foreach (var name in sfa.GetSubKeyNames())
        {
            sfa.DeleteSubKeyTree($@"{name}\shell\{MenuArchive}", false);
            DeleteIfEmpty(sfa, $@"{name}\shell");
            DeleteIfEmpty(sfa, name);
        }
    }

    static void UnregisterAssociations()
    {
        using var hkcu = Registry.CurrentUser;
        using var classes = hkcu.OpenSubKey(Classes, true);
        if (classes == null) return;
        using var prevKey = hkcu.OpenSubKey(AppKey + @"\PreviousDefaults");
        foreach (var name in classes.GetSubKeyNames())
        {
            if (name.StartsWith("Arkiva.", StringComparison.Ordinal))
            {
                var ext = name["Arkiva".Length..];
                classes.DeleteSubKeyTree(name, false);
                using var ek = classes.OpenSubKey(ext, true);
                if (ek == null) continue;
                using (var ow = ek.OpenSubKey("OpenWithProgids", true)) ow?.DeleteValue(name, false);
                if (ek.GetValue("") as string == name)
                {
                    var prev = prevKey?.GetValue(ext) as string;
                    if (prev != null) ek.SetValue("", prev); else ek.DeleteValue("", false);
                }
                DeleteIfEmpty(ek, "OpenWithProgids");
                ek.Close();
                DeleteIfEmpty(classes, ext);
            }
        }
        classes.DeleteSubKeyTree(@"Applications\Arkiva.exe", false);
    }

    /// <summary>Removes a key we may have created, but only when nothing else lives in it.</summary>
    static void DeleteIfEmpty(RegistryKey parent, string sub)
    {
        try
        {
            using (var k = parent.OpenSubKey(sub))
                if (k == null || k.SubKeyCount > 0 || k.ValueCount > 0) return;
            parent.DeleteSubKey(sub, false);
        }
        catch { }
    }

    public static void UnregisterAll()
    {
        UnregisterContextMenu();
        UnregisterAssociations();
        RemoveSendTo();
        using var hkcu = Registry.CurrentUser;
        using (var ra = hkcu.OpenSubKey(@"Software\RegisteredApplications", true)) ra?.DeleteValue("Arkiva", false);
        hkcu.DeleteSubKeyTree(AppKey, false);
        Native.SHChangeNotify(Native.SHCNE_ASSOCCHANGED, 0, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>Current settings as stored in the registry (or defaults on first run).</summary>
    public static (HashSet<string> Exts, bool ContextMenu, bool SendTo) Current()
    {
        using var k = Registry.CurrentUser.OpenSubKey(AppKey);
        var a = k?.GetValue("Associations") as string;
        var exts = a == null
            ? new HashSet<string>(Formats.DefaultOn.Concat(new[] { ".zip", ".3mf", ".iso", ".cab", ".jar", ".cbz", ".apk" }), StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(a.Split(';', StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
        return (exts, (k?.GetValue("ContextMenu") as int? ?? 1) == 1, (k?.GetValue("SendTo") as int? ?? 1) == 1);
    }

    static string SendToPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), "Arkiva (add to archive).lnk");

    static void CreateSendTo(string exe)
    {
        try
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return;
            dynamic sh = Activator.CreateInstance(t)!;
            try { File.Delete(LegacySendToPath); } catch { }
            dynamic lnk = sh.CreateShortcut(SendToPath);
            lnk.TargetPath = exe;
            lnk.Arguments = "--add";
            lnk.IconLocation = exe + ",0";
            lnk.Description = "Add the selected files to an archive";
            lnk.Save();
        }
        catch { }
    }

    // Shortcut name used by Arkiva 1.0.0 (Russian UI); removed so upgrades do not leave a duplicate.
    static string LegacySendToPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), "Arkiva (\u0434\u043e\u0431\u0430\u0432\u0438\u0442\u044c \u0432 \u0430\u0440\u0445\u0438\u0432).lnk");

    static void RemoveSendTo()
    {
        try { File.Delete(SendToPath); } catch { }
        try { File.Delete(LegacySendToPath); } catch { }
    }
}
