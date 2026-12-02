using System.Buffers.Binary;
using System.IO.Pipes;
using VpnZapretTray.Core.Setup;

namespace VpnZapretTray.Ipc;

/// <summary>One-shot transfer: the elevated importer never opens a user-supplied filesystem path.</summary>
public static class ZapretImportPipe
{
    public static string CreateName() => "ORBIT.Import." + Guid.NewGuid().ToString("N");

    public static bool IsValidName(string name) => name.StartsWith("ORBIT.Import.", StringComparison.Ordinal) &&
        Guid.TryParseExact(name[13..], "N", out _);

    public static NamedPipeServerStream CreateServer(string name)
    {
        if (!IsValidName(name)) { throw new ArgumentException("Некорректное имя канала импорта.", nameof(name)); }
        return new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    }

    public static async Task SendAsync(NamedPipeServerStream pipe, MemoryStream snapshot, CancellationToken ct)
    {
        await pipe.WaitForConnectionAsync(ct);
        byte[] length = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, checked((int)snapshot.Length));
        await pipe.WriteAsync(length, ct);
        snapshot.Position = 0;
        await snapshot.CopyToAsync(pipe, ct);
        await pipe.FlushAsync(ct);
        byte[] ack = new byte[1];
        await pipe.ReadExactlyAsync(ack, ct);
        if (ack[0] != 1) { throw new IOException("Импорт выбранной сборки не подтверждён."); }
    }

    public static async Task<MemoryStream> ReceiveAsync(NamedPipeClientStream pipe, CancellationToken ct)
    {
        await pipe.ConnectAsync(30000, ct);
        byte[] length = new byte[4];
        await pipe.ReadExactlyAsync(length, ct);
        int size = BinaryPrimitives.ReadInt32LittleEndian(length);
        if (size <= 0 || size > LocalZapretPackage.MaxArchiveBytes) { throw new InvalidDataException("Недопустимый размер выбранной сборки."); }
        byte[] bytes = new byte[size];
        await pipe.ReadExactlyAsync(bytes, ct);
        return new MemoryStream(bytes, writable: false);
    }
}
