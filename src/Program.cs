using System.Diagnostics;
using Avalonia;
using static EasyPDM.MitCad.Texts;

namespace EasyPDM.MitCad;

// EasyPDM for MitCad. MitCad has no plugins, so EasyPDM's commands live in this program's icon in
// the system tray and work on the design open in MitCad. The same commands on the command line
// serve scripts, tests and desktops without a tray.
static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] is not "tray") return Command(args).GetAwaiter().GetResult();
        Log.ToFile();
        // One icon: a second start leaves the first alone.
        Directory.CreateDirectory(Config.Dir);
        FileStream only;
        try { only = new FileStream(Path.Combine(Config.Dir, "mitcad.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return 0; }
        using (only)
            return AppBuilder.Configure<Tray>().UsePlatformDetect().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
    }

    static async Task<int> Command(string[] args)
    {
        string? Value(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
        var file = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--") && a != Value("--comment") && a != Value("--item"));
        var browser = !args.Contains("--no-browser");
        var transfer = new Transfer(new CommandLineAnswers(Value("--comment"), args.Contains("--same-item"), args.Contains("--new-item")), browser);
        try
        {
            Console.WriteLine(args[0] switch
            {
                "upload" => await transfer.Upload(file, args.Contains("--candidate"), Value("--comment")),
                "download" => await transfer.Download(Value("--item"), open: !args.Contains("--no-open")),
                "report" => await transfer.Report(file),
                "lock" => await transfer.Lock(file),
                "login" => await Session.Login(file ?? Config.Load().Server ?? "", code => Console.WriteLine($"code: {code}"), browser),
                "logout" => await Session.Logout(),
                "folder" => file is null ? Folders.Download() : Folders.Choose(file),
                "autostart" => Autostart.Set(!args.Contains("--off")),
                _ => """
                    easypdm-mitcad                       the EasyPDM icon in the system tray
                    easypdm-mitcad upload [FILE]         the design open in MitCad (or FILE) to EasyPDM
                        --comment TEXT                     the new revision's comment, for a released item
                        --candidate                        beside the item's valid design, for the project's lead to pick
                        --same-item | --new-item           a design saved under another name: which item it is
                    easypdm-mitcad download [--item ID] [--no-open]
                    easypdm-mitcad report [FILE]         report a problem on the design's item
                    easypdm-mitcad lock [FILE]           lock the design's item for you, or release your lock
                    easypdm-mitcad login SERVER | logout | folder [DIR] | autostart [--off]
                        --no-browser                       print addresses instead of opening them
                    """,
            });
            return 0;
        }
        catch (Exception e) when (Explain(e) is { } message)
        {
            Console.Error.WriteLine(message);
            return 1;
        }
    }

    public static string? Explain(Exception e) => e switch
    {
        UserException => e.Message,
        MitCadRefusal => "MitCad: " + e.Message,
        HttpRequestException => T("Cannot reach the EasyPDM server: ", "Nie można połączyć się z serwerem EasyPDM: ", "Der EasyPDM-Server ist nicht erreichbar: ") + e.Message,
        _ => null,
    };
}

sealed class CommandLineAnswers(string? comment, bool same, bool separate) : IAsk
{
    public Task<string?> RevisionComment(string record) => comment is not null ? Task.FromResult<string?>(comment)
        : throw new UserException(T($"{record} is released: give --comment for a new revision.", $"{record} jest wydany: podaj --comment dla nowej rewizji.", $"{record} ist freigegeben: --comment für eine neue Revision angeben."));
    public Task<bool?> SameItem(string record, string oldFile, string newFile) => same || separate ? Task.FromResult<bool?>(same)
        : throw new UserException(T($"{newFile} was uploaded as {record} from {oldFile}: give --same-item or --new-item.", $"{newFile} wysłano już jako {record} z pliku {oldFile}: podaj --same-item albo --new-item.", $"{newFile} wurde als {record} aus {oldFile} hochgeladen: --same-item oder --new-item angeben."));
}

static class Log
{
    static TextWriter _to = Console.Error;

    public static string FilePath => Path.Combine(OperatingSystem.IsWindows()
        ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        : Environment.GetEnvironmentVariable("XDG_STATE_HOME") is { Length: > 0 } x ? x
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state"), "EasyPDM", "mitcad.log");

    // A fresh log each start, so it never grows without bound.
    public static void ToFile()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        _to = TextWriter.Synchronized(new StreamWriter(new FileStream(FilePath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true });
    }

    public static void Write(string line) => _to.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}");
}

// Starting with the computer: a desktop entry on Linux, the user's Run key on Windows.
static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "EasyPDM for MitCad";
    static string Entry => Path.Combine(Path.GetDirectoryName(Config.Dir)!, "autostart", "easypdm-mitcad.desktop");

    public static bool On
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return File.Exists(Entry);
            using var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            return run?.GetValue(RunName) is not null;
        }
    }

    public static string Set(bool on)
    {
        var exe = Environment.ProcessPath ?? throw new UserException("cannot tell where this program is");
        if (OperatingSystem.IsWindows())
        {
            using var run = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) run.SetValue(RunName, $"\"{exe}\""); else run.DeleteValue(RunName, false);
        }
        else if (on)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Entry)!);
            File.WriteAllText(Entry, $"[Desktop Entry]\nType=Application\nName=EasyPDM for MitCad\nExec=\"{exe}\"\nTerminal=false\n");
        }
        else File.Delete(Entry);
        return on ? T("Starts with the computer.", "Uruchamia się razem z komputerem.", "Startet mit dem Computer.") : T("No longer starts with the computer.", "Nie uruchamia się już z komputerem.", "Startet nicht mehr mit dem Computer.");
    }
}

static class Notice
{
    public static void Show(bool ok, string message)
    {
        Log.Write((ok ? "" : "not done: ") + message);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var script = "Add-Type -AssemblyName System.Windows.Forms; $n = New-Object System.Windows.Forms.NotifyIcon; $n.Icon = [System.Drawing.SystemIcons]::Information; $n.Visible = $true; "
                    + $"$n.ShowBalloonTip(8000, 'EasyPDM', '{message.Replace("'", "''").ReplaceLineEndings(" ")}', '{(ok ? "Info" : "Warning")}'); Start-Sleep -Seconds 9; $n.Dispose()";
                using var p = Process.Start(new ProcessStartInfo("powershell", "-NoProfile -WindowStyle Hidden -EncodedCommand " + Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script))) { CreateNoWindow = true });
                return;
            }
            var psi = new ProcessStartInfo("notify-send");
            foreach (var a in new[] { "--app-name=EasyPDM", ok ? "--urgency=normal" : "--urgency=critical", "--", "EasyPDM", message }) psi.ArgumentList.Add(a);
            using var n = Process.Start(psi);
        }
        catch { /* no notifier on this desktop: the log has it */ }
    }
}
