namespace WinUpkeep.Ipc;

using System.IO;
using System.IO.Pipes;

public sealed class PipeClient : IAsyncDisposable
{
    private readonly string? _pipeName;
    private readonly NamedPipeClientStream? _pipeStream;
    private NdjsonPipeChannel? _channel;
    private bool _disposed;

    public PipeClient(string pipeName)
    {
        if (string.IsNullOrWhiteSpace(pipeName) || !IpcProtocolDefaults.PipeNameRegex.IsMatch(pipeName))
        {
            throw new ArgumentException("Invalid pipe name format.", nameof(pipeName));
        }

        _pipeName = pipeName;
        // Omit PipeOptions.CurrentUserOnly so Medium-integrity GUI and High-integrity worker can connect over split-token UAC.
        _pipeStream = new NamedPipeClientStream(
            ".",
            pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);
    }

    internal PipeClient(Stream readStream, Stream writeStream, bool leaveOpen = false)
    {
        _channel = new NdjsonPipeChannel(readStream, writeStream, leaveOpen);
    }

    internal NdjsonPipeChannel Channel =>
        _channel ?? throw new InvalidOperationException("Pipe client is not connected.");

    public async Task ConnectAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_pipeStream is null)
        {
            return;
        }

        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "Connect timeout must be positive.");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        try
        {
            await _pipeStream.ConnectAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeoutCts.IsCancellationRequested)
        {
            throw new TimeoutException($"Timed out connecting to pipe '{_pipeName}' after {timeout.TotalSeconds:0.#}s.");
        }

        _channel = new NdjsonPipeChannel(_pipeStream, leaveOpen: false);
    }

    public ValueTask WriteAsync(IpcMessage message, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return Channel.WriteAsync(message, ct);
    }

    public ValueTask<IpcMessage?> ReadAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return Channel.ReadAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_channel is not null)
        {
            await _channel.DisposeAsync().ConfigureAwait(false);
        }
        else if (_pipeStream is not null)
        {
            await _pipeStream.DisposeAsync().ConfigureAwait(false);
        }
    }
}
