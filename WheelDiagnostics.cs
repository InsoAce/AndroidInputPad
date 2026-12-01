namespace AndroidInputPad;

internal sealed class WheelDiagnostics
{
    private static readonly object FileGate = new();
    private static readonly string PathToLog = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AndroidInputPad", "wheel.log");
    private int hookInput;
    private int windowInput;
    private int queued;
    private int discarded;
    private int sent;
    private int interrupted;
    private int blocked;

    public void Received(bool fromWindow)
    {
        ref int source = ref (fromWindow ? ref windowInput : ref hookInput);
        Interlocked.Increment(ref source);
    }

    public void Queued() => Interlocked.Increment(ref queued);
    public void Discarded() => Interlocked.Increment(ref discarded);
    public void Sent() => Interlocked.Increment(ref sent);
    public void Interrupted() => Interlocked.Increment(ref interrupted);
    public void Blocked() => Interlocked.Increment(ref blocked);

    public async Task RunAsync(CancellationToken token)
    {
        Append("control=start");
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                Flush();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    public void Close(bool interruptedConnection)
    {
        Flush();
        Append(interruptedConnection ? "control=lost" : "control=stop");
    }

    private void Flush()
    {
        int hook = Interlocked.Exchange(ref hookInput, 0);
        int window = Interlocked.Exchange(ref windowInput, 0);
        int accepted = Interlocked.Exchange(ref queued, 0);
        int ignored = Interlocked.Exchange(ref discarded, 0);
        int dispatched = Interlocked.Exchange(ref sent, 0);
        int canceled = Interlocked.Exchange(ref interrupted, 0);
        int duringDrag = Interlocked.Exchange(ref blocked, 0);
        if ((hook | window | accepted | ignored | dispatched | canceled | duringDrag) != 0)
            Append($"wheel hook={hook} window={window} queued={accepted} discarded={ignored} sent={dispatched} canceled={canceled} dragBlocked={duringDrag}");
    }

    private static void Append(string line)
    {
        string entry = FormattableString.Invariant($"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} {line}{Environment.NewLine}");
        try
        {
            lock (FileGate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PathToLog)!);
                if (new FileInfo(PathToLog) is { Exists: true, Length: >= 131072 })
                    File.Move(PathToLog, PathToLog + ".1", overwrite: true);
                File.AppendAllText(PathToLog, entry);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
