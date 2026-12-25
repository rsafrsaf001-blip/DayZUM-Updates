using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace DayZUM.V5.Services;

public sealed record RconCommandResult(bool Success, string Message, string Response = "");

/// <summary>BattlEye RCon Protocol v2 client. UDP is restricted to IPv4 loopback because the protocol is unencrypted.</summary>
public sealed class BattlEyeRconClient
{
    public const int CommandTimeoutSeconds = 4;
    public const int KeepAliveSeconds = 25;
    public const int KeepAliveSilenceLimitSeconds = 45;

    public async Task<BattlEyeRconSession> ConnectAsync(string host, int port, string password, CancellationToken cancellationToken = default)
    {
        if (port is < 1 or > 65535 || string.IsNullOrEmpty(password))
            throw new InvalidOperationException("RCon settings are incomplete.");
        if (Encoding.ASCII.GetByteCount(password) > 32 || password.Any(c => c < 0x21 || c > 0x7E))
            throw new InvalidOperationException("The BattlEye RCon password must use printable ASCII without spaces and be at most 32 bytes.");
        if (!TryGetLoopbackAddress(host, out var address))
            throw new InvalidOperationException("Remote BattlEye RCon is blocked. This build only permits IPv4 loopback because RCon traffic is not encrypted.");

        var udp = new UdpClient(AddressFamily.InterNetwork);
        try
        {
            udp.Connect(new IPEndPoint(address, port));
            var passwordBytes = Encoding.ASCII.GetBytes(password);
            byte[]? packet = null;
            try
            {
                packet = BuildPacket(0x00, passwordBytes);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(CommandTimeoutSeconds));
                try
                {
                    await udp.SendAsync(packet, timeout.Token);
                    var received = await udp.ReceiveAsync(timeout.Token);
                    if (!TryParsePacket(received.Buffer, out var type, out var payload) || type != 0x00 || payload.Length == 0)
                        throw new InvalidOperationException("BattlEye RCon returned an invalid login response.");
                    if (payload[0] != 0x01)
                        throw new UnauthorizedAccessException("BattlEye RCon rejected the saved credentials.");
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException($"BattlEye RCon login did not respond within {CommandTimeoutSeconds} seconds.");
                }

            }
            finally
            {
                CryptographicOperations.ZeroMemory(passwordBytes);
                if (packet is not null) CryptographicOperations.ZeroMemory(packet);
            }

            return new BattlEyeRconSession(udp);
        }
        catch
        {
            udp.Dispose();
            throw;
        }
    }

    public async Task<RconCommandResult> SendCommandAsync(string host, int port, string password, string command, CancellationToken cancellationToken = default)
    {
        await using var session = await ConnectAsync(host, port, password, cancellationToken);
        return await session.SendCommandAsync(command, cancellationToken);
    }

    internal static byte[] BuildPacket(byte type, ReadOnlySpan<byte> payload)
    {
        // BattlEye CRC32 covers the marker 0xFF, packet type, and payload.
        var packet = new byte[8 + payload.Length];
        packet[0] = 0x42;
        packet[1] = 0x45;
        packet[6] = 0xFF;
        packet[7] = type;
        payload.CopyTo(packet.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(2, 4), ComputeCrc32(packet.AsSpan(6)));
        return packet;
    }

    internal static bool TryParsePacket(ReadOnlySpan<byte> packet, out byte type, out byte[] payload)
    {
        type = 0;
        payload = Array.Empty<byte>();
        if (packet.Length < 8 || packet[0] != 0x42 || packet[1] != 0x45 || packet[6] != 0xFF)
            return false;

        var expected = BinaryPrimitives.ReadUInt32LittleEndian(packet.Slice(2, 4));
        if (ComputeCrc32(packet.Slice(6)) != expected)
            return false;

        type = packet[7];
        payload = packet.Slice(8).ToArray();
        return true;
    }

    internal static uint ComputeCrc32(ReadOnlySpan<byte> bytes)
    {
        uint crc = 0xFFFFFFFF;
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }

    private static bool TryGetLoopbackAddress(string? host, out IPAddress address)
    {
        address = IPAddress.Loopback;
        if (string.Equals(host?.Trim(), "localhost", StringComparison.OrdinalIgnoreCase)) return true;
        if (!IPAddress.TryParse(host?.Trim(), out var parsed)) return false;
        if (parsed.AddressFamily != AddressFamily.InterNetwork || !IPAddress.IsLoopback(parsed)) return false;
        address = parsed;
        return true;
    }
}

/// <summary>Authenticated, serialized BattlEye RCon session. Receives server broadcasts and keeps the UDP slot alive.</summary>
public sealed class BattlEyeRconSession : IAsyncDisposable
{
    private const int MaximumResponseBytes = 512 * 1024;
    private readonly UdpClient _udp;
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _readerTask;
    private readonly Task _keepAliveTask;
    private TaskCompletionSource<string>? _pendingResponse;
    private byte _pendingSequence;
    private Dictionary<byte, byte[]>? _responseParts;
    private int _responseBytesAccumulated;
    private int _expectedPartCount;
    private byte _nextSequence;
    private volatile bool _isConnected = true;
    private string _lastError = string.Empty;
    private int _disposed;
    private long _lastValidReceiveTimestamp = Stopwatch.GetTimestamp();

    internal BattlEyeRconSession(UdpClient udp)
    {
        _udp = udp;
        _readerTask = ReceiveLoopAsync(_lifetime.Token);
        _keepAliveTask = KeepAliveLoopAsync(_lifetime.Token);
    }

    public bool IsConnected => _isConnected;
    public string LastError => _lastError;
    public event EventHandler<string>? ServerMessageReceived;
    public event EventHandler<string>? ConnectionLost;

    public Task<RconCommandResult> SendCommandAsync(string command, CancellationToken cancellationToken = default) =>
        SendCommandCoreAsync(command, allowEmpty: false, cancellationToken);

    private async Task<RconCommandResult> SendCommandCoreAsync(string command, bool allowEmpty, CancellationToken cancellationToken, bool disconnectOnTimeout = true)
    {
        if (!allowEmpty && string.IsNullOrWhiteSpace(command))
            return new(false, "The RCon command is empty.");
        if (command.Length > 240 || command.Any(c => c < 0x20 || c > 0x7E))
            return new(false, "RCon commands must use printable ASCII, be single-line, and no longer than 240 characters.");
        if (!_isConnected) return new(false, string.IsNullOrWhiteSpace(_lastError) ? "RCon is disconnected." : _lastError);

        await _commandGate.WaitAsync(cancellationToken);
        try
        {
            if (!_isConnected) return new(false, string.IsNullOrWhiteSpace(_lastError) ? "RCon is disconnected." : _lastError);
            var sequence = _nextSequence++;
            var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingSequence = sequence;
            _pendingResponse = completion;
            _responseParts = null;
            _responseBytesAccumulated = 0;
            _expectedPartCount = 0;

            var commandBytes = Encoding.ASCII.GetBytes(command);
            var payload = new byte[1 + commandBytes.Length];
            payload[0] = sequence;
            commandBytes.CopyTo(payload, 1);
            var packet = BattlEyeRconClient.BuildPacket(0x01, payload);
            try
            {
                await _udp.SendAsync(packet, _lifetime.Token);
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                MarkDisconnected("RCon send failed. Verify the local BattlEye port and server state.");
                return new(false, "RCon send failed. Verify the local BattlEye port and server state.");
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
            {
                _pendingResponse = null;
                _responseParts = null;
                _responseBytesAccumulated = 0;
                _expectedPartCount = 0;
                return new(false, "RCon session closed before the command could be sent.");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(commandBytes);
                CryptographicOperations.ZeroMemory(payload);
                CryptographicOperations.ZeroMemory(packet);
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(BattlEyeRconClient.CommandTimeoutSeconds));
            try
            {
                var response = await completion.Task.WaitAsync(timeout.Token);
                return new(true, "BattlEye RCon acknowledged the command.", response);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException) when (!_lifetime.IsCancellationRequested)
            {
                var timeoutMessage = $"BattlEye RCon did not respond within {BattlEyeRconClient.CommandTimeoutSeconds} seconds.";
                if (disconnectOnTimeout) MarkDisconnected(timeoutMessage);
                return new(false, timeoutMessage);
            }
            catch (OperationCanceledException)
            {
                return new(false, string.IsNullOrWhiteSpace(_lastError) ? "RCon connection was closed." : _lastError);
            }
            catch (IOException)
            {
                return new(false, string.IsNullOrWhiteSpace(_lastError) ? "RCon connection was interrupted." : _lastError);
            }
            catch (ObjectDisposedException)
            {
                return new(false, "RCon session was closed before the server response arrived.");
            }
            finally
            {
                if (ReferenceEquals(_pendingResponse, completion))
                {
                    _pendingResponse = null;
                    if (_responseParts is not null)
                    {
                        foreach (var part in _responseParts.Values) CryptographicOperations.ZeroMemory(part);
                        _responseParts.Clear();
                    }
                    _responseParts = null;
                    _responseBytesAccumulated = 0;
                    _expectedPartCount = 0;
                }
            }
        }
        finally { _commandGate.Release(); }
    }

    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var received = await _udp.ReceiveAsync(cancellationToken);
                if (!BattlEyeRconClient.TryParsePacket(received.Buffer, out var type, out var payload)) continue;
                Interlocked.Exchange(ref _lastValidReceiveTimestamp, Stopwatch.GetTimestamp());

                if (type == 0x02 && payload.Length > 0)
                {
                    var ack = BattlEyeRconClient.BuildPacket(0x02, new[] { payload[0] });
                    try { await _udp.SendAsync(ack, cancellationToken); }
                    finally { CryptographicOperations.ZeroMemory(ack); }
                    var text = Encoding.Latin1.GetString(payload.AsSpan(1));
                    if (text.Length > 0)
                    {
                        try { ServerMessageReceived?.Invoke(this, text); }
                        catch { /* UI listeners must not terminate the protocol receive loop. */ }
                    }
                    continue;
                }

                if (type != 0x01 || payload.Length == 0 || _pendingResponse is null || payload[0] != _pendingSequence)
                    continue;

                if (payload.Length >= 2 && payload[1] == 0x00)
                {
                    if (payload.Length < 4) continue;
                    var total = payload[2];
                    var index = payload[3];
                    if (total == 0 || index >= total) continue;
                    _responseParts ??= new Dictionary<byte, byte[]>();
                    if (_expectedPartCount != 0 && _expectedPartCount != total) continue;
                    _expectedPartCount = total;
                    var partBytes = payload.AsSpan(4).ToArray();
                    if (_responseParts.TryGetValue(index, out var previousPart))
                    {
                        _responseBytesAccumulated -= previousPart.Length;
                        CryptographicOperations.ZeroMemory(previousPart);
                    }
                    _responseParts[index] = partBytes;
                    _responseBytesAccumulated += partBytes.Length;
                    if (_responseBytesAccumulated > MaximumResponseBytes)
                    {
                        foreach (var storedPart in _responseParts.Values) CryptographicOperations.ZeroMemory(storedPart);
                        _responseParts.Clear();
                        _pendingResponse.TrySetResult("[RCon response exceeded the 512 KB safety limit and was suppressed.] ");
                        _pendingResponse = null;
                        _responseBytesAccumulated = 0;
                        _expectedPartCount = 0;
                        continue;
                    }
                    if (_responseParts.Count == _expectedPartCount)
                    {
                        var length = _responseBytesAccumulated;
                        using var output = new MemoryStream(length);
                        for (byte partIndex = 0; partIndex < total; partIndex++)
                            if (_responseParts.TryGetValue(partIndex, out var part)) output.Write(part, 0, part.Length);
                        var responseBytes = output.ToArray();
                        try { _pendingResponse.TrySetResult(Encoding.Latin1.GetString(responseBytes)); }
                        finally
                        {
                            CryptographicOperations.ZeroMemory(responseBytes);
                            foreach (var storedPart in _responseParts.Values) CryptographicOperations.ZeroMemory(storedPart);
                            _responseParts.Clear();
                            _responseBytesAccumulated = 0;
                            _expectedPartCount = 0;
                        }
                    }
                }
                else
                {
                    _pendingResponse.TrySetResult(payload.Length > 1 ? Encoding.Latin1.GetString(payload.AsSpan(1)) : string.Empty);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            MarkDisconnected(ex is SocketException
                ? "The local RCon socket was closed or became unavailable."
                : "The RCon receive loop stopped unexpectedly.");
        }
    }

    private async Task KeepAliveLoopAsync(CancellationToken cancellationToken)
    {
        var nextProbeDelay = TimeSpan.FromSeconds(BattlEyeRconClient.KeepAliveSeconds);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(nextProbeDelay, cancellationToken);
                if (!_isConnected) return;

                var silence = Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastValidReceiveTimestamp));
                if (silence >= TimeSpan.FromSeconds(BattlEyeRconClient.KeepAliveSilenceLimitSeconds))
                {
                    MarkDisconnected($"No valid BattlEye RCon packet was received within the {BattlEyeRconClient.KeepAliveSilenceLimitSeconds}-second protocol keep-alive window.");
                    return;
                }

                // A missing keep-alive ACK is tolerated while valid BattlEye traffic was received
                // within the protocol window. Foreground commands retain their normal 4s failure policy.
                var result = await SendCommandCoreAsync(string.Empty, allowEmpty: true, cancellationToken, disconnectOnTimeout: false);
                if (!_isConnected) return;
                if (result.Success)
                {
                    nextProbeDelay = TimeSpan.FromSeconds(BattlEyeRconClient.KeepAliveSeconds);
                    continue;
                }

                silence = Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastValidReceiveTimestamp));
                if (silence >= TimeSpan.FromSeconds(BattlEyeRconClient.KeepAliveSilenceLimitSeconds))
                {
                    MarkDisconnected($"No valid BattlEye RCon packet was received within the {BattlEyeRconClient.KeepAliveSilenceLimitSeconds}-second protocol keep-alive window.");
                    return;
                }

                var remainingSeconds = BattlEyeRconClient.KeepAliveSilenceLimitSeconds - silence.TotalSeconds;
                nextProbeDelay = TimeSpan.FromSeconds(Math.Max(1, Math.Min(BattlEyeRconClient.KeepAliveSeconds, remainingSeconds)));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private void MarkDisconnected(string safeMessage)
    {
        if (!_isConnected) return;
        _isConnected = false;
        _lastError = safeMessage;
        _pendingResponse?.TrySetException(new IOException(safeMessage));
        _lifetime.Cancel();
        try { _udp.Dispose(); } catch { }
        try { ConnectionLost?.Invoke(this, safeMessage); }
        catch { /* UI listeners must not terminate RCon teardown. */ }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_isConnected)
        {
            // Do not retain an authenticated slot longer than needed. Closing the UDP socket
            // also guarantees the application stops receiving broadcasts and keep-alives.
            _isConnected = false;
            _lastError = "RCon session closed.";
            _lifetime.Cancel();
            try { _udp.Dispose(); } catch { }
        }
        else _lifetime.Cancel();

        try { await Task.WhenAll(_readerTask, _keepAliveTask).WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or ObjectDisposedException or SocketException) { }

        // Wait for any foreground command to leave the serialized gate before disposing it.
        // If a caller is still unwinding, leave the tiny semaphore for GC rather than racing Release().
        var gateAcquired = false;
        try { gateAcquired = await _commandGate.WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (ObjectDisposedException) { }
        if (gateAcquired)
        {
            _commandGate.Release();
            // Leave the semaphore to the GC. A command may already be queued with its own
            // cancellation token, so disposing the gate here could race a pending waiter.
            _lifetime.Dispose();
        }
        // If the gate was not acquired within two seconds, an in-flight command still owns it.
        // Its cancellation token is already signalled; leave the CTS/semaphore for GC rather
        // than disposing synchronization primitives under that command.
    }
}
