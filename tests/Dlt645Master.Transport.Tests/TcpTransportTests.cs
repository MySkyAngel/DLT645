using System.Net;
using System.Net.Sockets;
using Dlt645Master.Core.Protocol;
using Dlt645Master.Transport.Network;
using FluentAssertions;
using Xunit;

namespace Dlt645Master.Transport.Tests;

/// <summary>
/// 网口链路测试：用本机 TcpListener 起一个假「串口服务器」，验证透明转发、增量组帧与超时语义。
/// 只用 127.0.0.1 + 端口 0（系统分配），不依赖外网与真实设备。
/// </summary>
public class TcpTransportTests
{
    private readonly Dlt645Protocol _protocol = new();

    [Fact]
    public void RoundTrip_TwoFramesArrivingInOnePacket_AreSplitByScanner()
    {
        byte[] firstFrame = _protocol.BuildReadRequest(Dlt645Protocol.BroadcastAddress, [0x00, 0x01, 0x00, 0x00]);
        byte[] secondFrame = _protocol.BuildReadRequest(Dlt645Protocol.BroadcastAddress, [0x02, 0x01, 0x01, 0x00]);

        using var server = new FakeTcpServer(request =>
        {
            // 关键场景：两次应答粘在一个 TCP 报文里到达，链路层必须靠扫描器切成两帧。
            byte[] merged = [.. firstFrame, .. secondFrame];
            return merged;
        });

        using var transport = new TcpTransport(new TcpTransportSettings
        {
            Host = "127.0.0.1",
            Port = server.Port,
        });

        transport.Open();
        transport.IsOpen.Should().BeTrue();

        transport.Send(firstFrame);
        transport.ReceiveFrame(TimeSpan.FromSeconds(2)).Should().Equal(firstFrame);

        // 第二帧应仍在扫描器缓冲里，不需要服务端再发一次。
        transport.ReceiveFrame(TimeSpan.FromMilliseconds(200)).Should().Equal(secondFrame);
    }

    [Fact]
    public void ReceiveFrame_ServerSilent_TimesOutAndReturnsNull()
    {
        using var server = new FakeTcpServer(_ => []); // 收请求但不回任何字节
        using var transport = new TcpTransport(new TcpTransportSettings
        {
            Host = "127.0.0.1",
            Port = server.Port,
        });

        transport.Open();
        transport.Send([0x68, 0x16]);

        byte[]? frame = transport.ReceiveFrame(TimeSpan.FromMilliseconds(120));

        frame.Should().BeNull();
        transport.IsOpen.Should().BeTrue("单纯超时不应该被当成链路断开");
    }

    [Fact]
    public void Open_UnreachablePort_ThrowsInformativeException()
    {
        // 先占一个端口再释放，拿到一个「当前无人监听」的端口号。
        int closedPort;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            closedPort = ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        using var transport = new TcpTransport(new TcpTransportSettings
        {
            Host = "127.0.0.1",
            Port = closedPort,
            ConnectTimeout = TimeSpan.FromSeconds(1),
        });

        Action act = transport.Open;

        act.Should().Throw<IOException>().WithMessage("*127.0.0.1*");
        transport.IsOpen.Should().BeFalse();
    }

    [Theory]
    [InlineData("", 502)]
    [InlineData("   ", 502)]
    [InlineData("127.0.0.1", 0)]
    [InlineData("127.0.0.1", 70000)]
    public void Constructor_InvalidEndpoint_Throws(string host, int port)
    {
        Action act = () => _ = new TcpTransport(new TcpTransportSettings { Host = host, Port = port });

        act.Should().Throw<ArgumentException>();
    }

    /// <summary>
    /// 极简 TCP 服务端替身：单连接、收到请求就回固定字节，然后静默。
    /// 端口传 0 让系统分配，规避测试并行时的端口冲突。
    /// </summary>
    private sealed class FakeTcpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly Task _acceptTask;

        public FakeTcpServer(Func<byte[], byte[]> responder)
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;

            _acceptTask = Task.Run(async () =>
            {
                try
                {
                    using TcpClient client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    using NetworkStream stream = client.GetStream();
                    byte[] buffer = new byte[512];
                    int count = stream.Read(buffer, 0, buffer.Length);
                    byte[] response = responder(buffer.AsSpan(0, count).ToArray());
                    if (response.Length > 0)
                    {
                        stream.Write(response, 0, response.Length);
                        stream.Flush();
                    }

                    // 保持连接，让客户端继续等后续字节（模拟「有连接但暂时无应答」）。
                    await Task.Delay(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // 测试收尾阶段 listener 被 Dispose 会在这里冒出来，忽略即可。
                }
            });
        }

        public int Port { get; }

        public void Dispose()
        {
            _listener.Stop();
            try
            {
                _acceptTask.Wait(TimeSpan.FromSeconds(3));
            }
            catch (AggregateException)
            {
                // 同上，忽略收尾异常。
            }
        }
    }
}
