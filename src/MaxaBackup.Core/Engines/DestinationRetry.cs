namespace MaxaBackup.Core.Engines;

/// <summary>
/// Tries again when a place refuses for a moment (0.5.1). A NAS that gets many small files quickly may answer
/// "access denied" or not see a folder made a second ago; Windows also remembers a wrong answer for up to
/// 10 seconds. When the place is really gone, a few files wait and the rest fail at once.
/// </summary>
public sealed class DestinationRetry
{
    private const int GiveUpAfter = 5;
    private readonly int[] _waitsMs;
    private int _failedInRow;

    public DestinationRetry(params int[] waitsMs) => _waitsMs = waitsMs.Length > 0 ? waitsMs : new[] { 250, 1000, 3000, 7000 };

    /// <param name="worthIt">Asked before waiting; false when the reason is elsewhere (e.g. the source is locked).</param>
    public T Do<T>(Func<T> action, CancellationToken ct, Func<bool>? worthIt = null)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var value = action();
                _failedInRow = 0;
                return value;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (IsPermanent(ex) || worthIt?.Invoke() == false) throw;
                if (attempt >= _waitsMs.Length || _failedInRow >= GiveUpAfter)
                {
                    _failedInRow++;
                    throw;
                }
            }
            ct.WaitHandle.WaitOne(_waitsMs[attempt]);
            ct.ThrowIfCancellationRequested();
        }
    }

    public void Do(Action action, CancellationToken ct, Func<bool>? worthIt = null) =>
        Do(() => { action(); return true; }, ct, worthIt);

    /// <summary>Waiting does not help: disk full (39, 112), a name the place does not accept (123, 161, 206).</summary>
    private static bool IsPermanent(Exception ex) =>
        ex is PathTooLongException || (ex.HResult & 0xFFFF) is 39 or 112 or 123 or 161 or 206;
}
