using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SE2TARIAN;

internal sealed record GridRecord(string Name, string Kind, DateTimeOffset LastSeen);
internal sealed record LogEntry(string Kind, string Detail, DateTimeOffset Time);
internal enum ResearchRole { Vessel, Base, SupplyDepot, ColonyOutpost, PowerPlant, CommsStation, CivilianShelter }
internal sealed record ResearchAsset(int GridKey, string Name, ResearchRole Role, string? Container = null);
internal sealed record JournalData(int Version, List<GridRecord> Grids, List<LogEntry> Entries)
{
    public List<ResearchAsset> Assets { get; init; } = [];
    public List<GroundFinding> Findings { get; init; } = [];
    public ColonyOrder? Order { get; init; }
    public TrainingState? Training { get; init; }
    public IndustryState? Industry { get; init; }
}

internal static class MemoryJournal
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string? SlotIdentity(string savesDirectory, string? container)
    {
        if (string.IsNullOrWhiteSpace(container) || container is "." or ".." ||
            container.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return null;
        var directory = new DirectoryInfo(Path.Combine(savesDirectory, container));
        if (!directory.Exists || (directory.Attributes & FileAttributes.ReparsePoint) != 0)
            return null;
        return FormattableString.Invariant($"local-slot/{directory.Name.ToUpperInvariant()}/{directory.CreationTimeUtc.Ticks}");
    }

    public static string JournalPath(string directory, string saveIdentity)
    {
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(saveIdentity)));
        return Path.Combine(directory, key + ".json");
    }

    public static JournalData Load(string path)
    {
        if (!File.Exists(path))
            return new JournalData(1, [], []);
        using var stream = File.OpenRead(path);
        if (stream.Length > 2_000_000)
            throw new InvalidDataException("Journal exceeds the readable size limit.");
        var journal = JsonSerializer.Deserialize<JournalData>(stream, Json);
        if (journal is not { Version: 1, Grids: not null, Entries: not null } ||
            journal.Grids.Any(grid => grid is null) || journal.Entries.Any(entry => entry is null) ||
            journal.Assets is null || journal.Assets.Any(asset => asset is null))
            throw new InvalidDataException("Journal format is unavailable.");
        return journal;
    }

    public static JournalData Update(string path, IReadOnlyList<GridRecord> observations, IReadOnlyList<LogEntry> entries,
        ResearchAsset? designation = null, IReadOnlyList<GroundFinding>? findings = null, bool resetLab = false,
        ColonyOrder? order = null, TrainingState? training = null, IndustryState? industry = null)
    {
        var journal = Load(path);
        bool orderChanged = order is not null && order.CanFollow(journal.Order);
        if (orderChanged)
            journal = journal with { Order = order };
        bool trainingChanged = training is not null && training.Revision == (journal.Training?.Revision ?? 0) + 1;
        if (trainingChanged)
            journal = journal with { Training = training };
        bool industryChanged = industry is not null && industry.Revision == (journal.Industry?.Revision ?? 0) + 1;
        if (industryChanged)
            journal = journal with { Industry = industry };
        bool removedLab = resetLab && journal.Findings.RemoveAll(finding =>
            GroundResearch.IsPropulsionTrial(finding.Task)) > 0;
        bool newDesignation = designation is not null && !journal.Assets.Contains(designation);
        bool newFinding = findings?.Any(finding => !journal.Findings.Any(previous => previous.Task == finding.Task)) == true;
        if (observations.Count == 0 && entries.Count == 0 && !newDesignation && !newFinding && !removedLab && !orderChanged && !trainingChanged && !industryChanged)
            return journal;

        if (newDesignation && designation is not null)
        {
            journal.Assets.RemoveAll(asset => asset.GridKey == designation.GridKey && asset.Role == designation.Role);
            journal.Assets.Add(designation);
        }

        foreach (var observation in observations)
        {
            journal.Grids.RemoveAll(grid => string.Equals(grid.Name, observation.Name, StringComparison.OrdinalIgnoreCase)
                && grid.Kind == observation.Kind && grid.LastSeen <= observation.LastSeen);
            if (!journal.Grids.Exists(grid => string.Equals(grid.Name, observation.Name, StringComparison.OrdinalIgnoreCase)
                && grid.Kind == observation.Kind))
                journal.Grids.Add(observation);
        }
        journal.Grids.Sort((first, second) => second.LastSeen.CompareTo(first.LastSeen));
        if (journal.Grids.Count > 128)
            journal.Grids.RemoveRange(128, journal.Grids.Count - 128);
        journal.Entries.AddRange(entries);
        if (findings is not null)
        {
            foreach (var finding in findings)
                if (!journal.Findings.Any(previous => previous.Task == finding.Task))
                    journal.Findings.Add(finding);
        }
        if (newDesignation && designation is not null)
            journal.Entries.Add(new LogEntry($"Research {designation.Role.ToString().ToLowerInvariant()} designated",
                designation.Name, DateTimeOffset.UtcNow));
        if (journal.Entries.Count > 256)
            journal.Entries.RemoveRange(0, journal.Entries.Count - 256);

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, journal, Json);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
        return journal;
    }
}


