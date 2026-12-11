namespace SmartWeighing.Server.Security;

/// <summary>
/// Thread-safe, bounded-memory sliding-window rate limiter keyed by verified
/// connection remote IP (never forwarded proxy headers) to prevent rogue LAN
/// clients from deliberately triggering persistent terminal lockouts.
/// </summary>
public sealed class TerminalAuthRateLimiter
{
    public const int DefaultMaxFailuresPerWindow = 10;
    public const int DefaultMaxTrackedSources = 1024;
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromMinutes(5);

    private readonly Func<DateTimeOffset> _utcNow;
    private readonly int _maxFailures;
    private readonly int _maxTrackedSources;
    private readonly TimeSpan _window;
    private readonly object _gate = new();
    private readonly Dictionary<string, SourceBucket> _buckets = new(StringComparer.Ordinal);

    public TerminalAuthRateLimiter(
        Func<DateTimeOffset>? utcNow = null,
        int maxFailuresPerWindow = DefaultMaxFailuresPerWindow,
        TimeSpan? window = null,
        int maxTrackedSources = DefaultMaxTrackedSources)
    {
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        if (maxFailuresPerWindow < 1)
            throw new ArgumentOutOfRangeException(nameof(maxFailuresPerWindow));
        if (maxTrackedSources < 1)
            throw new ArgumentOutOfRangeException(nameof(maxTrackedSources));

        _maxFailures = maxFailuresPerWindow;
        _maxTrackedSources = maxTrackedSources;
        _window = window ?? DefaultWindow;
        if (_window <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(window));
    }

    public int TrackedSourceCount
    {
        get
        {
            lock (_gate)
            {
                PruneExpiredLocked(_utcNow());
                return _buckets.Count;
            }
        }
    }

    public bool IsRateLimited(string? sourceIp)
    {
        var key = NormalizeKey(sourceIp);
        var now = _utcNow();
        lock (_gate)
        {
            PruneExpiredLocked(now);
            if (!_buckets.TryGetValue(key, out var bucket))
                return false;

            PruneTimestampsLocked(bucket, now);
            return bucket.FailuresUtc.Count >= _maxFailures;
        }
    }

    public bool RecordFailure(string? sourceIp)
    {
        var key = NormalizeKey(sourceIp);
        var now = _utcNow();
        lock (_gate)
        {
            PruneExpiredLocked(now);

            if (!_buckets.TryGetValue(key, out var bucket))
            {
                if (_buckets.Count >= _maxTrackedSources)
                    EvictOldestLocked();

                bucket = new SourceBucket(now);
                _buckets[key] = bucket;
            }

            PruneTimestampsLocked(bucket, now);
            bucket.FailuresUtc.Add(now);
            bucket.LastSeenUtc = now;
            return bucket.FailuresUtc.Count >= _maxFailures;
        }
    }

    public void Reset(string? sourceIp)
    {
        var key = NormalizeKey(sourceIp);
        lock (_gate)
        {
            _buckets.Remove(key);
        }
    }

    private void PruneTimestampsLocked(SourceBucket bucket, DateTimeOffset now)
    {
        var cutoff = now - _window;
        bucket.FailuresUtc.RemoveAll(t => t <= cutoff);
    }

    private void PruneExpiredLocked(DateTimeOffset now)
    {
        var cutoff = now - _window;
        var expiredKeys = new List<string>();
        foreach (var (key, bucket) in _buckets)
        {
            bucket.FailuresUtc.RemoveAll(t => t <= cutoff);
            if (bucket.FailuresUtc.Count == 0 && bucket.LastSeenUtc <= cutoff)
                expiredKeys.Add(key);
        }

        foreach (var k in expiredKeys)
            _buckets.Remove(k);
    }

    private void EvictOldestLocked()
    {
        string? oldestKey = null;
        var oldestTime = DateTimeOffset.MaxValue;
        foreach (var (key, bucket) in _buckets)
        {
            if (bucket.LastSeenUtc < oldestTime)
            {
                oldestTime = bucket.LastSeenUtc;
                oldestKey = key;
            }
        }

        if (oldestKey is not null)
            _buckets.Remove(oldestKey);
    }

    private static string NormalizeKey(string? sourceIp) =>
        string.IsNullOrWhiteSpace(sourceIp) ? "unknown" : sourceIp.Trim();

    private sealed class SourceBucket(DateTimeOffset lastSeenUtc)
    {
        public DateTimeOffset LastSeenUtc { get; set; } = lastSeenUtc;
        public List<DateTimeOffset> FailuresUtc { get; } = [];
    }
}
