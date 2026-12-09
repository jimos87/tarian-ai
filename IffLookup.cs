using System.Text.RegularExpressions;

namespace Tarian.Companion;

internal static partial class IffLookup
{
    internal sealed record Result(string Code, string Meaning);
    private sealed record Match(int Code, uint Words, int Length);
    private static readonly HashSet<string> Connectors = ["a", "an", "and", "as", "for", "from", "in", "of", "the", "with", "ship", "vessel"];
    private static readonly (int Code, string Phrase)[] TypeAliases = IffCatalog.Types
        .SelectMany(entry => TypeNames(entry.Value).Select(name => (entry.Key, name))).Concat(
        [(3, "shuttle"), (4, "civilian"), (21, "miner"), (21, "mining"), (10, "freighter"), (23, "builder"), (24, "salvager"), (99, "unknown type"), (0, "unclassified type")])
        .ToArray();
    private static readonly (int Code, string Phrase)[] SizeAliases = IffCatalog.Sizes
        .Where(entry => entry.Key != 8).SelectMany(entry => new[] { (entry.Key, entry.Value), (entry.Key, $"{entry.Value} size") })
        .Concat([(1, "small"), (3, "large"), (4, "extra large")]).ToArray();

    internal static Result[] Search(string query, IReadOnlyList<IffFaction> factions, int homeFaction = 1)
    {
        string[] words = Words(query);
        if (words.Length is < 3 or > 24) return [];
        var exact = Search(words, factions, homeFaction, prefixes: false);
        return exact.Length > 0 ? exact : Search(words, factions, homeFaction, prefixes: true);
    }

    private static Result[] Search(string[] words, IReadOnlyList<IffFaction> factions, int homeFaction, bool prefixes)
    {
        uint required = 0;
        for (int index = 0; index < words.Length; index++)
            if (!Connectors.Contains(words[index]))
                required |= 1u << index;

        var factionAliases = factions.SelectMany(faction =>
            new[] { (faction.Id, faction.Name), (faction.Id, faction.Abbreviation), (faction.Id, $"faction {faction.Id:D2}") })
            .Concat([(1, "Republic of Halwyn"), (1, "Halwyn"), (1, "Hawlyn"), (99, "unknown"), (99, "unknown faction"),
                (0, "unregistered"), (0, "unregistered faction"), (homeFaction, "same faction"), (homeFaction, "own faction"),
                (homeFaction, "same")]);
        var types = Find(words, TypeAliases, prefixes);
        var sizes = Find(words, SizeAliases, prefixes);
        var groups = Find(words, factionAliases, prefixes);
        var matches = new List<(Match Type, Match Size, Match Faction, string Code, int Score)>();
        foreach (var type in types)
        foreach (var size in sizes)
        foreach (var faction in groups)
        {
            if ((type.Words & (size.Words | faction.Words)) != 0 || (size.Words & faction.Words) != 0 ||
                ((type.Words | size.Words | faction.Words) & required) != required)
                continue;
            if (IffCatalog.Build(type.Code, size.Code, faction.Code) is { } code)
                matches.Add((type, size, faction, code, type.Length + size.Length + faction.Length));
        }
        if (matches.Count == 0) return [];
        int best = matches.Max(match => match.Score);
        return matches.Where(match => prefixes || match.Score == best).DistinctBy(match => match.Code).OrderBy(match => match.Code)
            .Select(match => new Result(match.Code, $"{IffCatalog.Types[match.Type.Code]} · {IffCatalog.Sizes[match.Size.Code]} · {FactionName(match.Faction.Code)}"))
            .ToArray();

        string FactionName(int code) => factions.FirstOrDefault(faction => faction.Id == code)?.Name ??
            (code switch { 0 => "Unregistered", 1 => "Republic of Halwyn", 99 => "Unknown faction", _ => $"Faction {code:D2}" });
    }

    internal static IEnumerable<(string Kind, string Code, string Meaning)> Reference(
        string query, IReadOnlyList<IffFaction> factions, int homeFaction = 1)
    {
        query = query.Trim().Trim('[', ']');
        if (IffCatalog.Emergencies.TryGetValue(query, out var emergency))
            return [("Emergency override", query, emergency)];
        if (IffCatalog.TryDecode(query, out _, out _, out _))
            return [("Grid squawk", query, IffCatalog.Decode(query))];
        var matches = Search(query, factions, homeFaction);
        if (matches.Length > 0)
            return matches.Select(match => ("Grid squawk", match.Code, match.Meaning));

        (string Code, string Meaning)[] allocations =
        [
            ("00", "Unregistered"), ("01", "Republic of Halwyn"), ("02–19", "Allied faction allocation"),
            ("20–39", "Independent faction allocation"), ("40–59", "Commercial faction allocation"),
            ("60–79", "Foreign faction allocation"), ("80–98", "Reserved"), ("99", "Unknown faction")
        ];
        return IffCatalog.Types.OrderBy(entry => entry.Key).Select(entry => ("Vessel type", entry.Key.ToString("D2"), entry.Value))
            .Concat(IffCatalog.Sizes.OrderBy(entry => entry.Key).Select(entry => ("Vessel size", entry.Key.ToString(), entry.Value)))
            .Concat(allocations.Select(entry => ("Faction allocation", entry.Code, entry.Meaning)))
            .Concat(factions.OrderBy(entry => entry.Id).Select(entry => ("Faction registry", entry.Id.ToString("D2"),
                string.IsNullOrWhiteSpace(entry.Abbreviation) ? entry.Name : $"{entry.Name} ({entry.Abbreviation})")))
            .Concat(IffCatalog.Emergencies.OrderByDescending(entry => entry.Key).Select(entry => ("Emergency override", entry.Key, entry.Value)))
            .Where(row => $"{row.Item1} {row.Item2} {row.Item3}".Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    internal static (string Name, string Code)? ConvertGridDescription(
        string name, IReadOnlyList<IffFaction> factions, int homeFaction)
    {
        if (!name.Contains('[') || IffCatalog.ShipSquawk(name) is not null)
            return null;

        System.Text.RegularExpressions.Match? selected = null;
        string? code = null;
        foreach (System.Text.RegularExpressions.Match tag in GridTag().Matches(name))
        {
            var matches = Search(tag.Value[1..^1], factions, homeFaction);
            if (matches.Length == 0) continue;
            if (matches.Length != 1 || selected is not null)
                return null;
            selected = tag;
            code = matches[0].Code;
        }
        return selected is not null && code is not null
            ? (name[..selected.Index] + $"[{code}]" + name[(selected.Index + selected.Length)..], code)
            : null;
    }

    internal static string PreserveGridTags(string name, string previousName)
    {
        foreach (System.Text.RegularExpressions.Match tag in GridTag().Matches(previousName))
            if (!SquawkTag().IsMatch(tag.Value) && !name.Contains(tag.Value, StringComparison.OrdinalIgnoreCase))
                name += $" {tag.Value}";
        return name;
    }

    [GeneratedRegex(@"\[[^\[\]\r\n]+\]", RegexOptions.CultureInvariant)]
    private static partial Regex GridTag();

    internal static string GridName(string? name, string code)
    {
        string label = SquawkTag().Replace(name?.Trim() ?? "", match =>
            IffCatalog.TryDecode(match.Groups[1].Value, out _, out _, out _) ||
                IffCatalog.Emergencies.ContainsKey(match.Groups[1].Value) ? "" : match.Value).Trim();
        return label.Length == 0 ? $"[{code}]" : $"{label} [{code}]";
    }

    [GeneratedRegex(@"\[([0-9]{5})\]", RegexOptions.CultureInvariant)]
    private static partial Regex SquawkTag();

    private static IEnumerable<string> TypeNames(string label)
    {
        yield return label;
        var words = Words(label);
        if (words is [_, .., "vessel" or "craft" or "spacecraft"])
            yield return string.Join(" ", words[..^1]);
    }

    private static Match[] Find(string[] words, IEnumerable<(int Code, string Phrase)> aliases, bool prefixes)
    {
        var matches = new HashSet<Match>();
        foreach (var (code, phrase) in aliases)
        {
            var alias = Words(phrase);
            if (alias.Length == 0) continue;
            for (int index = 0; index <= words.Length - alias.Length; index++)
                if (MatchesAlias(words.AsSpan(index, alias.Length), alias, prefixes))
                    matches.Add(new Match(code, ((1u << alias.Length) - 1) << index, alias.Length));
        }
        return matches.ToArray();
    }

    private static bool MatchesAlias(ReadOnlySpan<string> input, string[] alias, bool prefixes)
    {
        for (int index = 0; index < input.Length; index++)
        {
            string word = input[index];
            if (word == alias[index]) continue;
            if (!prefixes || word.Length < 3 || !alias[index].StartsWith(word, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private static string[] Words(string text) =>
        Terms().Matches(text.ToLowerInvariant()).Select(match => match.Value).ToArray();

    [GeneratedRegex(@"[\p{L}\p{Nd}]+", RegexOptions.CultureInvariant)]
    private static partial Regex Terms();
}
