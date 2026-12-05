using System.IO.Ports;
using Dlt645Master.App.Services;
using Dlt645Master.Core.Transport;
using Dlt645Master.Transport.Network;
using Dlt645Master.Transport.Serial;
using FluentAssertions;
using Xunit;

namespace Dlt645Master.App.Tests;

/// <summary>连接配置 → 链路的映射：两种链路各自造对类型，非法参数在造链路前就被拦下。</summary>
public class AppTransportFactoryTests
{
    [Fact]
    public void Create_SerialProfile_BuildsSerialPortTransport()
    {
        using ITransport transport = AppTransportFactory.Create(new ConnectionProfile
        {
            Mode = ConnectionMode.Serial,
            SerialPortName = "COM7",
            BaudRate = 9600,
            DataBits = 8,
            Parity = Parity.None,
            StopBits = StopBits.One,
        });

        transport.Should().BeOfType<SerialPortTransport>();
    }

    [Fact]
    public void Create_NetworkProfile_BuildsTcpTransportWithGivenEndpoint()
    {
        using ITransport transport = AppTransportFactory.Create(new ConnectionProfile
        {
            Mode = ConnectionMode.Network,
            Host = "10.0.0.9",
            NetworkPort = 4001,
        });

        transport.Should().BeOfType<TcpTransport>();
        ((TcpTransport)transport).Endpoint.Should().Be("10.0.0.9:4001");
    }

    [Theory]
    [InlineData(ConnectionMode.Serial, "", 2400, "串口名")]
    [InlineData(ConnectionMode.Serial, "COM3", 0, "波特率")]
    [InlineData(ConnectionMode.Network, "", 502, "网口地址")]
    [InlineData(ConnectionMode.Network, "10.0.0.9", 0, "网口端口")]
    public void Validate_InvalidProfile_ReturnsChineseHint(ConnectionMode mode, string hostOrPort, int baudOrPort, string expectedFragment)
    {
        ConnectionProfile profile = mode == ConnectionMode.Serial
            ? new ConnectionProfile { Mode = mode, SerialPortName = hostOrPort, BaudRate = baudOrPort }
            : new ConnectionProfile { Mode = mode, Host = hostOrPort, NetworkPort = baudOrPort };

        string? error = AppTransportFactory.Validate(profile);

        error.Should().NotBeNull();
        error.Should().Contain(expectedFragment);
    }

    [Fact]
    public void Create_InvalidProfile_ThrowsArgumentException()
    {
        ConnectionProfile profile = new() { Mode = ConnectionMode.Serial, SerialPortName = " " };

        Action act = () => AppTransportFactory.Create(profile);

        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(ConnectionMode.Serial, "串口 · COM3 2400-8E1")]
    [InlineData(ConnectionMode.Network, "网口 · 192.168.1.100:502")]
    public void Describe_ReflectsMode(ConnectionMode mode, string expected)
    {
        var profile = new ConnectionProfile
        {
            Mode = mode,
            SerialPortName = "COM3",
            BaudRate = 2400,
            DataBits = 8,
            Parity = Parity.Even,
            StopBits = StopBits.One,
            Host = "192.168.1.100",
            NetworkPort = 502,
        };

        profile.Describe().Should().Be(expected);
    }
}

