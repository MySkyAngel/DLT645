using System.Net;
using System.Net.Sockets;
using Dlt645Master.App.Configuration;
using Dlt645Master.App.Services;
using Dlt645Master.App.Tests.Fakes;
using Dlt645Master.App.ViewModels;
using Dlt645Master.Core.Configuration;
using Dlt645Master.Core.Models;
using Dlt645Master.Core.Protocol;
using Dlt645Master.Core.Services;
using Dlt645Master.Core.Transport;
using Dlt645Master.Transport.Network;
using FluentAssertions;
using Xunit;

namespace Dlt645Master.App.Tests;

/// <summary>
/// 「数据源 = 仿真」= 我们扮演电表对外应答（服务端），不是「主站连自己」：
/// 启动后端口由本机占用、外部主站连进来问就能拿到数据；停止后端口释放。
/// 真机则是我们主动去连别人（主站）。
/// </summary>
public class MainWindowViewModelSimulationSourceTests
{
    private static MainWindowViewModel CreateViewModel()
    {
        var host = new TransportHost();
        var service = new MeterPollingService(host, new Dlt645Protocol());
        return new MainWindowViewModel(host, service, new SyncUiDispatcher(), new FakeSaveFileDialogService())
        {
            // 定时刷新由用例手工触发：后台线程按 1 秒节拍改集合会让断言不确定。
            AutoRefreshSimulation = false,
        };
    }

    private static int GetFreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    /// <summary>模拟一个外部主站：用生产同款 TCP 链路 + 真规约问一帧正向有功总电能。</summary>
    private static MeterReadResult AskTotalEnergy(int port, string meterAddress)
    {
        // 界面上的电表地址是「显示序」，BuildReadRequest 也按显示序收（内部再转传输序），不要重复反转。
        MeterAddressParser.TryParse(meterAddress, out byte[] address).Should().BeTrue();

        using var master = new TcpTransport(new TcpTransportSettings
        {
            Host = "127.0.0.1",
            Port = port,
        });

        master.Open();
        var protocol = new Dlt645Protocol();
        byte[] request = protocol.BuildReadRequest(address, DataItemCatalog.ForwardActiveEnergy.DataId);
        master.Send(request);
        byte[]? response = master.ReceiveFrame(TimeSpan.FromSeconds(3));
        response.Should().NotBeNull("仿真从站应在 3 秒内应答");
        return protocol.TryParseResponse(response!);
    }

    [Fact]
    public void DefaultState_IsRealSourceAndMasterRole()
    {
        using MainWindowViewModel vm = CreateViewModel();

        vm.IsRealMeterSource.Should().BeTrue();
        vm.SimulationStatus.Should().Be("未启动");
        vm.ConnectButtonText.Should().Be("连接", "真机是主站，按钮语义就是连接");
        vm.DataSourceHint.Should().Contain("真机");
    }

    [Fact]
    public void SimulatedSource_ExplainsWeAreTheMeterNotTheMaster()
    {
        using MainWindowViewModel vm = CreateViewModel();

        vm.IsSimulatedSource = true;
        vm.IsNetworkMode = true;
        vm.DataSourceHint.Should().Contain("监听 0.0.0.0").And.Contain("别人");
        vm.ConnectButtonText.Should().Be("启动仿真");
        vm.DisconnectButtonText.Should().Be("停止仿真");
        vm.ConnectionSummary.Should().StartWith("仿真 · 监听 0.0.0.0:");

        vm.IsSerialMode = true;
        vm.DataSourceHint.Should().Contain("扮演电表");
        vm.ConnectionSummary.Should().StartWith("仿真 · ");
    }

    [Fact]
    public void SimulatedSerialSource_UsesTheSameSinglePortAsTheMeter()
    {
        // 仿真占的就是界面上那一个串口，不再要求第二个口/虚拟串口对。
        using MainWindowViewModel vm = CreateViewModel();
        vm.SerialPortName = "COM9";
        vm.IsSimulatedSource = true;

        vm.ConnectButtonText.Should().Be("启动仿真");
        vm.ConnectionSummary.Should().Be("仿真 · COM9 2400-8E1");
    }

    [Fact]
    public void SimulatedNetworkSource_StartsServerAndReleasesPortOnStop()
    {
        int port = GetFreePort();
        using MainWindowViewModel vm = CreateViewModel();
        vm.IsNetworkMode = true;
        vm.IsSimulatedSource = true;
        vm.TcpPortText = port.ToString();
        vm.MeterAddressText = AppDefaults.SimulatedMeterAddress;

        vm.ConnectCommand.Execute();

        vm.IsConnected.Should().BeTrue($"状态：{vm.StatusMessage}");
        vm.StatusMessage.Should().Contain("仿真已启动");
        vm.SimulationStatus.Should().Contain("对外应答中");
        vm.StartPollingCommand.CanExecute().Should().BeFalse("仿真时我们是服务端，没有可主动去问的对象");

        vm.DisconnectCommand.Execute();

        vm.IsConnected.Should().BeFalse();
        vm.SimulationStatus.Should().Be("未启动");

        // 端口真的释放了：能立刻重新监听同一端口。
        var probe = new TcpListener(IPAddress.Any, port);
        probe.Start();
        probe.Stop();
    }

    [Fact]
    public void SimulatedNetworkSource_AnswersExternalMasterAndFillsCards()
    {
        int port = GetFreePort();
        using MainWindowViewModel vm = CreateViewModel();
        vm.IsNetworkMode = true;
        vm.IsSimulatedSource = true;
        vm.TcpPortText = port.ToString();
        vm.MeterAddressText = AppDefaults.SimulatedMeterAddress;

        vm.ConnectCommand.Execute();
        vm.IsConnected.Should().BeTrue($"状态：{vm.StatusMessage}");

        // 外部主站（独立的 TcpTransport，不是本视图模型的链路）来问一帧。
        MeterReadResult result = AskTotalEnergy(port, AppDefaults.SimulatedMeterAddress);
        result.IsSuccess.Should().BeTrue($"外部主站应拿到应答，实际：{result.ErrorMessage}");

        // 界面把它当成「我们对外提供的数据」：进报文监视，并刷到卡片墙。
        SpinWait.SpinUntil(() => vm.Readings.Count > 0, TimeSpan.FromSeconds(3))
            .Should().BeTrue("仿真时应答数据要上卡片墙");
        vm.FrameLog.Should().NotBeEmpty("请求/应答都要进报文监视");
        vm.SimulationStatus.Should().Contain("已应答 1 帧");

        vm.DisconnectCommand.Execute();
    }

    [Fact]
    public void SimulatedNetworkSource_WhenPortAlreadyInUse_ReportsFailureAndStaysStopped()
    {
        int port = GetFreePort();
        var squatter = new TcpListener(IPAddress.Any, port);
        squatter.Start();
        try
        {
            using MainWindowViewModel vm = CreateViewModel();
            vm.IsNetworkMode = true;
            vm.IsSimulatedSource = true;
            vm.TcpPortText = port.ToString();

            vm.ConnectCommand.Execute();

            vm.IsConnected.Should().BeFalse();
            vm.StatusMessage.Should().Contain("仿真启动失败").And.Contain("端口");
            vm.SimulationStatus.Should().Be("未启动");
        }
        finally
        {
            squatter.Stop();
        }
    }

    [Fact]
    public void RealSource_DoesNotTouchSimulationServer()
    {
        using MainWindowViewModel vm = CreateViewModel();
        vm.IsNetworkMode = true;
        vm.TcpHost = "127.0.0.1";
        vm.TcpPortText = GetFreePort().ToString();

        vm.ConnectCommand.Execute();

        vm.StatusMessage.Should().NotContain("仿真");
        vm.SimulationStatus.Should().Be("未启动");
        vm.DisconnectCommand.Execute();
    }

    [Fact]
    public void Dispose_WhileSimulationRunning_StopsServerWithoutThrowing()
    {
        var vm = CreateViewModel();
        vm.IsNetworkMode = true;
        vm.IsSimulatedSource = true;
        vm.TcpPortText = GetFreePort().ToString();
        vm.ConnectCommand.Execute();
        vm.IsConnected.Should().BeTrue();

        vm.Dispose();

        vm.SimulationStatus.Should().Be("未启动");
    }

    // ---- 仿真点位：不等主站来问，本机自己把「对外提供的数据」摆上墙 ----

    [Fact]
    public void SimulatedSource_PublishesItsOwnDataPointsWithoutAnyMaster()
    {
        using MainWindowViewModel vm = CreateViewModel();
        vm.IsRealMeterSource.Should().BeTrue();
        vm.Readings.Should().BeEmpty();
        vm.IsReadingWallEmpty.Should().BeTrue();
        vm.ReadingWallPlaceholder.Should().Contain("启动轮询", "真机空墙要先告诉用户去点轮询");

        vm.IsNetworkMode = true;
        vm.IsSimulatedSource = true;
        vm.TcpPortText = GetFreePort().ToString();
        vm.ReadingWallPlaceholder.Should().Contain("启动仿真", "切到仿真后空墙文案要换成服务端口径");

        vm.ConnectCommand.Execute();
        vm.IsConnected.Should().BeTrue($"状态：{vm.StatusMessage}");

        // 关键：一台主站都没接入，卡片墙也已经摆满——仿真时这些点就是我们对外供的数。
        vm.IsReadingWallEmpty.Should().BeFalse("启动仿真后就该看到本机对外提供的点位");
        vm.Readings.Should().HaveCount(vm.DataItems.Count(option => option.IsSelected));

        MeterDataItemViewModel energy = vm.Readings.Single(reading =>
            reading.DataId.SequenceEqual(DataItemCatalog.ForwardActiveEnergy.DataId));
        energy.ItemName.Should().Be(DataItemCatalog.ForwardActiveEnergy.Name);
        energy.IsSuccess.Should().BeTrue();
        energy.Value.Should().BePositive();
        energy.Unit.Should().Be(DataItemCatalog.ForwardActiveEnergy.Unit);

        MeterDataItemViewModel voltage = vm.Readings.Single(reading =>
            reading.DataId.SequenceEqual(DataItemCatalog.VoltagePhaseA.DataId));
        voltage.Value.Should().BeInRange(209m, 235m, "电压点位必须落在电网合理区间，不能是随机噪声");

        vm.SimulationStatus.Should().Contain("供数");
        vm.FrameLog.Should().BeEmpty("还没人问，报文监视不该有帧");

        vm.DisconnectCommand.Execute();
    }

    [Fact]
    public void SimulatedSource_RestartStartsFromCleanFrameLog()
    {
        int port = GetFreePort();
        using MainWindowViewModel vm = CreateViewModel();
        vm.IsNetworkMode = true;
        vm.IsSimulatedSource = true;
        vm.TcpPortText = port.ToString();
        vm.ConnectCommand.Execute();

        AskTotalEnergy(port, AppDefaults.SimulatedMeterAddress).IsSuccess.Should().BeTrue();
        SpinWait.SpinUntil(() => vm.FrameLog.Count > 0, TimeSpan.FromSeconds(3)).Should().BeTrue();
        vm.DisconnectCommand.Execute();

        // 重新启动仿真：报文监视是「本次会话」的账，不带上一次的历史。
        vm.ConnectCommand.Execute();
        vm.FrameLog.Should().BeEmpty("新一轮仿真从 0 帧开始");
        vm.SimulationStatus.Should().Contain("已应答 0 帧");
        vm.DisconnectCommand.Execute();
    }

    [Fact]
    public void SimulatedSource_RefreshesPointsOnEachTick()
    {
        using MainWindowViewModel vm = CreateViewModel();
        vm.IsNetworkMode = true;
        vm.IsSimulatedSource = true;
        vm.TcpPortText = GetFreePort().ToString();
        vm.ConnectCommand.Execute();

        MeterDataItemViewModel energy = vm.Readings.Single(reading =>
            reading.DataId.SequenceEqual(DataItemCatalog.ForwardActiveEnergy.DataId));
        decimal firstEnergy = energy.Value!.Value;
        DateTimeOffset firstStamp = energy.UpdateTime!.Value;

        // 模拟一次定时节拍：电能只增不减（走字），更新时间前移。
        Thread.Sleep(20);
        vm.PublishSimulationSnapshot();

        energy.Value.Should().BeGreaterThan(firstEnergy, "电能点位要像真表一样走字");
        energy.UpdateTime.Should().BeAfter(firstStamp);

        vm.DisconnectCommand.Execute();
    }

    [Fact]
    public void SimulatedSource_UncheckedItemDisappearsFromWall()
    {
        using MainWindowViewModel vm = CreateViewModel();
        vm.IsNetworkMode = true;
        vm.IsSimulatedSource = true;
        vm.TcpPortText = GetFreePort().ToString();
        vm.ConnectCommand.Execute();

        DataItemOption frequency = vm.DataItems.Single(option =>
            option.Definition.DataId.SequenceEqual(DataItemCatalog.GridFrequency.DataId));
        vm.Readings.Should().Contain(reading => reading.DataId.SequenceEqual(frequency.Definition.DataId));

        // 取消勾选 = 不再对外提供这个点，下一次节拍就该从墙上消失。
        frequency.IsSelected = false;
        vm.PublishSimulationSnapshot();

        vm.Readings.Should().NotContain(reading => reading.DataId.SequenceEqual(frequency.Definition.DataId));
        vm.DisconnectCommand.Execute();
    }

    [Fact]
    public void SimulatedSource_DataVisibleOnWallMatchesWhatMasterReceives()
    {
        int port = GetFreePort();
        using MainWindowViewModel vm = CreateViewModel();
        vm.IsNetworkMode = true;
        vm.IsSimulatedSource = true;
        vm.TcpPortText = port.ToString();
        vm.ConnectCommand.Execute();

        MeterReadResult fromMaster = AskTotalEnergy(port, AppDefaults.SimulatedMeterAddress);
        fromMaster.IsSuccess.Should().BeTrue($"外部主站应拿到应答，实际：{fromMaster.ErrorMessage}");

        // 外部主站拿到的值必须和卡片墙上「我方供数」一致（同一个仿真源、同一条解析链路）。
        SpinWait.SpinUntil(
                () => vm.Readings.FirstOrDefault(reading =>
                    reading.DataId.SequenceEqual(DataItemCatalog.ForwardActiveEnergy.DataId))?.Value == fromMaster.Value,
                TimeSpan.FromSeconds(3))
            .Should().BeTrue("墙上显示的就是外部主站问到的数");

        vm.DisconnectCommand.Execute();
    }
}


