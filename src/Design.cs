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
    public bool Relink(Func<string, string?> target)
    {
        var changed = false;
        foreach (var c in Components)
            if (LinkPath(c) is { } path && target(Resolve(path)) is { } name && name != path)
            {
                c["link"]!["path"] = name;
                changed = true;
            }
        return changed;
    }

    // The same by the linked file's name alone: a downloaded design names files of the computer it
    // was uploaded from.
    public bool RelinkByName(Func<string, string?> target)
    {
        var changed = false;
        foreach (var c in Components)
            if (LinkPath(c) is { } path && target(path.Replace('\\', '/').Split('/')[^1]) is { } name && name != path)
            {
                c["link"]!["path"] = name;
                changed = true;
            }
        return changed;
    }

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

    public string? FirstDrawing => (_json["drawings"]?.AsArray() ?? []).Select(d => d?["uid"]?.ToString() ?? d?["id"]?.ToString()).FirstOrDefault(d => d is not null);
}
