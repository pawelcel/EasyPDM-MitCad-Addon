using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static EasyPDM.MitCad.Texts;

namespace EasyPDM.MitCad;

// Questions a transfer may have for the person: windows from the tray, options on the command line.
interface IAsk
{
    // Why the released item changes; null or empty: the upload stops.
    Task<string?> RevisionComment(string record);
    // The design was uploaded as `record` under another file name: true for a new version of that
    // item, false for an item of its own, null to stop.
    Task<bool?> SameItem(string record, string oldFile, string newFile);
}

// Upload, Download and Report a problem, as EasyPDM's other CAD integrations do them
// (EasyPDM-SolidCraft-Addon is the model): the item is chosen in the browser, an assembly's linked
// designs go first and each is an item of its own, and everything lands under its EasyPDM name.
sealed class Transfer(IAsk ask, bool openBrowser = true)
{
    Api api = null!;
    MitCadProgram mitcad = null!;
    Progress progress = Progress.None;
    string work = "";

    // One per run of this program: an EasyPDM tab it opened takes the next request itself.
    readonly string _runId = Guid.NewGuid().ToString("N");
    bool _tabOpened, _meshRefused;

    // The candidate being sent, or null for an ordinary upload: its id, and what goes with its files.
    sealed class Sending(string id)
    {
        public string Id => id;
        public Dictionary<string, string> Values { get; } = new();
    }
    Sending? _candidate;
    string? _sentHash;      // of the design that went out last

    static UserException Stopped() => new(T("Stopped.", "Przerwano.", "Abgebrochen."));

    // Cancel in the browser's transfer panel: asked before every file, between the files of one
    // item and while the browser is waited for, as the FreeCAD add-on asks. What has gone stays.
    sealed class CancelledInBrowser() : UserException(T("Cancelled in the browser. What was already sent stays in EasyPDM.",
        "Przerwano w przeglądarce. To, co już wysłano, zostaje w EasyPDM.", "Im Browser abgebrochen. Was schon gesendet wurde, bleibt in EasyPDM."));

    async Task StopIfCancelled()
    {
        if (await progress.Cancelled()) throw new CancelledInBrowser();
    }

    // ---- upload

    public async Task<string> Upload(string? file = null, bool candidate = false, string? candidateComment = null)
    {
        api = Api.FromConfig();
        mitcad = MitCadProgram.Find();
        work = Folders.Work();
        // The tray keeps one Transfer for as long as it runs: what an earlier upload sent says nothing
        // about the files as they are now.
        _sent.Clear();
        _names.Clear();
        _copies.Clear();
        _currentHere.Clear();
        _meshRefused = false;
        _candidate = null;
        MitCadSession? window = null;
        try
        {
            MitCadSession.OpenDesign? open = null;
            if (file is null)
            {
                window = await MitCadSession.Window(mitcad) ?? throw new UserException(T("MitCad is not running. Open the design there first.",
                    "MitCad nie jest uruchomiony. Najpierw otwórz w nim projekt.", "MitCad läuft nicht. Öffnen Sie dort zuerst die Konstruktion."));
                open = await Window(() => window.Active()) ?? throw new UserException(T("No design is open in MitCad.", "W MitCadzie nie jest otwarty żaden projekt.", "In MitCad ist keine Konstruktion geöffnet."));
                file = open.Path ?? throw new UserException(T("The design has not been saved yet. Save it in MitCad, then upload.",
                    "Projekt nie był jeszcze zapisany. Zapisz go w MitCadzie i wyślij.", "Die Konstruktion wurde noch nicht gespeichert. Speichern Sie sie in MitCad und laden Sie sie dann hoch."));
                if (open.Modified) await Window(() => window.Save(open));
            }
            file = Path.GetFullPath(file);
            var design = Design.Load(file);

            var entries = new List<(string, string)>();
            var edges = new List<(string, string)>();
            if (candidate) entries.Add((design.Path, Path.GetFileNameWithoutExtension(design.Path)));
            else Scan(design, entries, edges, []);
            progress = new Progress(api);
            await progress.Start("upload", entries, edges);
            // A candidate replaces nothing, so it may come from an older file; the lead sees that it does.
            if (!candidate) await RefuseOutdated(entries.Select(e => e.Item1));
            return candidate ? await SendCandidate(design, candidateComment) : await UploadTop(design, window, open);
        }
        catch (Exception e) when (e is not CancelledInBrowser) { await progress.FailCurrent(); throw; }
        finally
        {
            await progress.Finish();
            if (window is not null) await window.DisposeAsync();
            try { Directory.Delete(work, recursive: true); } catch { /* a leftover in the temp folder */ }
        }
    }

    // MitCad's own refusals ("a sketch is open") reach the person as MitCad says them.
    static async Task<R> Window<R>(Func<Task<R>> call)
    {
        try { return await call(); }
        catch (MitCadRefusal r) { throw new UserException("MitCad: " + r.Message); }
    }
    static Task Window(Func<Task> call) => Window(async () => { await call(); return true; });

    // Somebody has uploaded a newer design since this computer last exchanged the file: sending it would
    // put the older work over the newer. An assembly sends its components too, so all of them are asked
    // about before anything goes. Only what the server recognises as an earlier version is refused; a
    // file it does not know (copied here from another computer) goes as before.
    async Task RefuseOutdated(IEnumerable<string> files)
    {
        var asked = new List<(string File, string ItemId, string Hash)>();
        foreach (var file in files)
            if ((Design.Load(file).Property("ItemId") ?? KnownFiles.Item(file)) is { } itemId && Guid.TryParse(itemId, out _))
                asked.AddRange(KnownFiles.Versions(file, itemId).Select(hash => (file, itemId, hash)));
        var old = new List<string>();
        foreach (var part in asked.Chunk(1000))
        {
            var (status, reply) = await api.PostRaw("/items/cad-versions", new { components = part.Select(a => new { itemId = a.ItemId, fileHash = a.Hash }) });
            if (status != HttpStatusCode.OK || reply is not JsonArray rows || rows.Count != part.Length) return;   // a server that cannot tell
            foreach (var file in part.Zip(rows).GroupBy(x => x.First.File))
            {
                if (file.Any(x => x.Second?["local"]?.ToString() == "current")) continue;
                if (file.FirstOrDefault(x => x.Second?["local"]?.ToString() == "older").Second is not { } row) continue;
                var current = row["current"];
                var when = DateTime.TryParse(current?["uploadedAt"]?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at)
                    ? at.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "?";
                old.Add($"{Path.GetFileName(file.Key)} ({current?["uploadedBy"] ?? "?"}, {when}, {T("revision", "rewizja", "Revision")} {current?["revisionLabel"] ?? "?"})");
            }
        }
        if (old.Count == 0) return;
        var list = string.Join(", ", old);
        throw new UserException(T($"Nothing was sent: EasyPDM has a newer version than this computer of {list}. Download it first; your changed file is kept beside it. With Candidate on, yours goes beside the newer one.",
            $"Nic nie wysłano: w EasyPDM jest nowsza wersja niż na tym komputerze: {list}. Najpierw ją pobierz, Twój zmieniony plik zostanie obok. Z włączoną opcją Kandydat Twoja wersja trafi obok nowszej.",
            $"Nichts gesendet: EasyPDM hat eine neuere Version als dieser Computer: {list}. Laden Sie sie zuerst herunter; Ihre geänderte Datei bleibt daneben erhalten. Mit eingeschaltetem Kandidat kommt Ihre Version neben die neuere."));
    }

    void Scan(Design design, List<(string, string)> entries, List<(string, string)> edges, HashSet<string> seen)
    {
        if (!seen.Add(design.Path)) return;
        entries.Add((design.Path, Path.GetFileNameWithoutExtension(design.Path)));
        foreach (var link in design.Links().Where(l => File.Exists(l.File)))
        {
            edges.Add((design.Path, link.File));
            Scan(Design.Load(link.File), entries, edges, seen);
        }
    }

    async Task<string> UploadTop(Design design, MitCadSession? window, MitCadSession.OpenDesign? open)
    {
        // Which item, before anything goes out: a question answered with "stop" leaves no trace.
        var itemId = design.Property("ItemId") ?? KnownFiles.Item(design.Path);
        JsonNode? item = null;
        string? comment = null;
        if (itemId is not null && (item = await Item(itemId)) is null) itemId = null;   // deleted, or another server: choose again
        var fileName = Path.GetFileName(design.Path);
        if (item is not null && design.Property("File") is { } uploadedAs && uploadedAs != fileName)
            switch (await ask.SameItem(Record(item), uploadedAs, fileName))
            {
                case null: throw Stopped();
                case false: itemId = null; item = null; break;
            }
        if (item is not null) comment = await CommentIfReleased(item);

        var (bom, missing) = await UploadLinked(design, [design.Path]);
        await StopIfCancelled();
        await progress.Mark(design.Path, "active");
        var exportStep = true;
        var onlyDrawing = bom.Count > 0 && design.OnlyDrawing() && await KnowsDrawings();
        // Sent before as the drawing of a part or an assembly: it goes there as one again.
        var asDrawing = onlyDrawing && itemId is not null && await HasOwnDrawing(itemId);
        if (itemId is null)
        {
            var name = design.Property("Name") is { } n && item is null && design.Property("File") == fileName ? n : Path.GetFileNameWithoutExtension(design.Path);
            // A drawing of one design is a drawing; of several, the file could as well be their assembly,
            // so the form offers both.
            var picked = await ChooseInBrowser(name, itemType: onlyDrawing ? bom.Count == 1 ? "drawing" : "assembly,drawing" : bom.Count > 0 ? "assembly" : "part",
                // The first design it draws: picked beforehand when the drawing is attached.
                suggested: onlyDrawing ? (await Item(bom.Keys.First()))?["itemNumber"]?.GetValue<int>() : null);
            itemId = picked["itemId"]!.ToString();
            exportStep = picked["exportStep"]?.GetValue<bool?>() ?? true;
            item = await Item(itemId) ?? throw new UserException(T("The chosen item is gone.", "Wybranego elementu już nie ma.", "Das gewählte Element gibt es nicht mehr."));
            asDrawing = onlyDrawing && bom.Count == 1;
            if (picked["existing"]?.GetValue<bool>() == true) comment = await CommentIfReleased(item);
        }
        if (comment is not null)
        {
            await api.Send(HttpMethod.Patch, $"/items/{itemId}/status", new { status = "w_pracy", comment });
            item = await Item(itemId) ?? item;
        }

        // A part has no components, so a file that shows others can only be its drawing.
        asDrawing |= IsDrawing(item!) || onlyDrawing && item!["itemType"]?.ToString() == "part";

        // The open design learns which item it is through MitCad itself, so its window and its file
        // stay one. If MitCad cannot take it now, the upload still goes: the number is kept here too.
        var note = "";
        if (window is not null && open is not null)
            try
            {
                await window.SetProperties(open, Identity(item!, itemId, fileName));
                await window.Save(open);
            }
            catch (MitCadRefusal r) { note = " " + T($"The item number was not written into the open design (MitCad: {r.Message}).", $"Numeru elementu nie zapisano w otwartym projekcie (MitCad: {r.Message}).", $"Die Elementnummer wurde nicht in die geöffnete Konstruktion geschrieben (MitCad: {r.Message})."); }

        var baseName = asDrawing ? await SendDrawing(design.Path, item!, itemId, bom.Keys) : await Send(design.Path, item!, itemId, exportStep, bom);
        KnownFiles.Remember(design.Path, itemId, _sentHash);
        await progress.Mark(design.Path, "done");
        if (missing.Count > 0) note += " " + T("Linked designs not found, left out: ", "Nie znaleziono i pominięto podlinkowane projekty: ", "Nicht gefundene verknüpfte Konstruktionen, ausgelassen: ") + string.Join(", ", missing) + ".";
        return T($"Uploaded as {baseName}.", $"Wysłano jako {baseName}.", $"Hochgeladen als {baseName}.") + (asDrawing ? "" : await StaleBom(itemId, bom)) + note;
    }

    // A candidate: this person's version of the design, beside the item's valid one until the project's
    // lead picks it. Nothing on the item changes, so it goes also while somebody else holds the item or
    // the item is released. Only the design itself goes: its components are items of their own, and
    // each can have candidates of its own.
    async Task<string> SendCandidate(Design design, string? comment)
    {
        var itemId = design.Property("ItemId") ?? KnownFiles.Item(design.Path);
        var item = itemId is null ? null : await Item(itemId);
        var fileName = Path.GetFileName(design.Path);
        if (item is not null && design.Property("File") is { } uploadedAs && uploadedAs != fileName)
            switch (await ask.SameItem(Record(item), uploadedAs, fileName))
            {
                case null: throw Stopped();
                case false: item = null; break;
            }
        if (item is null) throw NotInEasyPdm(fileName);

        var bom = new Dictionary<string, decimal>();
        foreach (var link in design.Links())
        {
            var linked = !File.Exists(link.File) ? null : Design.Load(link.File).Property("ItemId") ?? KnownFiles.Item(link.File);
            if (linked is null || await Item(linked) is not { } component) throw NotInEasyPdm(Path.GetFileName(link.File));
            _names[link.File] = CadName(component);
            bom[linked] = bom.GetValueOrDefault(linked) + link.Quantity;
        }

        await progress.Mark(design.Path, "active");
        var (status, started) = await api.PostRaw($"/items/{itemId}/candidates", new { });
        if (status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
            throw new UserException(T("This EasyPDM server does not know candidates yet.", "Ten serwer EasyPDM nie zna jeszcze kandydatów.", "Dieser EasyPDM-Server kennt noch keine Kandidaten."));
        // Anything else that is not a yes: asked again so that the server's own words reach the person.
        started = status == HttpStatusCode.Created ? started : await api.Send(HttpMethod.Post, $"/items/{itemId}/candidates", new { });
        _candidate = new Sending(started!["id"]!.ToString());
        var baseName = await Send(design.Path, item, itemId!, exportStep: true, bom);
        await StopIfCancelled();
        await api.Send(HttpMethod.Post, $"/candidates/{_candidate.Id}/submit", new
        {
            bom = design.Links().Any() ? bom.Select(b => new { itemId = b.Key, quantity = b.Value }) : null,
            mass = _candidate.Values.GetValueOrDefault("mass"),
            material = _candidate.Values.GetValueOrDefault("material"),
            comment,
            baseHash = KnownFiles.Sent(design.Path),
        });
        // The next candidate from this file is made from what has just gone.
        KnownFiles.Remember(design.Path, itemId!, _sentHash, candidate: true);
        await progress.Mark(design.Path, "done");
        return T($"Sent as a candidate for {baseName}.", $"Wysłano jako kandydata do {baseName}.", $"Als Kandidat für {baseName} gesendet.");
    }

    static UserException NotInEasyPdm(string file) => new(T(
        $"{file} is not in EasyPDM yet. A candidate needs an item that is there: upload it without Candidate first.",
        $"{file} nie ma jeszcze w EasyPDM. Kandydat potrzebuje istniejącego elementu: najpierw wyślij ten plik bez opcji Kandydat.",
        $"{file} ist noch nicht in EasyPDM. Ein Kandidat braucht ein vorhandenes Element: Laden Sie die Datei zuerst ohne Kandidat hoch."));

    // The linked designs, each its own item; how many of each, by item id.
    async Task<(Dictionary<string, decimal> Bom, List<string> Missing)> UploadLinked(Design design, HashSet<string> chain)
    {
        var bom = new Dictionary<string, decimal>();
        var missing = new List<string>();
        foreach (var link in design.Links())
        {
            if (!File.Exists(link.File)) { missing.Add(Path.GetFileName(link.File)); continue; }
            if (!chain.Add(link.File))
                throw new UserException(T($"{Path.GetFileName(link.File)} links back to itself through its components.", $"{Path.GetFileName(link.File)} przez swoje komponenty linkuje do samego siebie.", $"{Path.GetFileName(link.File)} verknüpft über seine Komponenten auf sich selbst."));
            if (!_sent.TryGetValue(link.File, out var itemId)) _sent[link.File] = itemId = await UploadComponent(link, chain, missing);
            chain.Remove(link.File);
            bom[itemId] = bom.GetValueOrDefault(itemId) + link.Quantity;
        }
        return (bom, missing);
    }

    readonly Dictionary<string, string> _sent = new(StringComparer.Ordinal);      // file -> item, in this upload
    readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);     // file -> its EasyPDM file name
    readonly Dictionary<string, string> _copies = new(StringComparer.Ordinal);    // EasyPDM file name -> the copy sent, in this upload

    async Task<string> UploadComponent(Design.Link link, HashSet<string> chain, List<string> missing)
    {
        var design = Design.Load(link.File);
        var (bom, notFound) = await UploadLinked(design, chain);
        missing.AddRange(notFound);
        await StopIfCancelled();
        await progress.Mark(link.File, "active");
        var itemId = design.Property("ItemId") ?? KnownFiles.Item(link.File);
        var item = itemId is null ? null : await Item(itemId);
        var exportStep = true;
        if (item is null)
        {
            var picked = await ChooseInBrowser(link.Name, component: true, itemType: bom.Count > 0 ? "assembly" : "part");
            itemId = picked["itemId"]!.ToString();
            exportStep = picked["exportStep"]?.GetValue<bool?>() ?? true;
            item = await Item(itemId) ?? throw new UserException(T("The chosen item is gone.", "Wybranego elementu już nie ma.", "Das gewählte Element gibt es nicht mehr."));
        }
        if (Locked(item))
        {
            // A released component is used as it is, as the other integrations leave it.
            _names[link.File] = CadName(item);
            if (design.Property("Revision") == item["revisionLabel"]?.ToString()) _currentHere.Add(itemId!);
            await progress.Mark(link.File, "skipped");
        }
        else
        {
            await Send(link.File, item, itemId!, exportStep, bom);
            KnownFiles.Remember(link.File, itemId!, _sentHash);
            _currentHere.Add(itemId!);
            await progress.Mark(link.File, "done");
        }
        return itemId!;
    }

    // ---- a drawing of its own

    // A design that only draws others is a drawing item, or the drawing of the part or assembly it was
    // attached to; EasyPDM knows such items since 27.1.2.
    async Task<bool> KnowsDrawings() => (await api.Get("/config"))?["drawingItems"]?.GetValue<bool>() == true;

    static bool IsDrawing(JsonNode item) => item["itemType"]?.ToString() == "drawing";

    // Beside a part or an assembly the drawing has a name of its own, so that it is not the model's.
    const string DrawingSuffix = " drawing";
    static string DrawingName(JsonNode item) => Sanitize(Record(item)) + (IsDrawing(item) ? "" : DrawingSuffix);
    static string DrawingCadName(JsonNode item) => DrawingName(item)
        + (item["revisionInFileName"]?.GetValue<bool>() ?? true ? "." + (item["revisionLabel"]?.ToString() ?? "A") : "") + ".mitcad";

    async Task<List<JsonNode?>> Drawings(string itemId) => ((await api.Get($"/items/{itemId}/attachments"))?.AsArray() ?? [])
        .Where(a => a?["role"]?.ToString() == "drawing" && (a["fileName"]?.ToString() ?? "").EndsWith(".mitcad", StringComparison.OrdinalIgnoreCase)).ToList();

    async Task<bool> HasOwnDrawing(string itemId) => (await Drawings(itemId)).Count > 0;

    async Task<string> SendDrawing(string file, JsonNode item, string itemId, IEnumerable<string> shown)
    {
        var baseName = $"{DrawingName(item)}.{item["revisionLabel"]?.ToString() ?? "A"}";
        var (whole, copy) = await Prepare(file, item, itemId, DrawingCadName(item));
        var to = $"/items/{itemId}/attachments";
        await api.Upload(to, whole, Path.GetFileName(whole), new Dictionary<string, string> { ["role"] = "drawing" });
        _sentHash = KnownFiles.Hash(whole);
        var pdf = Path.Combine(Path.GetDirectoryName(whole)!, baseName + ".pdf");
        if (await mitcad.ExportDrawing(whole, copy.FirstDrawing!, pdf))
            await api.Upload(to, pdf, Path.GetFileName(pdf), new Dictionary<string, string> { ["role"] = "pdf" });
        if (!IsDrawing(item)) return baseName;
        // What it shows is only added to: a link made in the browser stays. What was drawn in its current
        // revision is checked with it.
        var known = ((await api.Get($"/items/{itemId}/drawing-links"))?.AsArray() ?? []).ToDictionary(r => r!["id"]!.ToString());
        foreach (var id in shown.Distinct())
            if (!known.TryGetValue(id, out var row)) await api.Send(HttpMethod.Post, $"/items/{itemId}/shown-items", new { itemId = id });
            else if (row!["toCheck"]?.GetValue<bool>() == true && _currentHere.Contains(id))
                await api.Send(HttpMethod.Post, $"/items/{itemId}/shown-items/{id}/checked", new { revision = row["shownRevision"]!.GetValue<int>() });
        return baseName;
    }

    // Components whose file here is the item's current revision.
    readonly HashSet<string> _currentHere = new(StringComparer.Ordinal);

    // The copy of a design as it goes out: under its EasyPDM name, its links pointing at the components'
    // EasyPDM names, with the item written into it.
    async Task<(string Whole, Design Copy)> Prepare(string file, JsonNode item, string itemId, string cadName)
    {
        var folder = Directory.CreateDirectory(Path.Combine(work, Guid.NewGuid().ToString("N"))).FullName;
        var whole = Path.Combine(folder, cadName);
        await mitcad.CopyWhole(file, whole);

        // Links are resolved against the original's folder, then written into the copy.
        var linked = Design.Load(file).LinkedFiles();
        var copy = Design.Load(whole);
        copy.RelinkComponents(uid => linked.GetValueOrDefault(uid) is { } f ? _names.GetValueOrDefault(f) : null);
        copy.RenameCopies(p => _copies.GetValueOrDefault(Path.GetFileName(p)) is { } sent ? Design.Load(sent) : null);
        foreach (var (set, key, value) in Identity(item, itemId, cadName)) copy.SetProperty(key, value, set);
        copy.Save();
        _names[file] = cadName;
        _copies[cadName] = whole;
        return (whole, copy);
    }

    // One design to its item: the file itself with its links pointing at the components' EasyPDM
    // names, the STEP, the drawing's PDF, the picture, the 3D view, the mass and the BOM.
    async Task<string> Send(string file, JsonNode item, string itemId, bool exportStep, Dictionary<string, decimal> bom)
    {
        var baseName = BaseName(item);
        var cadName = CadName(item);
        var (whole, copy) = await Prepare(file, item, itemId, cadName);
        var folder = Path.GetDirectoryName(whole)!;
        var to = _candidate is null ? $"/items/{itemId}/attachments" : $"/candidates/{_candidate.Id}/files";
        static Dictionary<string, string> Role(string role) => new() { ["role"] = role };
        await api.Upload(to, whole, cadName, Role("cad"));
        _sentHash = KnownFiles.Hash(whole);
        await StopIfCancelled();

        if (exportStep && Path.Combine(folder, baseName + ".step") is var step && await mitcad.Export(whole, step))
            await api.Upload(to, step, Path.GetFileName(step), Role("step"));
        await StopIfCancelled();
        if (copy.FirstDrawing is { } drawing && Path.Combine(folder, baseName + ".pdf") is var pdf && await mitcad.ExportDrawing(whole, drawing, pdf))
            await api.Upload(to, pdf, Path.GetFileName(pdf), Role("pdf"));
        await Extras(folder, whole, baseName, item, itemId);
        // A candidate brings its BOM when it is submitted.
        if (_candidate is null)
            foreach (var (childId, quantity) in bom)
                await api.Send(HttpMethod.Post, $"/items/{itemId}/children", new { childId, quantity });
        return baseName;
    }

    // Picture, mass, material and 3D view: an upload without one of them is still an upload. The
    // material is the design's on every upload, like the mass and as in the other add-ons; only an
    // item in progress gets here, so a released one keeps the material it was released with. A
    // design without a material leaves the field as it is; an assembly has none in EasyPDM.
    async Task Extras(string folder, string whole, string baseName, JsonNode item, string itemId)
    {
        var to = _candidate is null ? $"/items/{itemId}/attachments" : $"/candidates/{_candidate.Id}/files";
        try
        {
            await using var headless = await MitCadSession.Headless(mitcad, folder);
            var png = baseName + ".png";
            var (picture, mass, material) = await headless.PictureAndProperties(Path.GetFileName(whole), png);
            if (picture) await api.Upload(to, Path.Combine(folder, png), png, new Dictionary<string, string> { ["role"] = "image" });
            var values = new Dictionary<string, string>();
            if (mass is { } kg) values["mass"] = MassText(kg);
            if (material is not null && item["itemType"]?.ToString() == "part") values["material"] = material;
            if (_candidate is not null) foreach (var (key, value) in values) _candidate.Values[key] = value;
            else if (values.Count > 0) await api.Send(HttpMethod.Patch, $"/items/{itemId}/properties", values);
        }
        catch (Exception e) when (e is MitCadRefusal or UserException or IOException) { Log.Write($"no preview, mass or material for {baseName}: {e.Message}"); }

        var glb = Path.Combine(folder, baseName + ".glb");
        if (_meshRefused || !await mitcad.Export(whole, glb)) return;
        try { await api.Upload(to, glb, Path.GetFileName(glb), new Dictionary<string, string> { ["role"] = "mesh" }); }
        catch (UserException e) { _meshRefused = true; Log.Write($"no 3D view: {e.Message} (EasyPDM 26.12.1 or later, .glb among its allowed file types)"); }
    }

    static IEnumerable<(string Set, string Key, string Value)> Identity(JsonNode item, string itemId, string file) =>
    [
        (Design.PropertySet, "ItemId", itemId), (Design.PropertySet, "Number", Record(item)), (Design.PropertySet, "Name", item["fileName"]?.ToString() ?? ""),
        (Design.PropertySet, "Revision", item["revisionLabel"]?.ToString() ?? "A"), (Design.PropertySet, "File", file),
    ];

    // Positions the item still has in EasyPDM and the design no longer does are reported, not
    // removed: that is decided in the browser.
    async Task<string> StaleBom(string itemId, Dictionary<string, decimal> bom)
    {
        if (bom.Count == 0) return "";
        var stale = ((await api.Get($"/items/{itemId}/children"))?.AsArray() ?? []).Select(c => c?["item"] ?? c)
            .Where(c => c?["id"]?.ToString() is { } id && !bom.ContainsKey(id)).Select(c => c!["recordName"]?.ToString() ?? c["fileName"]?.ToString()).ToList();
        return stale.Count == 0 ? "" : " " + T("In its EasyPDM BOM but not in the design: ", "W BOM w EasyPDM, ale nie w projekcie: ", "In der EasyPDM-Stückliste, aber nicht in der Konstruktion: ") + string.Join(", ", stale) + ".";
    }

    // ---- items

    // Null when this server has no such item.
    async Task<JsonNode?> Item(string id)
    {
        var (status, item) = await api.GetRaw($"/items/{Uri.EscapeDataString(id)}");
        if (status == HttpStatusCode.OK) return item;
        return status is HttpStatusCode.NotFound or HttpStatusCode.BadRequest ? null : await api.Get($"/items/{Uri.EscapeDataString(id)}");
    }

    static string Record(JsonNode item) => item["recordName"]?.ToString() ?? $"{item["itemNumberLabel"]}({item["fileName"]})";
    static string BaseName(JsonNode item) => $"{Sanitize(Record(item))}.{item["revisionLabel"]?.ToString() ?? "A"}";
    // The design's own file. Settings -> Numbering in EasyPDM can leave the revision out of it, so that
    // the links to it survive a new revision; the STEP, the PDF and the rest always carry it. An
    // EasyPDM before that setting does not send the field.
    static string CadName(JsonNode item) => (item["revisionInFileName"]?.GetValue<bool>() ?? true ? BaseName(item) : Sanitize(Record(item))) + ".mitcad";
    static bool Locked(JsonNode item) => item["isLocked"]?.GetValue<bool>() ?? false;

    async Task<string?> CommentIfReleased(JsonNode item)
    {
        if (!Locked(item)) return null;
        if (item["status"]?.ToString() is not ("wydany" or "anulowana"))
            throw new UserException(T($"{Record(item)} is in review and cannot take a new file now.", $"{Record(item)} jest w sprawdzaniu i nie może teraz przyjąć nowego pliku.", $"{Record(item)} ist in Prüfung und kann jetzt keine neue Datei annehmen."));
        return await ask.RevisionComment(Record(item)) is { } c && c.Trim().Length > 0 ? c.Trim() : throw Stopped();
    }

    static string Sanitize(string name) => Regex.Replace(name, @"[\\/:*?""<>|]+", "_").Trim() is { Length: > 0 } s ? s : "unnamed";

    // As the other integrations write it: kg with a dot, four decimals, three digits for tiny parts.
    static string MassText(double kg)
    {
        var text = kg.ToString("F4", CultureInfo.InvariantCulture).TrimEnd('0').TrimEnd('.');
        return text is "" or "0" ? decimal.Parse(kg.ToString("G3", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) : text;
    }

    // ---- report a problem

    public async Task<string> Report(string? file = null)
    {
        var (itemId, item) = await OpenItem(file);
        await OpenSignedIn($"/?item={Uri.EscapeDataString(itemId)}&report=1");
        return T($"{Record(item)} is open in the browser with the report form.", $"{Record(item)} jest otwarty w przeglądarce z formularzem zgłoszenia.", $"{Record(item)} ist im Browser mit dem Meldeformular geöffnet.");
    }

    // ---- lock

    // One command both ways, as in the FreeCAD and SolidWorks add-ons: it locks a free item for this
    // person and releases their own lock. Somebody else's lock is left alone, also for an administrator,
    // who can take it over in the browser.
    public async Task<string> Lock(string? file = null)
    {
        var (itemId, item) = await OpenItem(file);
        var name = Record(item);
        if (item["status"]?.ToString() is "wydany" or "anulowana")
            throw new UserException(T($"{name} is released or cancelled and cannot be locked.", $"{name} jest wydany albo anulowany i nie można go zablokować.", $"{name} ist freigegeben oder storniert und kann nicht gesperrt werden."));
        var locked = item["ownerLocked"]?.GetValue<bool>() ?? false;
        if (locked && item["ownerId"]?.ToString() != (await api.Get("/auth/me"))?["id"]?.ToString())
        {
            var who = item["ownerDisplayName"]?.ToString() ?? "?";
            throw new UserException(T($"{name} is locked by {who}.", $"{name}: blokadę ma {who}.", $"{name} ist gesperrt von {who}."));
        }
        await api.Send(HttpMethod.Post, $"/items/{itemId}/{(locked ? "release" : "lock")}", new { });
        return locked ? T($"Lock released: {name}.", $"Zwolniono blokadę: {name}.", $"Sperre aufgehoben: {name}.")
            : T($"Locked for you: {name}.", $"Zablokowano dla Ciebie: {name}.", $"Für Sie gesperrt: {name}.");
    }

    // The item of `file`, or of the design open in MitCad's window.
    async Task<(string Id, JsonNode Item)> OpenItem(string? file)
    {
        api = Api.FromConfig();
        if (file is null)
        {
            mitcad = MitCadProgram.Find();
            await using var window = await MitCadSession.Window(mitcad) ?? throw new UserException(T("MitCad is not running. Open the design there first.", "MitCad nie jest uruchomiony. Najpierw otwórz w nim projekt.", "MitCad läuft nicht. Öffnen Sie dort zuerst die Konstruktion."));
            file = (await Window(() => window.Active()))?.Path;
        }
        var itemId = file is null ? null : Design.Load(file).Property("ItemId") ?? KnownFiles.Item(file);
        if (itemId is null) throw new UserException(T("This design is not in EasyPDM yet. Upload it first.", "Tego projektu nie ma jeszcze w EasyPDM. Najpierw go wyślij.", "Diese Konstruktion ist noch nicht in EasyPDM. Laden Sie sie zuerst hoch."));
        var item = await Item(itemId) ?? throw new UserException(T($"This design's item is not on {api.Base[..^4]}: it was deleted, or uploaded to another server.", $"Elementu tego projektu nie ma na {api.Base[..^4]}: został usunięty albo wysłany na inny serwer.", $"Das Element dieser Konstruktion ist nicht auf {api.Base[..^4]}: Es wurde gelöscht oder auf einen anderen Server hochgeladen."));
        return (itemId, item);
    }

    // ---- download

    public async Task<string> Download(string? itemId = null, bool open = true)
    {
        api = Api.FromConfig();
        mitcad = MitCadProgram.Find();
        var folder = Folders.Download();   // before the browser: a folder that has gone is said first
        itemId ??= (await ChooseInBrowser("", mode: "download"))["itemId"]!.ToString();
        progress = new Progress(api);
        try
        {
            var entries = new List<(string, string)>();
            await ScanItems(itemId, entries, []);
            await progress.Start("download", entries);
            var got = new Dictionary<string, string>();
            var kept = new List<string>();
            var target = await DownloadItem(itemId, folder, got, kept)
                ?? throw new UserException(T("The item has no MitCad design.", "Element nie ma projektu MitCada.", "Das Element hat keine MitCad-Konstruktion."));
            await DownloadItem(itemId, folder, got, kept, drawing: true);
            if (got.Count > 1) await mitcad.MakeProject(folder);
            if (open) mitcad.Open(target);
            return T($"Downloaded {Path.GetFileName(target)} to {folder}.", $"Pobrano {Path.GetFileName(target)} do {folder}.", $"{Path.GetFileName(target)} wurde nach {folder} heruntergeladen.")
                + (kept.Count == 0 ? "" : " " + T("Your changed files were kept as: ", "Twoje zmienione pliki zachowano jako: ", "Ihre geänderten Dateien wurden behalten als: ") + string.Join(", ", kept) + ".");
        }
        catch (Exception e) when (e is not CancelledInBrowser) { await progress.FailCurrent(); throw; }
        finally { await progress.Finish(); }
    }

    async Task ScanItems(string itemId, List<(string, string)> entries, HashSet<string> seen)
    {
        if (!seen.Add(itemId)) return;
        entries.Add((itemId, await Item(itemId) is { } item ? Record(item) : itemId));
        foreach (var id in await Children(itemId)) await ScanItems(id, entries, seen);
    }

    // What the item's design links to: its BOM, or what a drawing shows.
    async Task<List<string>> Children(string itemId) => ((await api.Get($"/items/{itemId}/{(await Item(itemId) is { } i && IsDrawing(i) ? "drawing-links" : "children")}"))?.AsArray() ?? [])
        .Select(c => (c?["item"] ?? c)?["id"]?.ToString()).OfType<string>().ToList();

    // The item's current design into `folder`, its components beside it, its links pointing at them.
    // `drawing`: the drawing sent for a part or an assembly as a file of its own, which shows the item.
    async Task<string?> DownloadItem(string itemId, string folder, Dictionary<string, string> got, List<string> kept, bool drawing = false)
    {
        var gotKey = drawing ? itemId + DrawingSuffix : itemId;
        if (got.TryGetValue(gotKey, out var already)) return already;
        var item = await Item(itemId) ?? throw new UserException(T("The item is not on the server.", "Elementu nie ma na serwerze.", "Das Element ist nicht auf dem Server."));
        if (drawing && IsDrawing(item)) return null;  // its own file, fetched already
        var files = ((await api.Get($"/items/{itemId}/attachments"))?.AsArray() ?? [])
            .Where(a => (a?["fileName"]?.ToString() ?? "").EndsWith(".mitcad", StringComparison.OrdinalIgnoreCase)).ToList();
        // The item's CAD file; an ordinary attachment only when it has none (files from before roles).
        var designs = files.Where(a => a?["role"]?.ToString() == "cad").ToList();
        if (designs.Count == 0) designs = files.Where(a => a?["role"] is null).ToList();
        if (IsDrawing(item)) designs = await Drawings(itemId);
        if (drawing) designs = (await Drawings(itemId)).Where(a => a!["revisionNumber"]?.GetValue<int?>() == item["revisionNumber"]?.GetValue<int>()).ToList();
        if (drawing && designs.Count == 0) return null;
        if (designs.Count == 0) { await progress.Mark(itemId, "skipped"); return null; }
        await StopIfCancelled();
        await progress.Mark(itemId, "active");
        var revision = item["revisionNumber"]?.GetValue<int>();
        // Oldest first, so the last one is the current file, as the server sees it.
        var current = designs.LastOrDefault(a => a?["revisionNumber"]?.GetValue<int?>() == revision) ?? designs.Last();
        var name = Path.GetFileName(current!["fileName"]!.ToString().Replace('\\', '/'));
        var target = Path.Combine(folder, name);
        got[gotKey] = target;

        // Prepared beside the target and put in its place whole: nobody opens half a design.
        var fresh = target + ".download";
        string sent;
        try
        {
            await api.DownloadTo($"/attachments/{current["id"]}/file", fresh);
            sent = KnownFiles.Hash(fresh);
            var byRecord = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var childId in drawing ? [itemId] : await Children(itemId))
                if (await DownloadItem(childId, folder, got, kept) is { } file && await Item(childId) is { } child)
                    byRecord[Sanitize(Record(child)) + "."] = Path.GetFileName(file);
            var design = Design.Load(fresh);
            // A component may have a newer revision than the one the assembly was uploaded with.
            design.RelinkByName(n => byRecord.FirstOrDefault(kv => n.StartsWith(kv.Key, StringComparison.Ordinal)).Value);
            design.RenameCopies(p => Path.Combine(folder, Path.GetFileName(p)) is var f && File.Exists(f) ? Design.Load(f) : null);
            foreach (var (set, key, value) in Identity(item, itemId, name)) design.SetProperty(key, value, set);
            design.Save();
            if (File.Exists(target) && KnownFiles.ChangedSince(target))
            {
                var mine = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)} ({T("mine", "moja", "meine")} {DateTime.Now:yyyy-MM-dd HH.mm.ss}).mitcad");
                File.Move(target, mine);
                KnownFiles.Moved(target, mine);
                kept.Add(Path.GetFileName(mine));
            }
            File.Move(fresh, target, overwrite: true);
        }
        finally { File.Delete(fresh); }
        KnownFiles.Remember(target, itemId, sent);
        await progress.Mark(itemId, "done");
        return target;
    }

    // ---- the browser

    async Task OpenSignedIn(string page)
    {
        var login = await api.Send(HttpMethod.Post, "/auth/browser-bridge-ticket", new { });
        var url = $"{api.Base}/auth/browser-login?ticket={Uri.EscapeDataString(login!["ticket"]!.ToString())}&redirect={Uri.EscapeDataString(page)}";
        if (openBrowser) Browser.Open(url);
        else Console.WriteLine($"open in the browser: {url}");
    }

    // The form is offered to an EasyPDM tab this run already opened, otherwise a tab opens; then
    // wait until the person creates or picks the item there.
    async Task<JsonNode> ChooseInBrowser(string name, string mode = "create", bool component = false, string? itemType = null, int? suggested = null)
    {
        var ticket = Guid.NewGuid().ToString();
        var t = Uri.EscapeDataString(ticket);
        var taken = false;
        if (_tabOpened)
        {
            await api.Send(HttpMethod.Put, "/cad-requests", new { runId = _runId, ticket, mode, name, component, itemType, suggestedItemNumber = suggested });
            for (var i = 0; i < 15 && !taken; i++)
            {
                await Task.Delay(400);
                taken = (await api.GetRaw($"/cad-requests/taken?ticket={t}")).Item2?["taken"]?.GetValue<int>() == 1;
            }
            if (!taken) try { await api.Send(HttpMethod.Delete, $"/cad-requests?ticket={t}", null); } catch { }
            else if (openBrowser) Browser.Raise();
        }
        if (!taken)
        {
            await OpenSignedIn(mode == "download" ? $"/?ticket={t}&mode=download&itemType=drawing&runId={_runId}"
                : $"/?ticket={t}&name={Uri.EscapeDataString(name)}&runId={_runId}" + (component ? "&component=1" : "") + (itemType is null ? "" : $"&itemType={itemType}")
                + (suggested is null ? "" : $"&suggestedItemNumber={suggested}"));
            _tabOpened = true;
            // A browser already running takes the tab without raising its window, and the window is
            // found by the page's title, there only once the app has loaded: hence a few tries.
            if (openBrowser)
                _ = Task.Run(async () => { foreach (var wait in new[] { 1500, 2000, 3000, 4000 }) { await Task.Delay(wait); Browser.Raise(); } });
        }
        for (var deadline = DateTime.UtcNow.AddMinutes(10); DateTime.UtcNow < deadline; await Task.Delay(1000))
        {
            var (code, data) = await api.GetRaw($"/create-tickets/{ticket}");
            if (code == HttpStatusCode.OK && data?["itemId"] is not null) return data;
            await StopIfCancelled();
        }
        throw new UserException(T("Nobody chose the item in the browser within 10 minutes.", "Przez 10 minut nikt nie wybrał elementu w przeglądarce.", "Innerhalb von 10 Minuten hat niemand das Element im Browser gewählt."));
    }
}
