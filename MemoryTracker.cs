namespace SE2TARIAN;

internal sealed class MemoryTracker
{
    private readonly string _directory;
    private readonly Action<string> _log;
    private readonly TaskFactory _writer = new(new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default).ExclusiveScheduler);
    private Task<JournalData?>? _latestJob;
    private JournalData? _ready;
    private string? _key;
    private DateTime _nextRetry;
    private Task<JournalData?>? _resetJob;

    public MemoryTracker(string directory, Action<string>? log = null)
    {
        _directory = directory;
        _log = log ?? (_ => { });
    }

    public bool Update(string? key, ResearchAsset? designation, IReadOnlyList<GroundFinding> findings,
        bool resetLab = false, ColonyOrder? order = null, TrainingState? training = null, IndustryState? industry = null)
    {
        bool switched = _key != key;
        if (switched)
        {
            _key = key;
            _latestJob = null;
            _resetJob = null;
            _ready = null;
            _nextRetry = DateTime.MinValue;
        }

        if (_latestJob is { IsCompletedSuccessfully: true })
            _ready = _latestJob.Result;
        if (key is null)
            return false;
        bool resetSaved = resetLab && _resetJob is { IsCompletedSuccessfully: true, Result: not null };
        if (resetSaved && _latestJob is not { IsCompletedSuccessfully: true, Result: not null })
            _ready = _resetJob!.Result;
        bool writeReset = resetLab && !resetSaved && _resetJob is not { IsCompleted: false } &&
            DateTime.UtcNow >= _nextRetry;
        var unsaved = findings.Where(finding => _ready?.Findings.Any(saved => saved.Task == finding.Task) != true).ToArray();
        bool writeFindings = !resetLab && unsaved.Length != 0 && _latestJob is not { IsCompleted: false } && DateTime.UtcNow >= _nextRetry;
        bool retryRead = _ready is null && _latestJob is { IsCompleted: true } && DateTime.UtcNow >= _nextRetry;
        bool writeOrder = _ready is not null && order is not null && order.CanFollow(_ready.Order) &&
            _latestJob is not { IsCompleted: false } && DateTime.UtcNow >= _nextRetry;
        bool writeTraining = _ready is not null && training?.Revision == (_ready.Training?.Revision ?? 0) + 1 &&
            _latestJob is not { IsCompleted: false } && DateTime.UtcNow >= _nextRetry;
        bool writeIndustry = _ready is not null && industry?.Revision == (_ready.Industry?.Revision ?? 0) + 1 &&
            _latestJob is not { IsCompleted: false } && DateTime.UtcNow >= _nextRetry;
        if (!resetLab)
            _resetJob = null;
        if (!switched && designation is null && !writeFindings && !writeReset && !retryRead && !writeOrder && !writeTraining && !writeIndustry)
            return resetSaved;
        if (switched || writeFindings || writeReset || retryRead || writeOrder || writeTraining || writeIndustry)
            _nextRetry = DateTime.UtcNow.AddSeconds(2);

        string path = MemoryJournal.JournalPath(_directory, key);
        _latestJob = _writer.StartNew(() =>
        {
            try
            {
                var journal = MemoryJournal.Update(path, [], [], designation, writeFindings ? unsaved : null, writeReset,
                    writeOrder ? order : null, writeTraining ? training : null, writeIndustry ? industry : null);
                if (writeFindings)
                    foreach (var finding in unsaved)
                        _log($"Research result saved: {finding.Task}.");
                return journal;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                _log($"Research journal {(writeFindings || writeReset || designation is not null || writeIndustry ? "write" : "read")} failed: {ex.GetType().Name}. {ex.Message}");
                return null;
            }
        });
        if (writeReset)
            _resetJob = _latestJob;
        return resetSaved;
    }

    public IReadOnlyList<ResearchAsset> Assets => _ready?.Assets ?? (IReadOnlyList<ResearchAsset>)Array.Empty<ResearchAsset>();
    public IReadOnlyList<GroundFinding>? Findings => _ready?.Findings;
    public ColonyOrder? Order => _ready?.Order;
    public TrainingState? Training => _ready?.Training;
    public IndustryState? Industry => _ready?.Industry;

    public string? StorageStatus => _key is null ? "Engineer, open a local saved world to use research."
        : _latestJob is not { IsCompleted: true } ? "Reading research records."
        : !_latestJob.IsCompletedSuccessfully || _latestJob.Result is null ? "Research records could not be read or written."
        : null;
}

