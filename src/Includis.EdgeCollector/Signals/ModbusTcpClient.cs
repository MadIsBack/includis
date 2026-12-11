using System.Buffers.Binary;
using System.Net.Sockets;

namespace Includis.EdgeCollector.Signals;

/// <summary>
/// Schlanker Modbus-TCP-Client (Funktionen 02 und 04). Die meisten E/A-Gateways für digitale 24-V-Signale
/// sprechen Modbus TCP; so lassen sich Altmaschinen ohne Steuerungszugriff anbinden.
/// </summary>
public sealed class ModbusTcpClient(string host, int port, byte unitId) : IAsyncDisposable
{
    private TcpClient? _client;
    private NetworkStream? _stream;
    private ushort _transactionId;

    public async Task ConnectAsync(CancellationToken ct)
    {
        await DisposeAsync();
        _client = new TcpClient { NoDelay = true };
        await _client.ConnectAsync(host, port, ct);
        _stream = _client.GetStream();
    }

    /// <summary>Funktion 02: digitale Eingänge lesen.</summary>
    public async Task<bool[]> ReadDiscreteInputsAsync(ushort address, ushort count, CancellationToken ct)
    {
        var data = await RequestAsync(0x02, address, count, ct);
        var result = new bool[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = (data[i / 8] & (1 << (i % 8))) != 0;
        }

        return result;
    }

    /// <summary>Funktion 04: Eingangsregister lesen (16 Bit).</summary>
    public async Task<ushort[]> ReadInputRegistersAsync(ushort address, ushort count, CancellationToken ct)
    {
        var data = await RequestAsync(0x04, address, count, ct);
        var result = new ushort[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(i * 2, 2));
        }

        return result;
    }

    private async Task<byte[]> RequestAsync(byte function, ushort address, ushort count, CancellationToken ct)
    {
        var stream = _stream ?? throw new InvalidOperationException("Nicht verbunden.");
        var id = ++_transactionId;
        var request = new byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(0), id);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(4), 6);
        request[6] = unitId;
        request[7] = function;
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(8), address);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(10), count);
        await stream.WriteAsync(request, ct);

        var header = new byte[7];
        await stream.ReadExactlyAsync(header, ct);
        var length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
        if (BinaryPrimitives.ReadUInt16BigEndian(header) != id || length < 2 || length > 260)
        {
            throw new IOException("Ungültige Modbus-Antwort.");
        }

        var pdu = new byte[length - 1];
        await stream.ReadExactlyAsync(pdu, ct);
        if ((pdu[0] & 0x80) != 0)
        {
            throw new IOException($"Modbus-Fehler {pdu[1]} bei Funktion {function}.");
        }

        return pdu[2..(2 + pdu[1])];
    }

    public ValueTask DisposeAsync()
    {
        _stream?.Dispose();
        _client?.Dispose();
        _stream = null;
        _client = null;
        return ValueTask.CompletedTask;
    }
}
