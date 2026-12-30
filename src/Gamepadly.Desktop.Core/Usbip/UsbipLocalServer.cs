using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;

namespace Gamepadly.Desktop.Core.Usbip;

/// <summary>
/// Loopback-only (127.0.0.1) Clean-Room USB/IP v1.1.1 TCP server compatible with usbip-win2.
/// Supports OP_REQ_DEVLIST, OP_REQ_IMPORT, concurrent pending Interrupt IN URBs, and USBIP_CMD_UNLINK.
/// </summary>
public sealed class UsbipLocalServer : IAsyncDisposable
{
    public const int DefaultPort = 3240;
    public const int MaxConcurrentClients = 16;
    private const int MaxTransferBufferBytes = 65536;
    private static readonly TimeSpan ControlHandshakeTimeout = TimeSpan.FromSeconds(5);

    private readonly IUsbipVirtualDevice _device;
    private readonly Action<string> _log;
    private readonly bool _trace;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _serverCts = new();
    private readonly ConcurrentDictionary<int, Task> _clientTasks = new();

    private Task? _acceptLoopTask;
    private int _clientCounter;
    private int _attachedCount;

    public int Port { get; private set; }
    public bool IsHostAttached => Volatile.Read(ref _attachedCount) > 0;

    public UsbipLocalServer(IUsbipVirtualDevice device, int port = DefaultPort, Action<string>? log = null, bool trace = false)
    {
        _device = device;
        _log = log ?? (_ => { });
        _trace = trace;
        _listener = new TcpListener(IPAddress.Loopback, port);
    }

    public void Start()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _log($"[USBIP] Listening on 127.0.0.1:{Port} for virtual device {_device.Info.BusId} ({_device.Info.VendorId:X4}:{_device.Info.ProductId:X4})");
        _acceptLoopTask = Task.Run(() => AcceptLoopAsync(_serverCts.Token));
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException ex)
            {
                _log($"[USBIP] Accept error: {ex.Message}");
                continue;
            }

            if (_clientTasks.Count >= MaxConcurrentClients)
            {
                _log($"[USBIP] Rejecting client: concurrent client limit ({MaxConcurrentClients}) reached.");
                client.Dispose();
                continue;
            }

            client.NoDelay = true;
            int id = Interlocked.Increment(ref _clientCounter);
            Task task = HandleClientAsync(id, client, ct);
            _clientTasks[id] = task;
            _ = task.ContinueWith(_ => _clientTasks.TryRemove(id, out Task? _), TaskScheduler.Default);
        }
    }

    private async Task HandleClientAsync(int clientId, TcpClient client, CancellationToken ct)
    {
        bool attached = false;
        using (client)
        await using (NetworkStream stream = client.GetStream())
        {
            try
            {
                using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                handshakeCts.CancelAfter(ControlHandshakeTimeout);
                CancellationToken hsCt = handshakeCts.Token;

                byte[] opHeader = new byte[8];
                if (!await ReadExactAsync(stream, opHeader, hsCt).ConfigureAwait(false))
                {
                    return;
                }

                ushort version = BinaryPrimitives.ReadUInt16BigEndian(opHeader.AsSpan(0, 2));
                ushort code = BinaryPrimitives.ReadUInt16BigEndian(opHeader.AsSpan(2, 2));

                if (version != UsbipProtocol.ProtocolVersion)
                {
                    _log($"[USBIP] Client #{clientId} unsupported protocol version 0x{version:X4}");
                    return;
                }

                if (code == UsbipProtocol.OpReqDevlist)
                {
                    byte[] reply = UsbipProtocol.BuildDevlistReply([_device.Info]);
                    await stream.WriteAsync(reply, hsCt).ConfigureAwait(false);
                    await stream.FlushAsync(hsCt).ConfigureAwait(false);
                    return;
                }

                if (code == UsbipProtocol.OpReqImport)
                {
                    byte[] busIdBuf = new byte[32];
                    if (!await ReadExactAsync(stream, busIdBuf, hsCt).ConfigureAwait(false))
                    {
                        return;
                    }

                    string requestedBusId = UsbipProtocol.ReadNullTerminatedAscii(busIdBuf);
                    bool matched = string.Equals(requestedBusId, _device.Info.BusId, StringComparison.OrdinalIgnoreCase);
                    bool canAttach = matched && Interlocked.CompareExchange(ref _attachedCount, 1, 0) == 0;

                    if (!canAttach)
                    {
                        _log($"[USBIP] Client #{clientId} OP_REQ_IMPORT rejected for busid='{requestedBusId}' (matched={matched})");
                        byte[] errReply = UsbipProtocol.BuildImportReply(null);
                        await stream.WriteAsync(errReply, hsCt).ConfigureAwait(false);
                        await stream.FlushAsync(hsCt).ConfigureAwait(false);
                        return;
                    }

                    attached = true;
                    _device.OnHostAttached();
                    _log($"[USBIP] Client #{clientId} attached busid='{requestedBusId}'");

                    byte[] okReply = UsbipProtocol.BuildImportReply(_device.Info);
                    await stream.WriteAsync(okReply, hsCt).ConfigureAwait(false);
                    await stream.FlushAsync(hsCt).ConfigureAwait(false);

                    await RunUrbLoopAsync(clientId, stream, ct).ConfigureAwait(false);
                    return;
                }

                _log($"[USBIP] Client #{clientId} unknown control opcode 0x{code:X4}");
            }
            catch (OperationCanceledException)
            {
                // Normal shutdown
            }
            catch (IOException)
            {
                // Client disconnected
            }
            catch (SocketException)
            {
                // Client disconnected
            }
            catch (Exception ex)
            {
                _log($"[USBIP] Client #{clientId} session error: {ex.Message}");
            }
            finally
            {
                if (attached)
                {
                    Interlocked.Exchange(ref _attachedCount, 0);
                    _device.OnHostDetached();
                    _log($"[USBIP] Client #{clientId} detached");
                }
            }
        }
    }

    private async Task RunUrbLoopAsync(int clientId, NetworkStream stream, CancellationToken ct)
    {
        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var writeLock = new SemaphoreSlim(1, 1);

        // A pending HID read must not block the bulk reply that starts the input stream.
        var endpoints = new Dictionary<uint, (Channel<PendingInUrb> Queue, Task Worker)>();
        var pendingInBySeq = new ConcurrentDictionary<uint, PendingInUrb>();

        async Task WritePacketAsync(byte[] packet)
        {
            await writeLock.WaitAsync(sessionCts.Token).ConfigureAwait(false);
            try
            {
                await stream.WriteAsync(packet, sessionCts.Token).ConfigureAwait(false);
            }
            finally
            {
                writeLock.Release();
            }
        }

        async Task DispatchEndpointAsync(ChannelReader<PendingInUrb> reader)
        {
            try
            {
                while (await reader.WaitToReadAsync(sessionCts.Token).ConfigureAwait(false))
                {
                    if (!reader.TryRead(out PendingInUrb? urb))
                    {
                        continue;
                    }

                    using (urb)
                    {
                        if (urb.IsUnlinked)
                        {
                            continue;
                        }

                        byte[]? payload;
                        try
                        {
                            payload = await _device.ReadEndpointInAsync(urb.Endpoint, urb.MaxLength, urb.LinkedCts.Token)
                                .ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (urb.IsUnlinked)
                        {
                            continue;
                        }

                        // Atomically claim completion so an incoming CMD_UNLINK cannot double-complete this URB.
                        if (!pendingInBySeq.TryRemove(urb.SeqNum, out _) || !urb.TryComplete())
                        {
                            continue;
                        }

                        if (payload is null)
                        {
                            byte[] errRet = UsbipProtocol.BuildRetSubmit(urb.SeqNum, UsbipProtocol.ErrConnReset, 0, []);
                            await WritePacketAsync(errRet).ConfigureAwait(false);
                            continue;
                        }

                        int actualLen = Math.Min(payload.Length, urb.MaxLength);
                        bool isStreamingInput = actualLen > 0 && (
                            (urb.Endpoint == 1 && payload[0] is 0x05 or 0x07 or 0x08 or 0x09 or 0x30) ||
                            (actualLen >= 2 && payload[0] == 0x00 && payload[1] == 0x14));
                        if (_trace && !isStreamingInput)
                        {
                            _log($"[TRACE IN] seq={urb.SeqNum} ep={urb.Endpoint} len={actualLen} data={Convert.ToHexString(payload.AsSpan(0, Math.Min(actualLen, 20)))}");
                        }
                        byte[] ret = UsbipProtocol.BuildRetSubmit(urb.SeqNum, 0, actualLen, payload.AsSpan(0, actualLen));
                        await WritePacketAsync(ret).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Normal session end
            }
            catch (IOException)
            {
                sessionCts.Cancel();
            }
            catch (Exception ex)
            {
                _log($"[USBIP] Client #{clientId} IN dispatcher error: {ex.Message}");
                sessionCts.Cancel();
            }
        }

        byte[] header = new byte[UsbipProtocol.UrbHeaderSize];
        try
        {
            while (!sessionCts.IsCancellationRequested)
            {
                if (!await ReadExactAsync(stream, header, sessionCts.Token).ConfigureAwait(false))
                {
                    break;
                }

                uint cmd = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(0, 4));
                if (cmd == UsbipProtocol.CmdSubmit)
                {
                    var submit = UsbipProtocol.ParseSubmitHeader(header);
                    if (submit.TransferBufferLength < 0 || submit.TransferBufferLength > MaxTransferBufferBytes)
                    {
                        throw new InvalidDataException($"Invalid transfer buffer length {submit.TransferBufferLength}.");
                    }

                    byte[] outData = [];
                    if (submit.Direction == UsbipProtocol.DirectionOut && submit.TransferBufferLength > 0)
                    {
                        outData = new byte[submit.TransferBufferLength];
                        if (!await ReadExactAsync(stream, outData, sessionCts.Token).ConfigureAwait(false))
                        {
                            break;
                        }
                    }

                    if (submit.Endpoint == 0)
                    {
                        UsbControlResult res = _device.HandleControlTransfer(submit.Setup, outData);
                        if (_trace)
                        {
                            _log($"[TRACE CTRL] seq={submit.SeqNum} dir={submit.Direction} bmReq=0x{submit.Setup.RequestType:X2} bReq=0x{submit.Setup.Request:X2} val=0x{submit.Setup.Value:X4} idx=0x{submit.Setup.Index:X4} wLen={submit.Setup.Length} -> st={res.Status} len={res.Data.Length}");
                        }
                        if (submit.Direction == UsbipProtocol.DirectionIn)
                        {
                            int len = res.Status == 0 ? Math.Min(res.Data.Length, submit.TransferBufferLength) : 0;
                            ReadOnlySpan<byte> slice = len > 0 ? res.Data.AsSpan(0, len) : ReadOnlySpan<byte>.Empty;
                            byte[] ret = UsbipProtocol.BuildRetSubmit(submit.SeqNum, res.Status, len, slice);
                            await WritePacketAsync(ret).ConfigureAwait(false);
                        }
                        else
                        {
                            int len = res.Status == 0 ? outData.Length : 0;
                            byte[] ret = UsbipProtocol.BuildRetSubmit(submit.SeqNum, res.Status, len, []);
                            await WritePacketAsync(ret).ConfigureAwait(false);
                        }
                    }
                    else if (submit.Direction == UsbipProtocol.DirectionOut)
                    {
                        if (_trace)
                        {
                            _log($"[TRACE OUT] seq={submit.SeqNum} ep={submit.Endpoint} len={outData.Length} data={Convert.ToHexString(outData.AsSpan(0, Math.Min(outData.Length, 20)))}");
                        }
                        int status = _device.HandleEndpointOut(submit.Endpoint, outData);
                        int actual = status == 0 ? outData.Length : 0;
                        byte[] ret = UsbipProtocol.BuildRetSubmit(submit.SeqNum, status, actual, []);
                        await WritePacketAsync(ret).ConfigureAwait(false);
                    }
                    else
                    {
                        if (submit.Endpoint > 15)
                        {
                            throw new InvalidDataException("Invalid USB endpoint.");
                        }
                        if (!endpoints.TryGetValue(submit.Endpoint, out var endpoint))
                        {
                            var queue = Channel.CreateUnbounded<PendingInUrb>(new() { SingleReader = true, SingleWriter = true });
                            endpoint = (queue, DispatchEndpointAsync(queue.Reader));
                            endpoints.Add(submit.Endpoint, endpoint);
                        }
                        var pending = new PendingInUrb(
                            submit.SeqNum,
                            submit.Endpoint,
                            Math.Max(0, submit.TransferBufferLength),
                            sessionCts.Token);
                        pendingInBySeq[submit.SeqNum] = pending;
                        endpoint.Queue.Writer.TryWrite(pending);
                    }
                }
                else if (cmd == UsbipProtocol.CmdUnlink)
                {
                    var unlink = UsbipProtocol.ParseUnlinkHeader(header);
                    int status = 0;
                    if (pendingInBySeq.TryRemove(unlink.UnlinkSeqNum, out PendingInUrb? target) && target.TryUnlink())
                    {
                        status = UsbipProtocol.ErrConnReset;
                    }
                    byte[] retUnlink = UsbipProtocol.BuildRetUnlink(unlink.SeqNum, status);
                    await WritePacketAsync(retUnlink).ConfigureAwait(false);
                }
                else
                {
                    _log($"[USBIP] Client #{clientId} unexpected URB command 0x{cmd:X8}");
                    break;
                }
            }
        }
        finally
        {
            sessionCts.Cancel();
            foreach (var kv in pendingInBySeq)
            {
                kv.Value.TryUnlink();
            }
            pendingInBySeq.Clear();
            foreach (var (queue, worker) in endpoints.Values)
            {
                await worker.ConfigureAwait(false);
                while (queue.Reader.TryRead(out PendingInUrb? remaining)) remaining.Dispose();
            }
        }
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (read == 0)
            {
                return false;
            }
            offset += read;
        }
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        _serverCts.Cancel();
        try { _listener.Stop(); } catch { /* ignored */ }
        if (_acceptLoopTask is not null)
        {
            try { await _acceptLoopTask.ConfigureAwait(false); } catch { /* ignored */ }
        }
        foreach (var task in _clientTasks.Values)
        {
            try { await task.ConfigureAwait(false); } catch { /* ignored */ }
        }
        _serverCts.Dispose();
    }

    private sealed class PendingInUrb : IDisposable
    {
        private int _state; // 0=pending, 1=completed, 2=unlinked
        public uint SeqNum { get; }
        public uint Endpoint { get; }
        public int MaxLength { get; }
        public CancellationTokenSource LinkedCts { get; }
        public bool IsUnlinked => Volatile.Read(ref _state) == 2;

        public PendingInUrb(uint seqNum, uint endpoint, int maxLength, CancellationToken sessionToken)
        {
            SeqNum = seqNum;
            Endpoint = endpoint;
            MaxLength = maxLength;
            LinkedCts = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        }

        public bool TryComplete() => Interlocked.CompareExchange(ref _state, 1, 0) == 0;

        public bool TryUnlink()
        {
            if (Interlocked.CompareExchange(ref _state, 2, 0) == 0)
            {
                try { LinkedCts.Cancel(); } catch { /* ignored */ }
                return true;
            }
            return false;
        }

        public void Dispose() => LinkedCts.Dispose();
    }
}
