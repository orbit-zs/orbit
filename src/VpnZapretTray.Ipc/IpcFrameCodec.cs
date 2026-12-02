using System.Buffers.Binary;
using System.Text.Json;

namespace VpnZapretTray.Ipc;

/// <summary>
/// Length-prefixed (4-byte little-endian) UTF-8 JSON framing codec over any duplex Stream.
/// Enforces strict maximum message bounds to prevent memory-exhaustion DoS on the privileged service.
/// </summary>
public static class IpcFrameCodec
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public static JsonElement SerializeToElement<T>(T value) =>
        JsonSerializer.SerializeToElement(value, JsonOptions);

    public static T? DeserializePayload<T>(JsonElement? element)
    {
        if (!element.HasValue || element.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return default;
        }

        return element.Value.Deserialize<T>(JsonOptions);
    }

    public static async Task WriteFrameAsync<T>(
        Stream stream,
        T message,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
        if (payload.Length == 0 || payload.Length > IpcConstants.MaxMessageBytes)
        {
            throw new InvalidOperationException(
                $"IPC message size {payload.Length} bytes exceeds allowed limit ({IpcConstants.MaxMessageBytes} bytes).");
        }

        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);

        await stream.WriteAsync(header, cancellationToken);
        await stream.WriteAsync(payload, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    public static async Task<T?> ReadFrameAsync<T>(
        Stream stream,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        byte[] header = new byte[4];
        int headerRead = await ReadAtMostAsync(stream, header, cancellationToken);
        if (headerRead == 0)
        {
            return default;
        }

        if (headerRead < 4)
        {
            throw new EndOfStreamException("Truncated IPC frame header.");
        }

        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > IpcConstants.MaxMessageBytes)
        {
            throw new InvalidDataException(
                $"Invalid IPC frame length: {length} (allowed 1..{IpcConstants.MaxMessageBytes}).");
        }

        byte[] payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken);

        return JsonSerializer.Deserialize<T>(payload, JsonOptions)
            ?? throw new InvalidDataException("IPC frame decoded to null.");
    }

    private static async Task<int> ReadAtMostAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct);
            if (n == 0)
            {
                break;
            }

            total += n;
        }

        return total;
    }
}
