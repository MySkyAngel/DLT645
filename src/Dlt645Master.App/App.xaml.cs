using System.Windows;
using Dlt645Master.App.Services;
using Dlt645Master.App.Views;
using Dlt645Master.Core.Protocol;
using Dlt645Master.Core.Services;
using Dlt645Master.Core.Transport;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using Prism.Ioc;

namespace Dlt645Master.App;

public partial class App
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // LiveCharts2 全局初始化：深色主题（图例/提示等默认画笔随深色 HMI），须在首个图表渲染前执行一次。
        LiveCharts.Configure(config => config.AddDarkTheme());

        base.OnStartup(e);
    }

    protected override Window CreateShell()
    {
        return Container.Resolve<MainWindow>();
    }

    protected override void RegisterTypes(IContainerRegistry containerRegistry)
    {
        containerRegistry.RegisterSingleton<IMeterProtocol, Dlt645Protocol>();
        containerRegistry.RegisterSingleton<IUiDispatcher, WpfUiDispatcher>();
        containerRegistry.RegisterSingleton<ISaveFileDialogService, SaveFileDialogService>();
        containerRegistry.RegisterSingleton<IMeterPollingService, MeterPollingService>();

        // ITransport 注册为「可换链路宿主」：视图模型在每次「连接」时按界面配置
        // （串口 / 网口 / 仿真）整条重建底层链路，轮询服务始终拿到同一个 ITransport 实例，
        // 因此不需要在运行期换装配，也不需要给服务传入工厂。
        containerRegistry.RegisterSingleton<ITransport, TransportHost>();
    }
}
