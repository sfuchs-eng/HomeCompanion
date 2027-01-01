using System.Net;
using FluentModbus;

namespace HomeCompanion.Integrations.ModbusDevices;

/// <summary>Modbus TCP or RTU-over-TCP connection adapter using FluentModbus.</summary>
public sealed class FluentModbusTcpConnection : IModbusConnection
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _host;
    private readonly int _port;
    private readonly ModbusTransportKind _transport;
    private ModbusTcpClient? _tcpClient;
    private ModbusRtuOverTcpClient? _rtuClient;

    /// <summary>Creates a TCP-backed route connection.</summary>
    public FluentModbusTcpConnection(string host, int port, ModbusTransportKind transport)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        if (port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port));

        _host = host;
        _port = port;
        _transport = transport;
    }

    /// <inheritdoc />
    public bool IsConnected => _transport == ModbusTransportKind.TcpGatewayRtu
        ? _rtuClient?.IsConnected == true
        : _tcpClient?.IsConnected == true;

    /// <inheritdoc />
    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsConnected)
                return;

            var endPoint = await ResolveEndPointAsync(cancellationToken).ConfigureAwait(false);
            if (_transport == ModbusTransportKind.TcpGatewayRtu)
            {
                _rtuClient?.Dispose();
                _rtuClient = new ModbusRtuOverTcpClient();
                await Task.Run(() => _rtuClient.Connect(endPoint), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                _tcpClient?.Dispose();
                _tcpClient = new ModbusTcpClient();
                await Task.Run(() => _tcpClient.Connect(endPoint), cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task DisconnectAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                _rtuClient?.Disconnect();
                _tcpClient?.Disconnect();
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<byte[]> ReadHoldingRegistersAsync(byte unitId, ushort startAddress, ushort quantity, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var client = GetTcpClient();
            var result = await client.ReadHoldingRegistersAsync(unitId, startAddress, quantity, cancellationToken).ConfigureAwait(false);
            return result.ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<byte[]> ReadInputRegistersAsync(byte unitId, ushort startAddress, ushort quantity, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var client = GetTcpClient();
            var result = await client.ReadInputRegistersAsync(unitId, startAddress, quantity, cancellationToken).ConfigureAwait(false);
            return result.ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<bool[]> ReadCoilsAsync(byte unitId, ushort startAddress, ushort quantity, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var client = GetTcpClient();
            var result = await client.ReadCoilsAsync((int)unitId, startAddress, quantity).ConfigureAwait(false);
            var bytes = result.ToArray();
            var values = new bool[quantity];
            for (var i = 0; i < values.Length; i++)
                values[i] = (bytes[i >> 3] & (1 << (i & 7))) != 0;
            return values;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<bool[]> ReadDiscreteInputsAsync(byte unitId, ushort startAddress, ushort quantity, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var client = GetTcpClient();
            var result = await client.ReadDiscreteInputsAsync((int)unitId, startAddress, quantity).ConfigureAwait(false);
            var bytes = result.ToArray();
            var values = new bool[quantity];
            for (var i = 0; i < values.Length; i++)
                values[i] = (bytes[i >> 3] & (1 << (i & 7))) != 0;
            return values;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task WriteMultipleRegistersAsync(byte unitId, ushort startAddress, byte[] data, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var client = GetTcpClient();
            await client.WriteMultipleRegistersAsync(unitId, startAddress, data, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task WriteMultipleCoilsAsync(byte unitId, ushort startAddress, bool[] values, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var client = GetTcpClient();
            await client.WriteMultipleCoilsAsync((int)unitId, startAddress, values).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private ModbusClient GetTcpClient()
    {
        if (_transport == ModbusTransportKind.TcpGatewayRtu)
        {
            if (_rtuClient is null || !_rtuClient.IsConnected)
                throw new InvalidOperationException("The Modbus RTU-over-TCP gateway connection is not connected.");
            return _rtuClient;
        }

        if (_tcpClient is null || !_tcpClient.IsConnected)
            throw new InvalidOperationException("The Modbus TCP connection is not connected.");
        return _tcpClient;
    }

    private async Task<IPEndPoint> ResolveEndPointAsync(CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(_host, out var address))
            return new IPEndPoint(address, _port);

        var addresses = await Dns.GetHostAddressesAsync(_host, cancellationToken).ConfigureAwait(false);
        var selected = addresses.FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            ?? addresses.FirstOrDefault();
        if (selected is null)
            throw new InvalidOperationException($"Could not resolve Modbus route host '{_host}'.");
        return new IPEndPoint(selected, _port);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        try
        {
            await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                await Task.Run(() =>
                {
                    _rtuClient?.Disconnect();
                    _tcpClient?.Disconnect();
                }).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (Exception)
        {
            // Disposal is best-effort and must not prevent host shutdown.
        }
        finally
        {
            _rtuClient?.Dispose();
            _tcpClient?.Dispose();
            _gate.Dispose();
        }
    }
}
