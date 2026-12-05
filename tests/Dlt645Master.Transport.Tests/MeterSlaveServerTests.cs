using System.Net;
using System.Net.Sockets;
using Dlt645Master.Core.Configuration;
using Dlt645Master.Core.Models;
using Dlt645Master.Core.Protocol;
using Dlt645Master.Transport.Network;
using Dlt645Master.Transport.Simulation;
using FluentAssertions;
using Xunit;

namespace Dlt645Master.Transport.Tests;

/// <summary>
/// 仿真从站「挂到真实链路上」的端到端测试：从站监听 TCP → 真实 <see cref="TcpTransport"/> 连上去 → 规约解析。
/// 这条用例覆盖的正是「无真表也能测串口/网口链路」的承诺。
/// </summary>
public class MeterSlaveServerTests
{
    private readonly Dlt645Protocol _protocol = new();

    // 从站地址（显示序）：与 App 默认仿真地址一致，便于主站/从站两侧对照。
    private static readonly byte[] SlaveAddress = Dlt645FrameCodec.ReverseBytes([0x01, 0x72, 0x00, 0x72, 0x00, 0x00]);

    [Fact]
    public void TcpServer_RealSocketRoundTrip_ReturnsExpectedValue()
    {
        var slave = new Dlt645MeterSlave(
            SlaveAddress,
            new FixedMeterDataSource().Set(DataItemCatalog.ForwardActiveEnergy.DataId, 5.55m));

        using var server = new MeterSlaveServer(slave, new MeterSlaveServerSettings
        {
            Kind = SimulatorServerKind.Tcp,
            ListenAddress = "127.0.0.1",
            ListenPort = 0, // 系统分配，规避固定端口冲突
        });

        server.Start();
        server.IsRunning.Should().BeTrue();
        server.BoundPort.Should().BeGreaterThan(0);

        using var master = new TcpTransport(new TcpTransportSettings
        {
            Host = "127.0.0.1",
            Port = server.BoundPort,
        });

        master.Open();
        master.Send(_protocol.BuildReadRequest(SlaveAddress, DataItemCatalog.ForwardActiveEnergy.DataId));

        byte[]? responseFrame = master.ReceiveFrame(TimeSpan.FromSeconds(3));

        responseFrame.Should().NotBeNull();
        MeterReadResult result = _protocol.TryParseResponse(responseFrame!);
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(5.55m);
        result.ItemName.Should().Be(DataItemCatalog.ForwardActiveEnergy.Name);

        SpinWait.SpinUntil(() => server.ResponseCount >= 1, TimeSpan.FromSeconds(2))
            .Should().BeTrue("从站应记下已应答的帧数");
    }

    [Fact]
    public void TcpServer_SecondPollingOnSameConnection_KeepsAnswering()
    {
        var slave = new Dlt645MeterSlave(
            SlaveAddress,
            new FixedMeterDataSource()
                .Set(DataItemCatalog.VoltagePhaseA.DataId, 221.3m)
                .Set(DataItemCatalog.GridFrequency.DataId, 50.01m));

        using var server = new MeterSlaveServer(slave, new MeterSlaveServerSettings { ListenPort = 0, ListenAddress = "127.0.0.1" });
        server.Start();

        using var master = new TcpTransport(new TcpTransportSettings { Host = "127.0.0.1", Port = server.BoundPort });
        master.Open();

        master.Send(_protocol.BuildReadRequest(SlaveAddress, DataItemCatalog.VoltagePhaseA.DataId));
        _protocol.TryParseResponse(master.ReceiveFrame(TimeSpan.FromSeconds(3))!).Value.Should().Be(221.3m);

        master.Send(_protocol.BuildReadRequest(SlaveAddress, DataItemCatalog.GridFrequency.DataId));
        _protocol.TryParseResponse(master.ReceiveFrame(TimeSpan.FromSeconds(3))!).Value.Should().Be(50.01m);

        server.ResponseCount.Should().Be(2);
    }

    [Fact]
    public void TcpServer_AddressMismatch_StaysSilentAndMasterTimesOut()
    {
        var slave = new Dlt645MeterSlave(SlaveAddress, new FixedMeterDataSource());
        using var server = new MeterSlaveServer(slave, new MeterSlaveServerSettings { ListenPort = 0, ListenAddress = "127.0.0.1" });
        server.Start();

        using var master = new TcpTransport(new TcpTransportSettings { Host = "127.0.0.1", Port = server.BoundPort });
        master.Open();

        byte[] otherAddress = Dlt645FrameCodec.ReverseBytes([0x02, 0x72, 0x00, 0x72, 0x00, 0x00]);
        master.Send(_protocol.BuildReadRequest(otherAddress, DataItemCatalog.ForwardActiveEnergy.DataId));

        master.ReceiveFrame(TimeSpan.FromMilliseconds(300)).Should().BeNull();
        server.ResponseCount.Should().Be(0);
    }

    [Fact]
    public void Start_Twice_Throws()
    {
        var slave = new Dlt645MeterSlave(SlaveAddress, new FixedMeterDataSource());
        using var server = new MeterSlaveServer(slave, new MeterSlaveServerSettings { ListenPort = 0, ListenAddress = "127.0.0.1" });
        server.Start();

        server.Invoking(s => s.Start()).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Stop_IsIdempotent_AndReleasesPort()
    {
        var slave = new Dlt645MeterSlave(SlaveAddress, new FixedMeterDataSource());
        using var server = new MeterSlaveServer(slave, new MeterSlaveServerSettings { ListenPort = 0, ListenAddress = "127.0.0.1" });
        server.Start();
        int port = server.BoundPort;

        server.Stop();
        server.IsRunning.Should().BeFalse();
        server.Invoking(s => s.Stop()).Should().NotThrow();

        // 端口已释放：可以再次绑定同一端口。
        using var second = new MeterSlaveServer(slave, new MeterSlaveServerSettings { ListenPort = port, ListenAddress = "127.0.0.1" });
        second.Invoking(s => s.Start()).Should().NotThrow();
    }

    [Fact]
    public void Start_InvalidListenAddress_Throws()
    {
        var slave = new Dlt645MeterSlave(SlaveAddress, new FixedMeterDataSource());
        using var server = new MeterSlaveServer(slave, new MeterSlaveServerSettings { ListenAddress = "不是IP", ListenPort = 502 });

        server.Invoking(s => s.Start()).Should().Throw<ArgumentException>();
        server.IsRunning.Should().BeFalse();
    }

    [Fact]
    public void Start_PortAlreadyInUse_ThrowsIOException()
    {
        var occupied = new TcpListener(IPAddress.Loopback, 0);
        occupied.Start();
        int port = ((IPEndPoint)occupied.LocalEndpoint).Port;

        try
        {
            var slave = new Dlt645MeterSlave(SlaveAddress, new FixedMeterDataSource());
            using var server = new MeterSlaveServer(slave, new MeterSlaveServerSettings { ListenAddress = "127.0.0.1", ListenPort = port });

            server.Invoking(s => s.Start()).Should().Throw<IOException>().WithMessage("*监听失败*");
            server.IsRunning.Should().BeFalse();
        }
        finally
        {
            occupied.Stop();
        }
    }
}
