namespace WinUpkeep.Ipc;

using System.Buffers;
using System.IO;
using System.Text.Json;

public sealed class NdjsonPipeChannel : IAsyncDisposable
{
    private const int CarryBufferSize = 4096;

    private readonly Stream _readStream;
    private readonly Stream _writeStream;
    private readonly bool _leaveOpen;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly byte[] _readBuffer = new byte[CarryBufferSize];

    private int _readOffset;
    private int _readLength;
    private int _disposed;

    public NdjsonPipeChannel(Stream stream, bool leaveOpen = false)
        : this(stream, stream, leaveOpen)
    {
    }

    internal NdjsonPipeChannel(Stream readStream, Stream writeStream, bool leaveOpen = false)
    {
        _readStream = readStream ?? throw new ArgumentNullException(nameof(readStream));
        _writeStream = writeStream ?? throw new ArgumentNullException(nameof(writeStream));
        _leaveOpen = leaveOpen;
    }

    public async ValueTask WriteAsync(IpcMessage message, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        PipeContracts.Validate(message);

        byte[] payload = JsonSerializer.SerializeToUtf8Bytes<IpcMessage>(message, PipeContracts.SerializerOptions);
        if (payload.Length > IpcProtocolDefaults.MaxFrameBytes)
        {
            throw new InvalidDataException(
                $"IPC frame size ({payload.Length} bytes) exceeds maximum allowed ({IpcProtocolDefaults.MaxFrameBytes} bytes).");
        }

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        byte[]? rented = null;
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            int frameLen = payload.Length + 1;
            rented = ArrayPool<byte>.Shared.Rent(frameLen);
            payload.CopyTo(rented, 0);
            rented[payload.Length] = (byte)'\n';

            await _writeStream.WriteAsync(rented.AsMemory(0, frameLen), ct).ConfigureAwait(false);
            await _writeStream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }

            _writeLock.Release();
        }
    }

    public async ValueTask<IpcMessage?> ReadAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        MemoryStream? overflow = null;
        try
        {
            while (true)
            {
                if (_readLength > 0)
                {
                    var available = _readBuffer.AsSpan(_readOffset, _readLength);
                    int newlineIdx = available.IndexOf((byte)'\n');
                    if (newlineIdx >= 0)
                    {
                        long totalLen = (overflow?.Length ?? 0) + newlineIdx;
                        if (totalLen > IpcProtocolDefaults.MaxFrameBytes)
                        {
                            throw new InvalidDataException(
                                $"IPC frame size exceeds maximum allowed ({IpcProtocolDefaults.MaxFrameBytes} bytes).");
                        }

                        ReadOnlySpan<byte> frameSpan;
                        if (overflow is null)
                        {
                            frameSpan = available[..newlineIdx];
                        }
                        else
                        {
                            if (newlineIdx > 0)
                            {
                                overflow.Write(available[..newlineIdx]);
                            }

                            frameSpan = overflow.GetBuffer().AsSpan(0, (int)overflow.Length);
                        }

                        _readOffset += newlineIdx + 1;
                        _readLength -= newlineIdx + 1;
                        if (_readLength == 0)
                        {
                            _readOffset = 0;
                        }

                        return DeserializeAndValidate(frameSpan);
                    }

                    long nextLen = (overflow?.Length ?? 0) + _readLength;
                    if (nextLen > IpcProtocolDefaults.MaxFrameBytes)
                    {
                        throw new InvalidDataException(
                            $"IPC frame size exceeds maximum allowed ({IpcProtocolDefaults.MaxFrameBytes} bytes).");
                    }

                    overflow ??= new MemoryStream();
                    overflow.Write(available);
                    _readOffset = 0;
                    _readLength = 0;
                }

                _readOffset = 0;
                _readLength = await _readStream.ReadAsync(_readBuffer.AsMemory(), ct).ConfigureAwait(false);
                if (_readLength == 0)
                {
                    if (overflow is null || overflow.Length == 0)
                    {
                        return null;
                    }

                    throw new EndOfStreamException("Unexpected EOF while reading incomplete IPC frame.");
                }
            }
        }
        finally
        {
            overflow?.Dispose();
        }
    }

    private static IpcMessage DeserializeAndValidate(ReadOnlySpan<byte> frameSpan)
    {
        if (frameSpan.Length > 0 && frameSpan[^1] == (byte)'\r')
        {
            frameSpan = frameSpan[..^1];
        }

        if (IsNullOrAsciiWhitespace(frameSpan))
        {
            throw new InvalidDataException("Empty or whitespace-only IPC frame is not allowed.");
        }

        IpcMessage? message;
        try
        {
            // System.Text.Json throws NotSupportedException when polymorphic "type" discriminator is missing.
            message = JsonSerializer.Deserialize<IpcMessage>(frameSpan, PipeContracts.SerializerOptions);
        }
        catch (NotSupportedException ex)
        {
            throw new InvalidDataException("IPC frame is missing a valid polymorphic 'type' discriminator.", ex);
        }

        if (message is null)
        {
            throw new InvalidDataException("IPC frame deserialized to null.");
        }

        PipeContracts.Validate(message);
        return message;
    }

    private static bool IsNullOrAsciiWhitespace(ReadOnlySpan<byte> span)
    {
        foreach (byte b in span)
        {
            if (b is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
            {
                return false;
            }
        }

        return true;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (!_leaveOpen)
        {
            await _readStream.DisposeAsync().ConfigureAwait(false);
            if (!ReferenceEquals(_readStream, _writeStream))
            {
                await _writeStream.DisposeAsync().ConfigureAwait(false);
            }
        }

        if (await _writeLock.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false))
        {
            _writeLock.Dispose();
        }
    }
}
