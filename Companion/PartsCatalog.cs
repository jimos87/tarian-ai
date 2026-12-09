using System.Globalization;
using System.Text.Json;

namespace Tarian.Companion;

internal sealed class PartsCatalog
{
    internal sealed record Asset(string Path, string Type, JsonElement Data)
    {
        public string File => System.IO.Path.GetFileNameWithoutExtension(Path);
        public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
        public string Id => Value("Guid");
        public string Value(string key) => Data.TryGetProperty(key, out var value) ? value.ToString() : "";
        public double? Number(string key) => Data.TryGetProperty(key, out var value) &&
            double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) &&
            double.IsFinite(number) ? number : null;
    }

    internal sealed record Part(string Name, string Category, Asset Root, Asset[] Stats)
    {
        public override string ToString() => Name;
        public double? Mass => Root.Number("MassPerUnit") ?? Stats.Select(asset => asset.Number("Mass")).FirstOrDefault(value => value.HasValue);
        public double? Volume => Root.Number("VolumePerUnit");
        public double? Thrust => Stats.Select(asset => asset.Number("ThrustPower")).FirstOrDefault(value => value.HasValue);
        public double? Cargo => Category == "CargoContainers" ?
            Stats.Select(asset => asset.Number("MaxMass")).FirstOrDefault(value => value.HasValue) : null;
    }

    public Part[] Parts { get; }
    public int ReadCount { get; }
    public int SkippedCount { get; }
    private PartsCatalog(Part[] parts, int readCount, int skippedCount) =>
        (Parts, ReadCount, SkippedCount) = (parts, readCount, skippedCount);

    public static string? FindContent()
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
        var standard = ContentAt(Path.Combine(root, "steamapps", "common", "SpaceEngineers2"));
        if (standard is not null) return standard;
        try
        {
            using var steam = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            root = steam?.GetValue("SteamPath") as string ?? root;
        }
        catch (System.Security.SecurityException)
        {
            // Steam's default library and the folder picker remain available without registry access.
        }
        var libraries = new List<string> { root };
        string config = Path.Combine(root, "steamapps", "libraryfolders.vdf");
        if (File.Exists(config))
            foreach (var line in File.ReadLines(config))
            {
                var fields = line.Split('"');
                if (fields.Length >= 4 && fields[1] == "path")
                    libraries.Add(fields[3].Replace(@"\\", @"\"));
            }
        return libraries.Select(library => ContentAt(Path.Combine(library, "steamapps", "common", "SpaceEngineers2")))
            .FirstOrDefault(content => content is not null);
    }

    public static string? ContentAt(string root)
    {
        var content = Path.Combine(root, "GameData", "Vanilla", "Content");
        return Directory.Exists(Path.Combine(content, "Blocks")) ? content : null;
    }

    public static PartsCatalog Scan(string content)
    {
        var assets = new List<Asset>();
        int skipped = 0;
        foreach (string path in Directory.EnumerateFiles(content, "*.def", SearchOption.AllDirectories))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions
                {
                    AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip
                });
                if (document.RootElement.ValueKind != JsonValueKind.Object ||
                    !document.RootElement.TryGetProperty("$Value", out var data) || data.ValueKind != JsonValueKind.Object ||
                    !document.RootElement.TryGetProperty("$Type", out var type) || type.ValueKind != JsonValueKind.String)
                {
                    skipped++;
                    continue;
                }
                assets.Add(new(Path.GetRelativePath(content, path), type.GetString()!.Split('.').Last()
                    .Replace("ObjectBuilder", ""), data.Clone()));
            }
            catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
            {
                skipped++;
            }
        }
        var ids = assets.Where(asset => Guid.TryParse(asset.Id, out _)).ToLookup(asset => asset.Id, StringComparer.OrdinalIgnoreCase);
        var folders = assets.ToLookup(asset => asset.Folder, StringComparer.OrdinalIgnoreCase);
        var parts = new List<Part>();
        foreach (var asset in assets)
        {
            string[] path = asset.Path.Split(Path.DirectorySeparatorChar);
            bool block = path[0] is "Blocks" or "Armors";
            if (asset.Type == "ItemDefinition" || asset.Number("MassPerUnit").HasValue)
            {
                parts.Add(new(Humanize(asset.Value("DisplayName"), asset.File), asset.Value("Type") is { Length: > 0 } category
                    ? category : path[0], asset, [asset]));
            }
            else if (block && (asset.Type is "CubeBlockDefinition" or "FunctionalBlockDefinition" ||
                         asset.Type == "PrefabBindingDefinition" && folders[asset.Folder].Any(x => x.Type.EndsWith("BlockDefinition"))))
            {
                if (asset.Type == "FunctionalBlockDefinition" && folders[asset.Folder].Any(candidate =>
                    candidate.Type == "PrefabBindingDefinition" && asset.File.StartsWith(candidate.File + "_", StringComparison.OrdinalIgnoreCase)))
                    continue;
                var related = new List<Asset> { asset };
                string stem = asset.File.Split('_')[0];
                related.AddRange(folders[asset.Folder].Where(candidate => candidate != asset &&
                    candidate.File.StartsWith(stem + "_", StringComparison.OrdinalIgnoreCase)));
                var seen = related.Select(entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                // Resolve authored simulation links without walking through render and audio asset graphs.
                for (int index = 0; index < related.Count; index++)
                    foreach (var property in related[index].Data.EnumerateObject())
                    {
                        if (property.Name is not ("ServerComposite" or "Components" or "Recipe" or "PlacerDefinition" or
                            "BlockKind" or "Definition" or "CriticalItems" or "OptionalItems")) continue;
                        foreach (string guid in References(property.Value))
                            foreach (var match in ids[guid])
                                if (seen.Add(match.Path)) related.Add(match);
                    }
                string? label = related.Select(entry => entry.Data.TryGetProperty("UIData", out var ui) &&
                    ui.ValueKind == JsonValueKind.Object && ui.TryGetProperty("Name", out var name) ? name.ToString() : null)
                    .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name));
                string name = Humanize(label ?? "", stem);
                string size = new string(stem.Reverse().TakeWhile(char.IsDigit).Reverse().ToArray());
                if (path[1] == "Thrusters" && path.Length > 3 &&
                    int.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out int centimetres))
                {
                    string? family = path[2] switch
                    {
                        "Atmospheric" => "Atmospheric Thruster",
                        "Hydrogen" => "Hydrogen Thruster",
                        "Ion" => "Ion Thruster",
                        _ => null
                    };
                    if (family is not null)
                        name = $"{family} ({(centimetres / 100d).ToString("0.##", CultureInfo.CurrentCulture)} m)";
                }
                else if (size.Length > 0 && !name.EndsWith(size, StringComparison.Ordinal))
                    name += $" · {size}";
                parts.Add(new(name, path.Length > 2 ? path[1] : path[0], asset, [.. related]));
            }
        }
        return new(parts.OrderBy(part => part.Name).ThenBy(part => part.Root.Path).ToArray(), assets.Count, skipped);
    }

    private static IEnumerable<string> References(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out _))
            yield return value.GetString()!;
        if (value.ValueKind == JsonValueKind.Array)
            foreach (var element in value.EnumerateArray())
                foreach (var id in References(element)) yield return id;
        if (value.ValueKind == JsonValueKind.Object)
            foreach (var field in value.EnumerateObject())
                if (field.Name is not ("Guid" or "Removed" or "Key"))
                    foreach (var id in References(field.Value)) yield return id;
    }

    private static string Humanize(string label, string fallback)
    {
        string value = string.IsNullOrWhiteSpace(label) ? fallback : label;
        value = System.Text.RegularExpressions.Regex.Replace(value, @"^(Component|Item|Block)(?=[A-Z])", "");
        return System.Text.RegularExpressions.Regex.Replace(value, @"(?<=[a-z0-9])(?=[A-Z])", " ").Replace('_', ' ');
    }
}
