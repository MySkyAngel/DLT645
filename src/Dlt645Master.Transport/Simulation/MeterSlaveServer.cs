using System.IO.Ports;
using System.Net;
using System.Net.Sockets;
using Dlt645Master.Core.Protocol;

namespace Dlt645Master.Transport.Simulation;

/// <summary>
/// 仿真从站服务：把 <see cref="IMeterSlave"/> 挂到本机的「真实链路」上对外应答——
/// TCP 监听（<see cref="SimulatorServerKind.Tcp"/>）或串口（<see cref="SimulatorServerKind.Serial"/>）。
///
/// 定位很明确：**它是「我们这台电表」**。数据源 = 仿真时，本程序就扮演电表，端口/串口由本机占用，
/// 外部主站（第三方 645 调试软件、另一台电脑上的本机程序）来问就答；本程序不主动去连谁。
/// 数据源 = 真机时则反过来，本程序是主站，去连现场设备。
///
/// 线程模型：一个后台工作循环（监听/读口循环）串行处理请求——DL/T645 是半双工一问一答，
/// 并发处理反而会造出真实总线上不存在的乱序应答。
/// </summary>
public sealed class MeterSlaveServer : IDisposable
{
    private const int PollIntervalMilliseconds = 10;
    private const int ReadBufferSize = 512;

    private readonly IMeterSlave _slave;
    private readonly MeterSlaveServerSettings _settings;
    private readonly object _gate = new();

    /// <summary>同一时刻只允许一个请求在飞（与仿真从站内部状态、真实半双工总线一致）。</summary>
    private readonly object _slaveLock = new();

    private TcpListener? _listener;
    private SerialPort? _serialPort;
    private CancellationTokenSource? _cts;
    private Task? _worker;
    private long _responseCount;
    private int _clientCount;

    public MeterSlaveServer(IMeterSlave slave, MeterSlaveServerSettings settings)
    {
        _slave = slave ?? throw new ArgumentNullException(nameof(slave));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    /// <summary>从站是否在服务中。</summary>
    public bool IsRunning { get; private set; }

    /// <summary>TCP 实际监听端口（<see cref="MeterSlaveServerSettings.ListenPort"/> 为 0 时由系统分配，测试靠它取真实端口）。</summary>
    public int BoundPort { get; private set; }

    /// <summary>已应答的请求帧数（界面用来显示「从站在干活」）。</summary>
    public long ResponseCount => Interlocked.Read(ref _responseCount);

    /// <summary>当前已接入的 TCP 客户端数（串口模式恒为 0）。</summary>
    public int ClientCount => Volatile.Read(ref _clientCount);

    /// <summary>运行状态/计数变化时触发（在后台线程上），订阅方需自行调度回界面线程。</summary>
    public event EventHandler? StateChanged;

    /// <summary>
    /// 每成功应答一帧触发一次（后台线程）。带上请求与应答原文，
    /// 界面据此把「我们对外提供的数据」写进报文监视并刷新卡片墙——仿真时本机是服务端，没有主站侧读数事件可用。
    /// </summary>
    public event EventHandler<SlaveFrameEventArgs>? FrameServed;

    public void Start()
    {
        lock (_gate)
        {
            if (IsRunning)
            {
                throw new InvalidOperationException("仿真从站已在运行，请先停止。");
            }

            Interlocked.Exchange(ref _responseCount, 0);
            Volatile.Write(ref _clientCount, 0);
            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;

            if (_settings.Kind == SimulatorServerKind.Tcp)
            {
                if (!_settings.TryGetListenAddress(out IPAddress address))
                {
                    _cts.Dispose();
                    _cts = null;
                    throw new ArgumentException($"监听地址不可解析：{_settings.ListenAddress}");
                }

                if (_settings.ListenPort is < 0 or > 65535)
                {
                    _cts.Dispose();
                    _cts = null;
                    throw new ArgumentException($"监听端口超出范围（1~65535）：{_settings.ListenPort}");
                }

                var listener = new TcpListener(address, _settings.ListenPort);
                try
                {
                    listener.Start();
                }
                catch (SocketException ex)
                {
                    _cts.Dispose();
                    _cts = null;
                    throw new IOException($"TCP 端口 {_settings.ListenPort} 监听失败：{ex.Message}（端口被占用或无权限？）", ex);
                }

                _listener = listener;
                BoundPort = ((IPEndPoint)listener.LocalEndpoint).Port;
                _worker = Task.Run(() => AcceptLoopAsync(listener, token), CancellationToken.None);
            }
            else
            {
                var port = new SerialPort(
                    _settings.SerialPortName,
                    _settings.BaudRate,
                    _settings.Parity,
                    _settings.DataBits,
                    _settings.StopBits)
                {
                    ReadTimeout = 100,
                };

                try
                {
                    port.Open();
                }
                catch (Exception ex)
                {
                    _cts.Dispose();
                    _cts = null;
                    port.Dispose();
                    throw new IOException($"串口 {_settings.SerialPortName} 打开失败：{ex.Message}", ex);
                }

                _serialPort = port;
                BoundPort = 0;
                _worker = Task.Run(() => SerialLoop(port, token), CancellationToken.None);
            }

            IsRunning = true;
        }

        RaiseStateChanged();
    }

    public void Stop()
    {
        Task? worker;
        CancellationTokenSource? cts;

        lock (_gate)
        {
            if (!IsRunning)
            {
                return;
            }

            IsRunning = false;
            cts = _cts;
            worker = _worker;
            _cts = null;
            _worker = null;
        }

        cts?.Cancel();
        try
        {
            worker?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // 收尾阶段的取消异常忽略：循环内部已兜底。
        }

        cts?.Dispose();

        lock (_gate)
        {
            _listener?.Stop();
            _listener = null;
            _serialPort?.Dispose();
            _serialPort = null;
        }

        Volatile.Write(ref _clientCount, 0);
        RaiseStateChanged();
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                // listener 被 Stop 时可能抛这个；只要已取消就退出。
                if (token.IsCancellationRequested)
                {
                    return;
                }

                continue;
            }

            Interlocked.Increment(ref _clientCount);
            RaiseStateChanged();

            try
            {
                ServeClient(client, token);
            }
            finally
            {
                client.Dispose();
                Interlocked.Decrement(ref _clientCount);
                RaiseStateChanged();
            }
        }
    }

    /// <summary>单个 TCP 会话：只要连接还在，就循环「收一帧 → 应答一帧」。</summary>
    private void ServeClient(TcpClient client, CancellationToken token)
    {
        client.NoDelay = true;
        var scanner = new Dlt645FrameScanner();
        byte[] buffer = new byte[ReadBufferSize];

        try
        {
            using NetworkStream stream = client.GetStream();
            while (!token.IsCancellationRequested)
            {
                if (!stream.DataAvailable)
                {
                    if (token.WaitHandle.WaitOne(PollIntervalMilliseconds))
                    {
                        return;
                    }

                    continue;
                }

                int count = stream.Read(buffer, 0, buffer.Length);
                if (count <= 0)
                {
                    return; // 主站关闭连接
                }

                scanner.Append(buffer.AsSpan(0, count));
                while (scanner.TryReadFrame(out byte[] request))
                {
                    byte[]? response = Handle(request);
                    if (response is null)
                    {
                        continue; // 从站判定不应答（如地址不匹配），保持沉默
                    }

                    stream.Write(response, 0, response.Length);
                    stream.Flush();
                }
            }
        }
        catch (IOException)
        {
            // 连接被对端重置：结束本会话，服务继续监听。
        }
        catch (ObjectDisposedException)
        {
            // Stop 期间流被释放。
        }
    }

    /// <summary>串口模式：占一个串口，循环读字节、切帧、回帧。</summary>
    private void SerialLoop(SerialPort port, CancellationToken token)
    {
        var scanner = new Dlt645FrameScanner();
        byte[] buffer = new byte[ReadBufferSize];

        while (!token.IsCancellationRequested)
        {
            try
            {
                int available = port.BytesToRead;
                if (available <= 0)
                {
                    if (token.WaitHandle.WaitOne(PollIntervalMilliseconds))
                    {
                        return;
                    }

                    continue;
                }

                int count = port.Read(buffer, 0, Math.Min(available, buffer.Length));
                scanner.Append(buffer.AsSpan(0, count));

                while (scanner.TryReadFrame(out byte[] request))
                {
                    byte[]? response = Handle(request);
                    if (response is not null)
                    {
                        port.Write(response, 0, response.Length);
                    }
                }
            }
            catch (TimeoutException)
            {
                // 无数据可读，继续轮询。
            }
            catch (InvalidOperationException)
            {
                return; // 串口已被关闭
            }
            catch (IOException)
            {
                if (token.IsCancellationRequested)
                {
                    return;
                }

                Thread.Sleep(PollIntervalMilliseconds);
            }
        }
    }

    /// <summary>把请求交给从站，并按计数通知界面。</summary>
    private byte[]? Handle(byte[] request)
    {
        byte[]? response;
        lock (_slaveLock)
        {
            response = _slave.HandleRequest(request);
        }

        if (response is not null)
        {
            Interlocked.Increment(ref _responseCount);
            RaiseStateChanged();
            FrameServed?.Invoke(this, new SlaveFrameEventArgs(request, response));
        }

        return response;
    }

    private void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    public void Dispose() => Stop();
}

/// <summary>从站一次成功应答的请求/应答原文（只读快照，供界面记录与解析）。</summary>
public sealed class SlaveFrameEventArgs : EventArgs
{
    public SlaveFrameEventArgs(byte[] request, byte[] response)
    {
        Request = request;
        Response = response;
    }

    /// <summary>主站问上来的请求帧（含可选唤醒前导码）。</summary>
    public byte[] Request { get; }

    /// <summary>从站回下去的应答帧。</summary>
    public byte[] Response { get; }
}
