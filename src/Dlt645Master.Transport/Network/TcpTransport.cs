using System.Net.Sockets;
using Dlt645Master.Core.Protocol;
using Dlt645Master.Core.Transport;

namespace Dlt645Master.Transport.Network;

/// <summary>
/// 基于 <see cref="TcpClient"/> 的网口传输实现（透明传输，字节流进出一致）。
/// 与 <c>SerialPortTransport</c> 保持同一套语义：同步收发、超时通过返回 null 体现、组帧交给
/// <see cref="Dlt645FrameScanner"/>。链路级故障（对端关闭、IO 异常）一律「关闭链路 + 返回 null」，
/// 让上层按超时/错误记账，而不是把异常抛穿轮询循环。
/// </summary>
public sealed class TcpTransport : ITransport
{
    private const int PollIntervalMilliseconds = 10;
    private const int ReadBufferSize = 512;

    private readonly TcpTransportSettings _settings;
    private readonly Dlt645FrameScanner _scanner = new();

    private TcpClient? _client;
    private NetworkStream? _stream;

    public TcpTransport(TcpTransportSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (string.IsNullOrWhiteSpace(settings.Host))
        {
            throw new ArgumentException("TCP 主机地址不能为空。", nameof(settings));
        }

        if (settings.Port is < 1 or > 65535)
        {
            throw new ArgumentException($"TCP 端口超出范围（1~65535）：{settings.Port}", nameof(settings));
        }

        _settings = settings;
    }

    /// <summary>目标端点描述，用于状态栏/日志（如 192.168.1.100:502）。</summary>
    public string Endpoint => $"{_settings.Host}:{_settings.Port}";

    public bool IsOpen => _client is { Connected: true } && _stream is not null;

    public void Open()
    {
        Close();
        _scanner.Reset();

        var client = new TcpClient { NoDelay = _settings.NoDelay };
        try
        {
            // TcpClient.Connect 自身没有超时参数（走系统默认 ~20 秒），这里用取消令牌把建链时长卡住。
            using var cts = new CancellationTokenSource(_settings.ConnectTimeout);
            client.ConnectAsync(_settings.Host, _settings.Port, cts.Token).AsTask().GetAwaiter().GetResult();
        }
        catch (OperationCanceledException ex)
        {
            client.Dispose();

            // 统一抛 IOException：调用方（视图模型/服务）只需要认一种「连不上」的异常类型，
            // 超时与拒绝的差别体现在中文消息里，而不是类型里。
            throw new IOException(
                $"连接 {Endpoint} 超时（{_settings.ConnectTimeout.TotalMilliseconds:F0} ms），请检查网关地址与网线/防火墙。",
                ex);
        }
        catch (SocketException ex)
        {
            client.Dispose();
            throw new IOException($"连接 {Endpoint} 失败：{ex.Message}", ex);
        }

        _client = client;
        _stream = client.GetStream();
    }

    public void Close()
    {
        _stream?.Dispose();
        _stream = null;

        _client?.Dispose();
        _client = null;
    }

    public void Send(byte[] frame)
    {
        NetworkStream stream = _stream ?? throw new InvalidOperationException("TCP 链路尚未打开，无法发送。");
        stream.Write(frame, 0, frame.Length);
        stream.Flush();
    }

    public byte[]? ReceiveFrame(TimeSpan timeout)
    {
        if (_stream is not { } stream)
        {
            return null;
        }

        DateTime deadline = DateTime.UtcNow + timeout;
        byte[] readBuffer = new byte[ReadBufferSize];

        try
        {
            while (true)
            {
                if (_scanner.TryReadFrame(out byte[] frame))
                {
                    return frame;
                }

                if (DateTime.UtcNow >= deadline)
                {
                    return null;
                }

                if (!stream.DataAvailable)
                {
                    Thread.Sleep(PollIntervalMilliseconds);
                    continue;
                }

                int count = stream.Read(readBuffer, 0, readBuffer.Length);
                if (count <= 0)
                {
                    // 对端主动关闭：收尾并让上层看到「无应答」，下一次 Send 会因链路已关而报错。
                    Close();
                    return null;
                }

                _scanner.Append(readBuffer.AsSpan(0, count));
            }
        }
        catch (IOException)
        {
            Close();
            return null;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    public void Dispose() => Close();
}
