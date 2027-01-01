using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EasyPDM.MitCad;

// A .mitcad file read and changed as the JSON it is (format in MitCad's docs/architecture.md,
// "Design file"). Only copies on their way to or from the server are changed here; the person's
// own file is changed by MitCad alone.
sealed class Design
{
    public const string PropertySet = "EasyPDM";
    const string Root = "C0";
    readonly JsonObject _json;

    public string Path { get; }

    Design(string path, JsonObject json) { Path = path; _json = json; }

    public static Design Load(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (JsonNode.Parse(f) is JsonObject json && json["format"]?.ToString() == "mitcad") return new(path, json);
        }
        catch (JsonException) { }
        throw new UserException(Texts.T($"{System.IO.Path.GetFileName(path)} is not a MitCad design.",
            $"{System.IO.Path.GetFileName(path)} nie jest projektem MitCada.", $"{System.IO.Path.GetFileName(path)} ist keine MitCad-Konstruktion."));
    }

    public void Save(string? path = null) =>
        // Numbers are written as they were read; names keep their letters instead of \u escapes.
        File.WriteAllText(path ?? Path, _json.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));

    // In a MitCad project the geometry of imported and linked bodies is kept in the project's
    // .mitcad/brep store (format 3), so the file alone is not the whole design.
    public bool NeedsProject => _json["version"]?.GetValue<int>() >= 3;

    // ---- linked designs

    public sealed record Link(string File, string Name, decimal Quantity);

    static string? LinkPath(JsonNode? component) =>
        component?["link"] is JsonObject link && component["library"] is null && link["library"] is null
        && link["path"] is JsonValue v && v.TryGetValue<string>(out var p)
        && p.EndsWith(".mitcad", StringComparison.OrdinalIgnoreCase) ? p : null;

    IEnumerable<JsonObject> Components => (_json["components"]?.AsArray() ?? []).OfType<JsonObject>();

    string Resolve(string path) =>
        System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!, path));

    // The files this design is put together from, each with how many times it is placed. Counted
    // from the root down, so a component placed twice that holds three of a part counts six; a
    // linked component is not looked into -- what is in it belongs to its own file.
    public List<Link> Links()
    {
        var components = Components.Where(c => c["uid"] is not null).ToDictionary(c => c["uid"]!.ToString());
        var children = (_json["occurrences"]?.AsArray() ?? []).OfType<JsonObject>()
            .ToLookup(o => o["parent"]?.ToString() ?? Root, o => o["component"]?.ToString() ?? "");
        var found = new Dictionary<string, Link>(StringComparer.Ordinal);
        void Walk(string uid, decimal times, int depth)
        {
            if (depth > 100) return;   // a damaged file that holds itself
            foreach (var placed in children[uid].GroupBy(c => c))
            {
                var count = times * placed.Count();
                if (components.TryGetValue(placed.Key, out var c) && LinkPath(c) is { } path)
                {
                    var file = Resolve(path);
                    found[file] = found.TryGetValue(file, out var had) ? had with { Quantity = had.Quantity + count }
                        : new Link(file, System.IO.Path.GetFileNameWithoutExtension(file), count);
                }
                else Walk(placed.Key, count, depth + 1);
            }
        }
        Walk(Root, 1, 0);
        return [.. found.Values];
    }

    // Points links at other files: `target` gets the linked file and answers its new name in this
    // design's own folder, or null to leave it.
    public bool Relink(Func<string, string?> target) => Retarget((_, path) => target(Resolve(path)));

    // Which file each linked component is, by the component's own id. A copy of this design
    // written elsewhere is relinked by these ids: two files in different folders may share a name,
    // so the name in the copy's link does not say which of them is meant.
    public Dictionary<string, string> LinkedFiles()
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var c in Components)
            if (c["uid"]?.ToString() is { } uid && LinkPath(c) is { } path) files[uid] = Resolve(path);
        return files;
    }

    public bool RelinkComponents(Func<string, string?> target) =>
        Retarget((c, _) => c["uid"]?.ToString() is { } uid ? target(uid) : null);

    // The new path of each link, and the components named after the file they came from renamed
    // after the new one: MitCad names a placed design after its file ("pin", a second one
    // "pin (1)") and keeps that name when the link changes, so the tree went on saying "pin" for
    // 26(pin).A.mitcad. A name the person gave stays.
    bool Retarget(Func<JsonObject, string, string?> target)
    {
        var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
        var own = new Dictionary<JsonObject, KeyValuePair<string, string>>(ReferenceEqualityComparer.Instance);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in Components)
            if (LinkPath(c) is { } path && target(c, path) is { } name && name != path)
            {
                c["link"]!["path"] = name;
                own[c] = new(Stem(path), Stem(name));
                if (renamed.TryGetValue(Stem(path), out var other) && other != Stem(name)) ambiguous.Add(Stem(path));
                renamed[Stem(path)] = Stem(name);
            }
        if (own.Count == 0) return false;
        // Two different files of one name: only the linked component itself says which it is.
        foreach (var stem in ambiguous) renamed.Remove(stem);
        static string? Apply(string? name, IEnumerable<KeyValuePair<string, string>> names) =>
            name is null ? null : names.OrderByDescending(r => r.Key.Length)
                .Where(r => name == r.Key || name.StartsWith(r.Key + " (", StringComparison.Ordinal))
                .Select(r => r.Value + name[r.Key.Length..]).FirstOrDefault();
        string? Renamed(string? name) => Apply(name, renamed);
        foreach (var c in Components)
        {
            if ((own.TryGetValue(c, out var mine) ? Apply(c["name"]?.ToString(), [mine]) : Renamed(c["name"]?.ToString())) is { } n) c["name"] = n;
            // A linked assembly's copy of its own tree names the components as its file does,
            // which is renamed the same way on its own way to or from the server.
            foreach (var t in (c["link"]?["tree"]?["components"]?.AsArray() ?? []).OfType<JsonObject>())
                if (Renamed(t["name"]?.ToString()) is { } m) t["name"] = m;
        }
        return true;
    }

    // A linked assembly is placed with a copy of its own tree, whose components carry the names
    // its file gives them. Those names follow the linked file as it now is (`linked` gets a link
    // path and answers that design, or null), so a part two levels down is named as it is in
    // EasyPDM too; MitCad's " (1)" for a second copy stays.
    public void RenameCopies(Func<string, Design?> linked)
    {
        var byUid = Components.Where(c => c["uid"] is not null).ToDictionary(c => c["uid"]!.ToString());
        foreach (var c in Components)
        {
            if (LinkPath(c) is not { } path || c["link"]?["tree"]?["components"] is not JsonArray tree || linked(path) is not { } d) continue;
            var names = d.Components.Where(x => x["uid"] is not null).ToDictionary(x => x["uid"]!.ToString(), x => x["name"]?.ToString());
            foreach (var t in tree.OfType<JsonObject>())
            {
                if (t["name"]?.ToString() is not { } was || names.GetValueOrDefault(t["source"]?.ToString() ?? "") is not { } now || now == was) continue;
                t["name"] = now;
                if (byUid.GetValueOrDefault(t["component"]?.ToString() ?? "") is { } copy && copy["name"]?.ToString() is { } n
                    && (n == was || n.StartsWith(was + " (", StringComparison.Ordinal)))
                    copy["name"] = now + n[was.Length..];
            }
        }
    }

    static string Stem(string path) => System.IO.Path.GetFileNameWithoutExtension(path.Replace('\\', '/').Split('/')[^1]);

    // The same by the linked file's name alone: a downloaded design names files of the computer it
    // was uploaded from.
    public bool RelinkByName(Func<string, string?> target) => Retarget((_, path) => target(path.Replace('\\', '/').Split('/')[^1]));

    // ---- properties of the design itself (its root component)

    public string? Property(string key, string set = PropertySet) => Entry(set, key)?["value"]?.ToString() is { Length: > 0 } v ? v : null;

    JsonObject? Entry(string set, string key) => Sets()?.FirstOrDefault(s => s?["name"]?.ToString() == set)?["properties"]?.AsArray()
        .FirstOrDefault(p => p?["key"]?.ToString() == key)?.AsObject();

    JsonArray? Sets() => (_json["properties"]?.AsArray() ?? []).FirstOrDefault(o => o?["owner"]?.ToString() == Root)?["sets"]?.AsArray();

    public void SetProperty(string key, string value, string set = PropertySet)
    {
        if (Entry(set, key) is { } entry) { entry["value"] = value; return; }
        if (_json["properties"] is not JsonArray owners) _json["properties"] = owners = [];
        if (Sets() is not { } sets) owners.Add(new JsonObject { ["owner"] = Root, ["sets"] = sets = [] });
        if (sets.FirstOrDefault(s => s?["name"]?.ToString() == set)?["properties"] is not JsonArray list)
            sets.Add(new JsonObject { ["name"] = set, ["properties"] = list = [] });
        list.Add(new JsonObject { ["key"] = key, ["type"] = "text", ["value"] = value });
    }

    // Nothing but a drawing of other designs: it has a drawing and every body comes from a linked file.
    public bool OnlyDrawing()
    {
        if (FirstDrawing is null) return false;
        var children = (_json["occurrences"]?.AsArray() ?? []).OfType<JsonObject>().ToLookup(o => o["parent"]?.ToString() ?? Root, o => o["component"]?.ToString() ?? "");
        var linked = new HashSet<string>(StringComparer.Ordinal);
        void Take(string uid) { if (linked.Add(uid)) foreach (var c in children[uid]) Take(c); }
        foreach (var c in Components) if (LinkPath(c) is not null && c["uid"]?.ToString() is { } uid) Take(uid);
        if (linked.Count == 0) return false;
        var owner = (_json["features"]?.AsArray() ?? []).OfType<JsonObject>().Where(f => f["uid"] is not null)
            .ToDictionary(f => f["uid"]!.ToString(), f => f["component"]?.ToString() ?? Root, StringComparer.Ordinal);
        return (_json["bodies"]?.AsArray() ?? []).All(b => owner.GetValueOrDefault(b?["uid"]?.ToString().Split('.')[0] ?? "") is { } c && linked.Contains(c));
    }

    public string? FirstDrawing => (_json["drawings"]?.AsArray() ?? []).Select(d => d?["uid"]?.ToString() ?? d?["id"]?.ToString()).FirstOrDefault(d => d is not null);
}
