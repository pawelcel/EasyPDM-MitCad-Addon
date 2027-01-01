using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using static EasyPDM.MitCad.Texts;

namespace EasyPDM.MitCad;

// Server address and token in the user's own config folder. The token is a macro token of its own:
// listed and revocable in Settings > Users like any CAD program's, and never the password.
sealed class Config
{
    public string? Server { get; set; }
    public string? Token { get; set; }
    public string? DisplayName { get; set; }
    // Where Download saves designs; null means Documents/EasyPDM/MitCad.
    public string? Folder { get; set; }
    // Upload sends a candidate beside the item's valid design instead of replacing it (the menu's switch).
    public bool Candidate { get; set; }
    // The MitCad program, when it was found running or chosen by hand (an AppImage can be anywhere).
    public string? MitCad { get; set; }

    public static string Dir => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EasyPDM")
        : Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x
            ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"), "EasyPDM");
    static string FilePath => Path.Combine(Dir, "mitcad.json");

    public static Config Load() =>
        File.Exists(FilePath) ? JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath)) ?? new() : new();

    public static void Change(Action<Config> change)
    {
        var c = Load();
        change(c);
        Store.Write(FilePath, JsonSerializer.Serialize(c, Store.Indented));
    }
}

static class Store
{
    public static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    // Whole or not at all, and readable by this user only: the config holds the token.
    public static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".part";
        File.WriteAllText(temp, text);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(temp, path, overwrite: true);
    }
}

// What this computer knows about design files: the item a component was uploaded as (its own file
// may be open in MitCad, so the number is not written into it behind MitCad's back) and the
// content a file had when it last went to or came from EasyPDM, which tells a downloaded file that
// has been worked on since from one that may be replaced.
static class KnownFiles
{
    // Sent: the SHA-256 of the design as EasyPDM has it, which differs from the file here (its links and
    // item number are written for each side). It tells EasyPDM what a candidate was made from.
    // Base: the same of the item's own design, when what went last was a candidate: until somebody picks
    // it, the item's design is still the one the candidate was made from.
    sealed record Entry(string? ItemId, string? Hash, string? Sent = null, string? Base = null);
    static string FilePath => Path.Combine(Config.Dir, "mitcad-files.json");

    static Dictionary<string, Entry> Load()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); }
    }

    public static string? Item(string file) => Load().GetValueOrDefault(Path.GetFullPath(file))?.ItemId;

    public static string? Sent(string file) => Load().GetValueOrDefault(Path.GetFullPath(file))?.Sent;

    // Every version of the item's design this file is known to hold the work of.
    public static IEnumerable<string> Versions(string file, string itemId) =>
        Load().GetValueOrDefault(Path.GetFullPath(file)) is { } e && e.ItemId == itemId ? new[] { e.Sent, e.Base }.OfType<string>().Distinct() : [];

    public static void Remember(string file, string itemId, string? sent, bool candidate = false)
    {
        var all = Load();
        var before = all.GetValueOrDefault(Path.GetFullPath(file));
        var from = candidate && before?.ItemId == itemId ? before.Base ?? before.Sent : null;
        // A candidate is not in the item yet: the file still counts as changed, so that a download keeps it beside.
        all[Path.GetFullPath(file)] = new Entry(itemId, candidate ? before?.Hash : Hash(file), sent, from);
        Store.Write(FilePath, JsonSerializer.Serialize(all, Store.Indented));
    }

    // A file kept under another name is still made from the version it was made from.
    public static void Moved(string from, string to)
    {
        var all = Load();
        if (!all.Remove(Path.GetFullPath(from), out var entry)) return;
        all[Path.GetFullPath(to)] = entry;
        Store.Write(FilePath, JsonSerializer.Serialize(all, Store.Indented));
    }

    public static bool ChangedSince(string file) =>
        Load().GetValueOrDefault(Path.GetFullPath(file))?.Hash is not { } known || known != Hash(file);

    public static string Hash(string file)
    {
        using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(SHA256.HashData(f));
    }
}

static class Folders
{
    static string Documents()
    {
        if (!OperatingSystem.IsWindows())
            try
            {
                using var p = Process.Start(new ProcessStartInfo("xdg-user-dir", "DOCUMENTS") { RedirectStandardOutput = true });
                var line = p?.StandardOutput.ReadToEnd().Trim();
                if (!string.IsNullOrEmpty(line) && Directory.Exists(line)) return line;
            }
            catch { /* no xdg-user-dir: the default below */ }
        return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }

    public static string Download()
    {
        if (Config.Load().Folder is not { Length: > 0 } chosen)
        {
            var standard = Path.Combine(Documents(), "EasyPDM", "MitCad");
            Directory.CreateDirectory(standard);
            return standard;
        }
        // Not made again when it has gone: a removed or unmounted drive would come back as an empty
        // folder in its place and the designs would land somewhere unexpected.
        if (!Directory.Exists(chosen))
            throw new UserException(T($"The download folder {chosen} no longer exists. Choose another with Folder.",
                $"Folder pobierania {chosen} już nie istnieje. Wybierz inny poleceniem Folder.",
                $"Der Download-Ordner {chosen} existiert nicht mehr. Wählen Sie mit Ordner einen anderen."));
        return chosen;
    }

    public static string Choose(string folder)
    {
        folder = folder.Trim();
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
            throw new UserException(T($"{folder} is not an existing folder.", $"{folder} nie jest istniejącym folderem.", $"{folder} ist kein vorhandener Ordner."));
        folder = Path.GetFullPath(folder);
        Config.Change(c => c.Folder = folder);
        return T($"Downloads go to {folder}", $"Pobrane pliki trafią do {folder}", $"Downloads werden in {folder} gespeichert");
    }

    public static string Work()
    {
        var dir = Path.Combine(Path.GetTempPath(), "easypdm-mitcad-" + Guid.NewGuid().ToString("N"));
        // Designs of the company on a shared computer: nobody else's to read.
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(dir);
        else Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return dir;
    }
}
