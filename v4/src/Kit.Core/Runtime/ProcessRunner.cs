using System.Diagnostics;
using System.Text;

namespace PortingKit.Core;

/// <remarks>Output reaches callers line for line, because some of it is data rather than a log: Source 2 Viewer's
/// block dumps are stored verbatim. Empty lines survive, a line is never split however long it runs, and the
/// three newline styles each end one line. Output decodes as UTF-8 with replacement, whatever the console uses.</remarks>
public sealed class ProcessRunner : IProcessRunner
{
    private static readonly UTF8Encoding Utf8 = new(false);

    public async Task<ProcessResult> RunAsync(ProcessRequest request, Action<ProcessLine>? output = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var timeout = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(request.Executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
            CreateNoWindow = true,
            WorkingDirectory = request.WorkingDirectory ?? Environment.CurrentDirectory
        };
        foreach (var argument in request.Arguments)
            process.StartInfo.ArgumentList.Add(argument);
        foreach (var name in request.UnsetEnvironment ?? [])
            process.StartInfo.Environment.Remove(name);
        var tail = new Queue<string>();
        var gate = new object();
        Exception? outputError = null;
        await StartAsync(process, cancellationToken);
        var watch = Stopwatch.StartNew();
        if (request.Timeout is { } limit) timeout.CancelAfter(limit);
        using var cancel = linked.Token.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });
        void Emit(bool isError, string text)
        {
            lock (gate)
            {
                tail.Enqueue(text);
                while (tail.Count > 100)
                    tail.Dequeue();
                try
                {
                    output?.Invoke(new(isError, text));
                }
                catch (Exception exception)
                {
                    outputError ??= exception;
                }
            }
        }
        var streams = Task.WhenAll(
            ReadAsync(process.StandardOutput, text => Emit(false, text)),
            ReadAsync(process.StandardError, text => Emit(true, text)));
        await process.WaitForExitAsync(CancellationToken.None);
        await streams;
        cancellationToken.ThrowIfCancellationRequested();
        if (timeout.IsCancellationRequested)
            throw new TimeoutException($"{Path.GetFileName(request.Executable)} exceeded its time limit.");
        if (outputError is not null)
            throw new IOException("The process output consumer failed.", outputError);
        return new(process.ExitCode, watch.Elapsed, tail.ToArray());
    }

    /// <summary>Windows' ERROR_COMMITMENT_LIMIT: the paging file is too small to start another process.</summary>
    private const int CommitmentLimit = 1455;

    /// <summary>How long to wait before each further attempt to start a process Windows had no memory for.</summary>
    private static readonly TimeSpan[] CommitmentRetries =
        [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)];

    /// <summary>Starts a process, waiting and trying again while Windows has run out of memory to commit.</summary>
    /// <remarks>Nothing has run when a start fails, so trying again is safe. The limit is usually brief, reached while
    /// several compilers and exporters start side by side, so the retries stay silent; only a start that still fails
    /// after every wait surfaces, with Windows' own message.</remarks>
    private static async Task StartAsync(Process process, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                process.Start();
                return;
            }
            catch (System.ComponentModel.Win32Exception exception) when (exception.NativeErrorCode == CommitmentLimit && attempt < CommitmentRetries.Length)
            {
                await Task.Delay(CommitmentRetries[attempt], cancellationToken);
            }
        }
    }

    private static async Task ReadAsync(StreamReader reader, Action<string> emit)
    {
        var buffer = new char[4096];
        var line = new StringBuilder();
        var afterReturn = false;
        int count;
        while ((count = await reader.ReadAsync(buffer)) > 0)
        {
            for (var index = 0; index < count; index++)
            {
                var character = buffer[index];
                var joined = afterReturn && character == '\n';
                afterReturn = character == '\r';
                if (joined)
                    continue;
                if (character is '\n' or '\r')
                {
                    emit(line.ToString());
                    line.Clear();
                }
                else
                {
                    line.Append(character);
                }
            }
        }
        if (line.Length > 0)
            emit(line.ToString());
    }
}
