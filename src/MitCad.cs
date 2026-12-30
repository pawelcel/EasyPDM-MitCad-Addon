using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static EasyPDM.MitCad.Texts;

namespace EasyPDM.MitCad;

// The MitCad installation. MitCad has no plugins; it is driven from outside in two ways, both its
// own: mitcad-cli, which works on files without a window, and a local channel to the open window
// (Model Context Protocol, on by default, this user only), reached through mitcad-cli too.
sealed class MitCadProgram
{
    readonly string[] _cli, _app;
    MitCadProgram(string[] cli, string[] app) { _cli = cli; _app = app; }

    static UserException NotFound() => new(T("MitCad was not found on this computer. Start MitCad, or choose its program in the EasyPDM menu.",
        "Nie znaleziono MitCada na tym komputerze. Uruchom MitCada albo wskaż jego program w menu EasyPDM.",
        "MitCad wurde auf diesem Computer nicht gefunden. Starten Sie MitCad oder wählen Sie das Programm im EasyPDM-Menü."));

    public static MitCadProgram Find()
    {
        if (Environment.GetEnvironmentVariable("EASYPDM_MITCAD") is { Length: > 0 } forced) return At(forced) ?? throw NotFound();
        // The one that runs comes first: it is the version the design is open in.
        if (Running() is { } running && At(running) is { } found)
        {
            if (Config.Load().MitCad != running) Config.Change(c => c.MitCad = running);
            return found;
        }
        if (Config.Load().MitCad is { } known && At(known) is { } saved) return saved;
        return Usual().Select(At).FirstOrDefault(p => p is not null) ?? throw NotFound();
    }

    // A path to any of MitCad's programs: the AppImage, mitcad-cli or mitcad itself.
    public static MitCadProgram? At(string path)
    {
        if (!File.Exists(path)) return null;
        if (path.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase)) return new([path, "cli"], [path]);
        var exe = OperatingSystem.IsWindows() ? ".exe" : "";
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var cli = Path.Combine(dir, "mitcad-cli" + exe);
        return File.Exists(cli) ? new([cli], [Path.Combine(dir, "mitcad" + exe)]) : null;
    }

    static string? Running()
    {
        foreach (var p in Process.GetProcessesByName("mitcad"))
            using (p)
                try
                {
                    // An AppImage runs from a mount that goes with it; its runtime says where the
                    // file itself is.
                    if (OperatingSystem.IsLinux()
                        && File.ReadAllText($"/proc/{p.Id}/environ").Split('\0').FirstOrDefault(v => v.StartsWith("APPIMAGE=", StringComparison.Ordinal)) is { } v)
                        return v["APPIMAGE=".Length..];
                    if (p.MainModule?.FileName is { } file) return file;
                }
                catch { /* another user's process */ }
        return null;
    }

    static IEnumerable<string> Usual()
    {
        string Special(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var home = Special(Environment.SpecialFolder.UserProfile);
        var found = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            found.Add(Path.Combine(Special(Environment.SpecialFolder.ProgramFiles), "Mitcad", "bin", "mitcad-cli.exe"));
            found.Add(Path.Combine(Special(Environment.SpecialFolder.LocalApplicationData), "Programs", "Mitcad", "bin", "mitcad-cli.exe"));
        }
        else if (OperatingSystem.IsMacOS()) found.Add("/Applications/Mitcad.app/Contents/MacOS/mitcad-cli");
        else
            foreach (var dir in new[] { Path.Combine(home, ".local", "opt", "mitcad"), Path.Combine(home, "Applications"), Path.Combine(home, ".local", "bin"), "/opt/mitcad", "/opt", Path.Combine(home, "Downloads") })
                try { found.AddRange(Directory.EnumerateFiles(dir, "*.AppImage").Where(f => Path.GetFileName(f).StartsWith("mitcad", StringComparison.OrdinalIgnoreCase))); }
                catch { /* no such folder */ }
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            found.Add(Path.Combine(dir, OperatingSystem.IsWindows() ? "mitcad-cli.exe" : "mitcad-cli"));
        return found.Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc);
    }

    public ProcessStartInfo Cli(params string[] args)
    {
        var psi = new ProcessStartInfo(_cli[0]) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false), StandardInputEncoding = new UTF8Encoding(false) };
        foreach (var a in _cli.Skip(1).Concat(args)) psi.ArgumentList.Add(a);
        return psi;
    }

    public async Task<(bool Ok, string Out)> Run(params string[] args)
    {
        using var p = Process.Start(Cli(args)) ?? throw NotFound();
        p.StandardInput.Close();
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(20));
        try { await p.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) { p.Kill(entireProcessTree: true); throw new UserException($"mitcad-cli {args[0]}: no answer in 20 minutes"); }
        if (p.ExitCode != 0) Log.Write($"mitcad-cli {args[0]} failed ({p.ExitCode}): {(await stderr).Trim()}");
        return (p.ExitCode == 0, await stdout);
    }

    // A design as one whole file, wherever it was: its project's store is taken in.
    public async Task CopyWhole(string design, string target)
    {
        if (!Design.Load(design).NeedsProject) { File.Copy(design, target, overwrite: true); return; }
        if (!(await Run("convert", design, target, "--format", "v2", "--force")).Ok || !File.Exists(target))
            throw new UserException(T($"MitCad could not read {Path.GetFileName(design)}.", $"MitCad nie odczytał {Path.GetFileName(design)}.", $"MitCad konnte {Path.GetFileName(design)} nicht lesen."));
    }

    public async Task<bool> Export(string design, string target) => (await Run("export", design, target)).Ok && File.Exists(target);
    public async Task<bool> ExportDrawing(string design, string drawing, string pdf) => (await Run("export-drawing", design, pdf, "--drawing", drawing)).Ok && File.Exists(pdf);

    // Links are followed only inside a MitCad project (a folder with .mitcad/project.json); without
    // version history, which is EasyPDM's job here.
    public async Task MakeProject(string folder)
    {
        for (var d = new DirectoryInfo(folder); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, ".mitcad", "project.json"))) return;
        await Run("project", "init", folder, "--no-history");
    }

    public void Open(string design)
    {
        var psi = OperatingSystem.IsWindows() ? new ProcessStartInfo(_app[0]) : new ProcessStartInfo("sh");
        // Its output must not land in (or die with) this program's.
        if (!OperatingSystem.IsWindows()) foreach (var a in new[] { "-c", "exec \"$@\" >/dev/null 2>&1", "sh", _app[0] }) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add(design);
        Process.Start(psi)?.Dispose();
    }
}

// One conversation with MitCad over the Model Context Protocol: with the open window (`Window`) or
// with a windowless MitCad working in one folder (`Headless`).
sealed class MitCadSession : IAsyncDisposable
{
    readonly Process _process;
    int _id;

    MitCadSession(Process process)
    {
        _process = process;
        _ = process.StandardError.ReadToEndAsync();   // drained, or a talkative MitCad would stop on a full pipe
    }

    static async Task<MitCadSession> Start(ProcessStartInfo psi)
    {
        var s = new MitCadSession(Process.Start(psi) ?? throw new UserException("mitcad-cli did not start"));
        await s.Request("initialize", new JsonObject
        {
            ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "EasyPDM", ["version"] = typeof(MitCadSession).Assembly.GetName().Version?.ToString(3) },
        }, TimeSpan.FromSeconds(60));
        await s.Send(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" });
        return s;
    }

    // The window used last; null when no MitCad is open.
    public static async Task<MitCadSession?> Window(MitCadProgram mitcad)
    {
        var (ok, list) = await mitcad.Run("mcp", "--list-instances");
        return ok && (JsonNode.Parse(list)?["instances"]?.AsArray().Count ?? 0) > 0 ? await Start(mitcad.Cli("mcp", "--connect")) : null;
    }

    public static Task<MitCadSession> Headless(MitCadProgram mitcad, string folder) => Start(mitcad.Cli("mcp", "--workspace", folder));

    async Task Send(JsonObject message)
    {
        await _process.StandardInput.WriteAsync(message.ToJsonString() + "\n");
        await _process.StandardInput.FlushAsync();
    }

    async Task<JsonNode?> Request(string method, JsonObject parameters, TimeSpan limit)
    {
        var id = ++_id;
        await Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters });
        using var timeout = new CancellationTokenSource(limit);
        try
        {
            while (await _process.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
                if (JsonNode.Parse(line) is { } reply && reply["id"]?.ToString() == id.ToString())
                    return reply["error"] is { } error ? throw new MitCadRefusal(error["message"]?.ToString() ?? error.ToJsonString()) : reply["result"];
        }
        catch (OperationCanceledException) { throw new MitCadRefusal("no answer"); }
        throw new MitCadRefusal("the connection to MitCad ended");
    }

    public async Task<JsonNode> Tool(string name, JsonObject arguments)
    {
        var result = await Request("tools/call", new JsonObject { ["name"] = name, ["arguments"] = arguments }, TimeSpan.FromMinutes(10));
        var answer = result?["structuredContent"]
            ?? (result?["content"]?.AsArray().FirstOrDefault(c => c?["type"]?.ToString() == "text")?["text"]?.ToString() is { } t && t.TrimStart().StartsWith('{') ? JsonNode.Parse(t) : null)
            ?? new JsonObject();
        return answer["error"] is { } e ? throw new MitCadRefusal(e.ToString(), answer["retry_after_ms"]?.GetValue<int>()) : answer;
    }

    // A tool call that waits while MitCad computes.
    async Task<JsonNode> Patient(string name, Func<JsonObject> arguments)
    {
        for (var deadline = DateTime.UtcNow.AddMinutes(2); ;)
            try { return await Tool(name, arguments()); }
            catch (MitCadRefusal r) when (r.RetryAfter is { } ms && DateTime.UtcNow < deadline) { await Task.Delay(Math.Clamp(ms, 100, 5000)); }
    }

    public sealed record OpenDesign(string Handle, string Name, string? Path, bool Modified);

    public async Task<OpenDesign?> Active()
    {
        for (var tries = 0; ; tries++)
        {
            var all = (await Tool("document_list", []))["documents"]?.AsArray() ?? [];
            var d = all.FirstOrDefault(x => x?["active"]?.GetValue<bool>() == true) ?? all.FirstOrDefault();
            if (d is null) return null;
            if (d["editable"]?.GetValue<bool>() == true || tries >= 20)
                return d["editable"]?.GetValue<bool>() != true && d["blocked_reason"]?.ToString() is { Length: > 0 } why ? throw new MitCadRefusal(why)
                    : new(d["document"]!.ToString(), d["name"]?.ToString() ?? "", d["path"]?.ToString(), d["state"]?["modified"]?.GetValue<bool>() ?? false);
            await Task.Delay(500);   // just started, or computing
        }
    }

    public Task Save(OpenDesign d) => Patient("document_save", () => new JsonObject { ["document"] = d.Handle });

    public Task SetProperties(OpenDesign d, IEnumerable<(string Set, string Key, string Value)> values) =>
        Patient("model_command", () => new JsonObject
        {
            ["document"] = d.Handle, ["timeline"] = "none",
            ["command"] = new JsonArray([.. values.Select(v => (JsonNode)new JsonObject
                { ["cmd"] = "set_property", ["owner"] = "C0", ["set"] = v.Set, ["key"] = v.Key, ["value"] = v.Value, ["type"] = "text" })]),
        });

    // Headless: the picture of the item, the mass when every body has a material, and the material
    // when the bodies that have one all have the same. A design of several materials has no single
    // one to give the item; the log says so, as nothing else would explain the empty field.
    public async Task<(bool Picture, double? MassKg, string? Material)> PictureAndProperties(string fileName, string pngName)
    {
        var handle = (await Tool("document_open", new JsonObject { ["path"] = fileName }))["document"]!.ToString();
        var picture = false;
        double? mass = null;
        string? material = null;
        try
        {
            await Tool("model_render", new JsonObject { ["document"] = handle, ["path"] = pngName, ["view"] = "iso", ["size"] = new JsonArray(800, 600), ["overwrite"] = true,
                // Without MitCad's light gradient: the item looks the same on a light and a dark theme,
                // as the pictures from FreeCAD and SolidCraft do.
                ["background"] = "transparent" });
            picture = true;
        }
        catch (MitCadRefusal r) { Log.Write($"no preview: {r.Message}"); }
        try
        {
            var result = (await Tool("model_query", new JsonObject { ["document"] = handle, ["query"] = new JsonObject { ["query"] = "properties" } }))["result"];
            var total = result?["total"];
            // A body without a material has no mass in MitCad; part of a mass would be a wrong one.
            if ((total?["no_material"]?.GetValue<int>() ?? 0) == 0 && total?["mass"]?.GetValue<double>() is > 0 and var kg) mass = kg;
            var names = (result?["bodies"]?.AsArray() ?? []).Select(b => b?["material_name"]?.ToString().Trim() ?? "")
                .Where(m => m.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            if (names.Count > 1) Log.Write($"material not taken from the design: its bodies have several ({string.Join(", ", names)})");
            material = names is [var only] ? only : null;
        }
        catch (MitCadRefusal r) { Log.Write($"mass and material not read: {r.Message}"); }
        try { await Tool("document_close", new JsonObject { ["document"] = handle, ["discard"] = true }); } catch (MitCadRefusal) { }
        return (picture, mass, material);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            _process.StandardInput.Close();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _process.WaitForExitAsync(limit.Token);
        }
        catch { try { _process.Kill(entireProcessTree: true); } catch { } }
        _process.Dispose();
    }
}

// MitCad said no, in its own words (a sketch is open). The one refusal that needs the person at the
// window is written by MitCad for an AI assistant ("ask the user to ..."), so it is said anew.
sealed partial class MitCadRefusal(string message, int? retryAfter = null) : Exception(Plain(message))
{
    public int? RetryAfter => retryAfter;

    static string Plain(string message) => DialogOpen().Match(message) is { Success: true } m
        ? T($"the window \"{m.Groups[1].Value}\" waits for an answer there.", $"czeka tam na odpowiedź okno „{m.Groups[1].Value}”.", $"dort wartet das Fenster „{m.Groups[1].Value}“ auf eine Antwort.") : message;

    [GeneratedRegex("^The dialog \"(.+?)\" is open")]
    private static partial Regex DialogOpen();
}
