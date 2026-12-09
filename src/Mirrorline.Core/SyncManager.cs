using System.Text.Json;

namespace Mirrorline.Core;

/// <summary>Owns one PairSyncer per configured pair. Unchanged pairs keep running when settings are re-applied.</summary>
public sealed class SyncManager(ILog log) : IDisposable
{
    private readonly List<PairSyncer> _syncers = [];
    private readonly Dictionary<Guid, string> _fingerprints = [];

    public event Action<PairSyncer>? StatusChanged;
    public event Action<PairSyncer, SyncSummary>? JobCompleted;
    public event Action<PairSyncer>? BackupMarked;

    public IReadOnlyList<PairSyncer> Syncers => _syncers;

    public void Apply(AppSettings settings)
    {
        var wanted = settings.Pairs.ToDictionary(p => p.Id);

        foreach (var syncer in _syncers.ToList())
        {
            if (wanted.TryGetValue(syncer.Pair.Id, out var pair) && Fingerprint(pair) == _fingerprints[pair.Id]) continue;
            syncer.Stop();
            syncer.StatusChanged -= OnStatusChanged;
            syncer.JobCompleted -= OnJobCompleted;
            syncer.BackupMarked -= OnBackupMarked;
            syncer.Dispose();
            _syncers.Remove(syncer);
            _fingerprints.Remove(syncer.Pair.Id);
        }

        foreach (var pair in settings.Pairs)
        {
            if (_syncers.Any(s => s.Pair.Id == pair.Id)) continue;
            var syncer = new PairSyncer(pair.Clone(), log);
            syncer.StatusChanged += OnStatusChanged;
            syncer.JobCompleted += OnJobCompleted;
            syncer.BackupMarked += OnBackupMarked;
            _syncers.Add(syncer);
            _fingerprints[pair.Id] = Fingerprint(pair);
            syncer.Start();
        }

        // Keep display order the same as the settings.
        _syncers.Sort((a, b) => settings.Pairs.FindIndex(p => p.Id == a.Pair.Id).CompareTo(settings.Pairs.FindIndex(p => p.Id == b.Pair.Id)));
        foreach (var syncer in _syncers) StatusChanged?.Invoke(syncer);
    }

    public PairSyncer? Find(Guid id) => _syncers.FirstOrDefault(s => s.Pair.Id == id);

    public void Dispose()
    {
        foreach (var syncer in _syncers)
        {
            syncer.StatusChanged -= OnStatusChanged;
            syncer.JobCompleted -= OnJobCompleted;
            syncer.BackupMarked -= OnBackupMarked;
            syncer.Dispose();
        }
        _syncers.Clear();
    }

    private void OnStatusChanged(PairSyncer syncer) => StatusChanged?.Invoke(syncer);
    private void OnJobCompleted(PairSyncer syncer, SyncSummary summary) => JobCompleted?.Invoke(syncer, summary);
    private void OnBackupMarked(PairSyncer syncer) => BackupMarked?.Invoke(syncer);

    // RequiresPreview and BackupMarked are excluded: both are saved by the running syncer's own progress (preview approved,
    // backup marked) and must not restart it.
    private static string Fingerprint(SyncPair pair)
    {
        var copy = pair.Clone();
        copy.RequiresPreview = false;
        copy.BackupMarked = false;
        return JsonSerializer.Serialize(copy);
    }
}
