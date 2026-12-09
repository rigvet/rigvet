using System.Globalization;

namespace Rigvet.Core.DiskIo;

/// <summary>
/// How often a failed disk chunk is tried again, and how long to wait in between. Only <see cref="DiskIoErrors.IsTransient"/>
/// errors are retried.
/// </summary>
public sealed class IoRetryPolicy
{
    public IoRetryPolicy(IReadOnlyList<TimeSpan> backoff)
    {
        ArgumentNullException.ThrowIfNull(backoff);
        Backoff = backoff;
    }

    /// <summary>4 retries after 250 ms, 500 ms, 1 s and 2 s: about 4 s in total before giving up on a chunk.</summary>
    public static IoRetryPolicy Default { get; } = new(
        [TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);

    /// <summary>The wait before retry 1, 2, ...</summary>
    public IReadOnlyList<TimeSpan> Backoff { get; }

    public int MaxRetries => Backoff.Count;

    public int MaxAttempts => Backoff.Count + 1;

    /// <param name="failedAttempts">Attempts made so far, all failed (1 after the first failure).</param>
    public bool ShouldRetry(Exception error, int failedAttempts) =>
        failedAttempts >= 1 && failedAttempts <= MaxRetries && DiskIoErrors.Win32Code(error) is { } code && DiskIoErrors.IsTransient(code);

    /// <summary>The wait before the next attempt, after <paramref name="failedAttempts"/> failures.</summary>
    public TimeSpan Delay(int failedAttempts) => Backoff[Math.Clamp(failedAttempts, 1, Math.Max(1, MaxRetries)) - 1];
}

/// <summary>
/// Wraps a disk with <see cref="IoRetryPolicy"/>: a chunk that fails with a transient error is logged, waited for, optionally
/// "recovered" (the Windows helper re-locks volumes that re-appeared) and written or read again at the same offset. Every
/// final failure, retried or not, becomes a <see cref="DiskIoException"/> carrying the offset and the attempt count.
/// </summary>
public sealed class RetryingDiskIo : IRawDiskIo
{
    private readonly IRawDiskIo _inner;
    private readonly IoRetryPolicy _policy;
    private readonly Action<string>? _log;
    private readonly Action? _recover;
    private readonly Action<TimeSpan, CancellationToken> _sleep;
    private readonly CancellationToken _cancellationToken;

    /// <param name="recover">Runs before each retry (after the wait); exceptions from it abort the operation.</param>
    /// <param name="sleep">For tests; waits cancellably by default.</param>
    public RetryingDiskIo(IRawDiskIo inner, IoRetryPolicy policy, Action<string>? log, Action? recover, CancellationToken cancellationToken,
        Action<TimeSpan, CancellationToken>? sleep = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(policy);
        _inner = inner;
        _policy = policy;
        _log = log;
        _recover = recover;
        _cancellationToken = cancellationToken;
        _sleep = sleep ?? DefaultSleep;
    }

    /// <summary>Retries made so far (for the final log line).</summary>
    public int Retries { get; private set; }

    public void WriteAt(long offset, ReadOnlySpan<byte> data)
    {
        for (var attempt = 1; ; attempt++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            try
            {
                _inner.WriteAt(offset, data);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AfterFailure(ex, writing: true, offset, attempt);
            }
        }
    }

    public int ReadAt(long offset, Span<byte> buffer)
    {
        for (var attempt = 1; ; attempt++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return _inner.ReadAt(offset, buffer);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AfterFailure(ex, writing: false, offset, attempt);
            }
        }
    }

    private void AfterFailure(Exception ex, bool writing, long offset, int attempt)
    {
        if (ex is DiskIoException || !_policy.ShouldRetry(ex, attempt))
        {
            throw ex as DiskIoException ?? new DiskIoException(writing, offset, attempt, ex);
        }

        var delay = _policy.Delay(attempt);
        Retries++;
        _log?.Invoke(string.Create(CultureInfo.InvariantCulture,
            $"{(writing ? "Write" : "Read")} at offset {offset} failed ({DiskIoErrors.Name(DiskIoErrors.Win32Code(ex))}), retry {attempt}/{_policy.MaxRetries} in {delay.TotalMilliseconds:0} ms."));
        _sleep(delay, _cancellationToken);
        _cancellationToken.ThrowIfCancellationRequested();
        _recover?.Invoke();
    }

    private static void DefaultSleep(TimeSpan delay, CancellationToken cancellationToken) => cancellationToken.WaitHandle.WaitOne(delay);
}
