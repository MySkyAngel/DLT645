using System.Net;
using System.Net.Sockets;
using Dlt645Master.App.Configuration;
using Dlt645Master.App.Services;
using Dlt645Master.App.Tests.Fakes;
using Dlt645Master.App.ViewModels;
using Dlt645Master.Core.Protocol;
using Dlt645Master.Core.Services;
using Dlt645Master.Core.Transport;
using FluentAssertions;
using Xunit;

namespace Dlt645Master.App.Tests;

/// <summary>
/// 连接配置在视图模型层面的行为：链路切换、数据源开关、配置摘要、参数校验短路，
/// 以及「按界面配置重建链路」。链路用真实 <see cref="TransportHost"/>（生产装配同款），
/// 因此覆盖了 Replace → Open 的真实路径。
/// </summary>
public class MainWindowViewModelConnectionTests
{
    private static (MainWindowViewModel Vm, TransportHost Host) CreateViewModel()
    {
        var host = new TransportHost();
        var service = new MeterPollingService(host, new Dlt645Protocol());
        var vm = new MainWindowViewModel(host, service, new SyncUiDispatcher(), new FakeSaveFileDialogService());
        return (vm, host);
    }

    /// <summary>临时占一个端口再放开，拿一个（大概率仍空闲的）端口给仿真从站监听。</summary>
    private static int GetFreeTcpPort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    [Fact]
    public void DefaultConfiguration_IsSerialModeAndRealMeterWithEditablePort()
    {
        var (vm, _) = CreateViewModel();
        using (vm)
        {
            vm.IsSerialMode.Should().BeTrue();
            vm.IsNetworkMode.Should().BeFalse();

            // 数据源默认真机，且界面不再有「仿真」这个链路选项。
            vm.IsRealMeterSource.Should().BeTrue();
            vm.IsSimulatedSource.Should().BeFalse();

            // 端口可改、波特率与帧格式就是规约常用默认值，不再是只读占位。
            vm.SerialPortName.Should().NotBeNullOrWhiteSpace();
            vm.BaudRateText.Should().Be("2400");
            vm.FrameFormatText.Should().Be("8E1");
            vm.IsConnectionConfigEditable.Should().BeTrue();
            vm.ProtocolBadge.Should().StartWith("DL/T645-2007 · 串口 ·");
        }
    }

    [Fact]
    public void SwitchingLinkMode_UpdatesSummaryAndModeFlags()
    {
        var (vm, _) = CreateViewModel();
        using (vm)
        {
            vm.IsNetworkMode = true;

            vm.IsSerialMode.Should().BeFalse();
            vm.IsNetworkMode.Should().BeTrue();
            vm.ConnectionSummary.Should().StartWith("网口 ·");

            vm.TcpHost = "10.1.2.3";
            vm.TcpPortText = "4001";
            vm.ConnectionSummary.Should().Be("网口 · 10.1.2.3:4001");

            // 数据源切到仿真：摘要变为「我们对外提供的端点」，链路类型仍是网口。
            vm.IsSimulatedSource = true;
            vm.ConnectionSummary.Should().Be("仿真 · 监听 0.0.0.0:4001");

            vm.IsRealMeterSource = true;
            vm.ConnectionSummary.Should().Be("网口 · 10.1.2.3:4001");
        }
    }

    [Fact]
    public void EditingSerialFields_IsReflectedInSummary()
    {
        var (vm, _) = CreateViewModel();
        using (vm)
        {
            vm.SerialPortName = "COM12";
            vm.BaudRateText = "9600";
            vm.FrameFormatText = "8N1";

            vm.ConnectionSummary.Should().Be("串口 · COM12 9600-8N1");
        }
    }

    [Fact]
    public void ConnectWithInvalidPortNumber_DoesNotReachTransportAndReportsHint()
    {
        var (vm, host) = CreateViewModel();
        using (vm)
        {
            vm.IsNetworkMode = true;
            vm.TcpPortText = "70000";

            vm.ConnectCommand.Execute();

            vm.IsConnected.Should().BeFalse();
            host.HasInnerTransport.Should().BeFalse("配置非法时不应装配任何链路");
            vm.StatusMessage.Should().Contain("网口端口");
        }
    }

    [Fact]
    public void ConnectWithInvalidFrameFormat_ReportsHint()
    {
        var (vm, _) = CreateViewModel();
        using (vm)
        {
            vm.FrameFormatText = "9X9";

            vm.ConnectCommand.Execute();

            vm.IsConnected.Should().BeFalse();
            vm.StatusMessage.Should().Contain("帧格式非法");
        }
    }


    [Fact]
    public void ConnectTwice_ReleasesPortOnStopAndCanRestart()
    {
        var (vm, _) = CreateViewModel();
        using (vm)
        {
            int port = GetFreeTcpPort();
            vm.IsNetworkMode = true;
            vm.IsSimulatedSource = true;
            vm.TcpPortText = port.ToString();

            vm.ConnectCommand.Execute(); // 仿真下 = 启动对外服务
            vm.IsConnected.Should().BeTrue($"状态：{vm.StatusMessage}");
            vm.StatusMessage.Should().Contain("仿真已启动");
            vm.IsConnectionConfigEditable.Should().BeFalse("服务运行期间配置应只读");

            vm.DisconnectCommand.Execute(); // 停止服务并释放端口
            vm.IsConnected.Should().BeFalse();
            vm.IsConnectionConfigEditable.Should().BeTrue();

            vm.ConnectCommand.Execute(); // 端口已释放，可再次启动同一配置
            vm.IsConnected.Should().BeTrue($"状态：{vm.StatusMessage}");
        }
    }
}

