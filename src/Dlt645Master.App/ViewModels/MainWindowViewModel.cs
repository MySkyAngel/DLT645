using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Text;
using Dlt645Master.App.Configuration;
using Dlt645Master.App.Services;
using Dlt645Master.App.Simulation;
using Dlt645Master.Core.Configuration;
using Dlt645Master.Core.Models;
using Dlt645Master.Core.Protocol;
using Dlt645Master.Core.Services;
using Dlt645Master.Core.Transport;
using Dlt645Master.Transport.Simulation;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.Painting.Effects;
using Prism.Commands;
using Prism.Mvvm;
using SkiaSharp;

namespace Dlt645Master.App.ViewModels;

/// <summary>
/// 主窗口视图模型：把 <see cref="IMeterPollingService"/> 接到 WPF 绑定层。
/// 职责——维护连接/轮询状态机与五个命令、订阅服务三事件并经 <see cref="IUiDispatcher"/> 调度回界面线程、
/// 维护实时电参数集合（按 DI 去重就地更新）、报文监视集合（上限裁剪）与统计属性。
/// 地址/DI 一律显示序（高位在前），线序转换是 codec 内部的事，本层不碰。
/// </summary>
public sealed class MainWindowViewModel : BindableBase, IDisposable
{
    /// <summary>报文监视条目上限，超出后移除最旧。</summary>
    public const int MaxFrameLogEntries = 500;

    /// <summary>电压/电流趋势图滚动窗口点数：1 秒轮询 ≈ 最近 2 分钟。</summary>
    public const int MaxVoltagePoints = 120;

    /// <summary>趋势图滚动窗口点数（电压与电流共用同一窗口长度）。</summary>
    public const int MaxTrendPoints = MaxVoltagePoints;

    /// <summary>电压上限警戒值（V），图表画红色水平参考线。</summary>
    public const double VoltageAlarmLimit = 250;

    private static readonly TimeSpan ReadOnceTimeout = TimeSpan.FromMilliseconds(800);

    // ---- 图表配色（SkiaSharp 侧无法引用 WPF 资源字典，此处按 DarkTheme.xaml 令牌值镜像；相色遵循
    // 电力行业 A 黄 / B 绿 / C 红 惯例，警戒线用状态红 + 虚线与 C 相实线区分）----
    private static readonly SKColor PhaseAColor = SKColor.Parse("#EAB308");
    private static readonly SKColor PhaseBColor = SKColor.Parse("#16A34A");
    private static readonly SKColor PhaseCColor = SKColor.Parse("#F87171");
    private static readonly SKColor AlarmColor = SKColor.Parse("#DC2626");
    private static readonly SKColor AxisTextColor = SKColor.Parse("#9CA3AF");
    private static readonly SKColor SeparatorColor = SKColor.Parse("#374151");

    private readonly ITransport _transport;
    private readonly IMeterPollingService _service;
    private readonly IUiDispatcher _dispatcher;
    private readonly ISaveFileDialogService _saveFileDialog;

    /// <summary>读数记录缓冲（导出 CSV 的数据源）：追加在后台事件线程、快照在界面线程，自身线程安全。</summary>
    private readonly ReadingRecorder _readingRecorder = new();

    /// <summary>本机作为规约编解码器：仿真时用它把「自己回出去的应答帧」解成读数上卡片墙。</summary>
    private readonly IMeterProtocol _protocol = new Dlt645Protocol();

    public MainWindowViewModel(
        ITransport transport,
        IMeterPollingService service,
        IUiDispatcher dispatcher,
        ISaveFileDialogService saveFileDialog)
    {
        _transport = transport;
        _service = service;
        _dispatcher = dispatcher;
        _saveFileDialog = saveFileDialog;

        ConnectCommand = new DelegateCommand(ExecuteConnect, () => !IsConnected);
        DisconnectCommand = new DelegateCommand(ExecuteDisconnect, () => IsConnected);
        // 轮询/单次读取是主站行为：仿真时我们是服务端，没有可主动去问的对象，命令必须置灰。
        StartPollingCommand = new DelegateCommand(
            ExecuteStartPolling,
            () => IsConnected && !IsSimulatedSource && !IsPolling && HasSelectedDataItem);
        StopPollingCommand = new DelegateCommand(ExecuteStopPolling, () => IsPolling);
        ReadOnceCommand = new DelegateCommand(ExecuteReadOnce, () => IsConnected && !IsSimulatedSource && !IsPolling);
        RefreshSerialPortsCommand = new DelegateCommand(ExecuteRefreshSerialPorts, () => !IsConnected);
        // 分段选择用按钮 + 命令，而不是 RadioButton：同组 RadioButton 双向绑定时，WPF 的组互斥会在初始化
        // 阶段把「组内最后一个」误置为选中并回写视图模型（实测多次），按钮没有这种组状态，行为确定。
        SelectSerialModeCommand = new DelegateCommand(() => SelectedMode = ConnectionMode.Serial, () => IsConnectionConfigEditable);
        SelectNetworkModeCommand = new DelegateCommand(() => SelectedMode = ConnectionMode.Network, () => IsConnectionConfigEditable);
        SelectRealSourceCommand = new DelegateCommand(() => DataSource = DataSourceMode.Real, () => IsConnectionConfigEditable);
        SelectSimulatedSourceCommand = new DelegateCommand(() => DataSource = DataSourceMode.Simulated, () => IsConnectionConfigEditable);
        // 趋势量纲切换与连接状态无关：随时可切，只影响画哪三条线。
        SelectVoltageTrendCommand = new DelegateCommand(() => Trend = TrendKind.Voltage);
        SelectCurrentTrendCommand = new DelegateCommand(() => Trend = TrendKind.Current);
        // 导出命令的可执行条件只看缓冲是否非空——与连接/轮询状态无关，断开后仍可导出。
        ExportReadingsCommand = new DelegateCommand(ExecuteExportReadings, () => _readingRecorder.Count > 0);
        ExportFrameLogCommand = new DelegateCommand(ExecuteExportFrameLog, () => FrameLog.Count > 0);

        foreach (DataItemDefinition definition in DataItemCatalog.All)
        {
            var option = new DataItemOption(definition, isSelected: true);
            option.PropertyChanged += OnDataItemOptionChanged;
            DataItems.Add(option);
        }

        // 卡片墙增删时同步空状态文案的可见性（否则空墙提示只在首次绑定时算一次）。
        Readings.CollectionChanged += (_, _) =>
        {
            RaisePropertyChanged(nameof(IsReadingWallEmpty));
            RaisePropertyChanged(nameof(ReadingWallPlaceholder));
        };

        VoltageSeries =
        [
            CreateTrendLineSeries("A 相电压", _voltagePointsA, PhaseAColor, dashed: false),
            CreateTrendLineSeries("B 相电压", _voltagePointsB, PhaseBColor, dashed: false),
            CreateTrendLineSeries("C 相电压", _voltagePointsC, PhaseCColor, dashed: false),
        ];

        // 电流沿用相色（同一相 = 同一颜色，跨量纲也认得出），用虚线区分于电压实线。
        CurrentSeries =
        [
            CreateTrendLineSeries("A 相电流", _currentPointsA, PhaseAColor, dashed: true),
            CreateTrendLineSeries("B 相电流", _currentPointsB, PhaseBColor, dashed: true),
            CreateTrendLineSeries("C 相电流", _currentPointsC, PhaseCColor, dashed: true),
        ];

        VoltageXAxes =
        [
            // 滚动窗口的横轴是「最近 N 次采样」，绝对刻度无意义：labeler 返回空串（不受主题默认画笔影响）、
            // 关闭分隔线，只留一条干净的时间推进轴。
            new Axis
            {
                Labeler = _ => string.Empty,
                ShowSeparatorLines = false,
                SeparatorsPaint = null,
                TicksPaint = null,
                SubticksPaint = null,
            },
        ];

        VoltageYAxes =
        [
            // 固定量程 180~260V，250V 红色警戒线才有稳定的视觉位置；自定义分隔线让 250 刻度有标签。
            new Axis
            {
                MinLimit = 180,
                MaxLimit = 260,
                CustomSeparators = [180, 200, 220, 240, VoltageAlarmLimit, 260],
                LabelsPaint = new SolidColorPaint(AxisTextColor),
                SeparatorsPaint = new SolidColorPaint(SeparatorColor) { StrokeThickness = 1 },
                TextSize = 12,
            },
        ];

        CurrentYAxes =
        [
            // 自适应量程：现场电流可能 0.2A（空载）也可能 40A（满载），写死量程必然一头贴边。
            // 只锁下界 0，避免曲线沉到零轴以下造成「负电流」的误读。
            new Axis
            {
                MinLimit = 0,
                LabelsPaint = new SolidColorPaint(AxisTextColor),
                SeparatorsPaint = new SolidColorPaint(SeparatorColor) { StrokeThickness = 1 },
                TextSize = 12,
            },
        ];

        VoltageSections =
        [
            new RectangularSection
            {
                Yi = VoltageAlarmLimit,
                Yj = VoltageAlarmLimit,
                Stroke = new SolidColorPaint(AlarmColor)
                {
                    StrokeThickness = 2,
                    PathEffect = new DashEffect([8f, 6f]),
                },
            },
        ];

        _service.ReadCompleted += OnReadCompleted;
        _service.FrameTransferred += OnFrameTransferred;
        _service.StatisticsChanged += OnStatisticsChanged;

        // 启动即枚举一次串口，把本机可用端口填进「端口」下拉候选并给出行内提示（不改状态栏文案）。
        ExecuteRefreshSerialPorts();
    }

    /// <summary>
    /// 趋势线统一外观：细线、无点标记、不平滑、关动画（工业上位机风格 + 降刷新开销）。
    /// 电压用实线、电流用虚线——相色相同，靠线型区分量纲。
    /// </summary>
    private static LineSeries<double> CreateTrendLineSeries(
        string name, ObservableCollection<double> values, SKColor color, bool dashed) => new()
    {
        Name = name,
        Values = values,
        Stroke = dashed
            ? new SolidColorPaint(color) { StrokeThickness = 2, PathEffect = new DashEffect([6f, 4f]) }
            : new SolidColorPaint(color) { StrokeThickness = 2 },
        Fill = null,
        GeometrySize = 0,
        GeometryFill = null,
        GeometryStroke = null,
        LineSmoothness = 0,
        AnimationsSpeed = TimeSpan.Zero,
    };

    // ---- 绑定状态属性 ----

    private bool _isConnected;

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (SetProperty(ref _isConnected, value))
            {
                RaiseCommandStates();
            }
        }
    }

    private bool _isPolling;

    public bool IsPolling
    {
        get => _isPolling;
        private set
        {
            if (SetProperty(ref _isPolling, value))
            {
                RaiseCommandStates();
            }
        }
    }

    private string _meterAddressText = AppDefaults.SimulatedMeterAddress;

    /// <summary>目标电表地址（12 位十六进制，显示序）。默认值与仿真从站地址一致。</summary>
    public string MeterAddressText
    {
        get => _meterAddressText;
        set => SetProperty(ref _meterAddressText, value);
    }

    private string _statusMessage = "就绪";

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    // ---- 连接配置（链路只有串口 / 网口两种；用不用真表由「数据源」开关决定）----

    /// <summary>本机检测到的串口名，作为「端口」可编辑下拉的候选。</summary>
    public ObservableCollection<string> AvailableSerialPorts { get; } = [];

    private ConnectionMode _selectedMode = ConnectionMode.Serial;

    /// <summary>当前链路类型（串口 / 网口）。切换只影响界面显示与连接时造哪条链路，不动已打开的链路（连接期间配置整体禁用）。</summary>
    public ConnectionMode SelectedMode
    {
        get => _selectedMode;
        private set
        {
            if (!SetProperty(ref _selectedMode, value))
            {
                return;
            }

            RaisePropertyChanged(nameof(IsSerialMode));
            RaisePropertyChanged(nameof(IsNetworkMode));
            RaisePropertyChanged(nameof(IsNetworkHostEditable));
            RaisePropertyChanged(nameof(DataSourceHint));
            RaiseConnectionSummary();
        }
    }

    // 两个布尔量给 RadioButton 做双向绑定用（IsChecked 只能绑 bool）：置 true 表示选中该链路，置 false 忽略。
    public bool IsSerialMode
    {
        get => _selectedMode == ConnectionMode.Serial;
        set
        {
            if (value)
            {
                SelectedMode = ConnectionMode.Serial;
            }
        }
    }

    public bool IsNetworkMode
    {
        get => _selectedMode == ConnectionMode.Network;
        set
        {
            if (value)
            {
                SelectedMode = ConnectionMode.Network;
            }
        }
    }

    private string _serialPortName = "COM1";

    /// <summary>串口名（如 COM3）。允许手工输入，不限于枚举结果——虚拟串口/未上电的 USB 转 485 也能先配好。</summary>
    public string SerialPortName
    {
        get => _serialPortName;
        set
        {
            if (SetProperty(ref _serialPortName, value))
            {
                RaiseConnectionSummary();
            }
        }
    }

    private string _serialPortHint = string.Empty;

    /// <summary>「端口」下方的行内提示：已检测到哪些串口 / 未检测到请手工输入。</summary>
    public string SerialPortHint
    {
        get => _serialPortHint;
        private set => SetProperty(ref _serialPortHint, value);
    }

    private string _baudRateText = "2400";

    /// <summary>波特率。用文本承载而非下拉枚举，便于对接非标准速率（如 1200/4800/9600/19200）。</summary>
    public string BaudRateText
    {
        get => _baudRateText;
        set
        {
            if (SetProperty(ref _baudRateText, value))
            {
                RaiseConnectionSummary();
            }
        }
    }

    private string _frameFormatText = SerialFrameFormat.Default;

    /// <summary>帧格式简写「数据位+校验+停止位」，默认 8E1。</summary>
    public string FrameFormatText
    {
        get => _frameFormatText;
        set
        {
            if (SetProperty(ref _frameFormatText, value))
            {
                RaiseConnectionSummary();
            }
        }
    }

    private string _tcpHost = "192.168.1.100";

    /// <summary>网口目标地址（IP 或域名，通常指向串口服务器/网关）。</summary>
    public string TcpHost
    {
        get => _tcpHost;
        set
        {
            if (SetProperty(ref _tcpHost, value))
            {
                RaiseConnectionSummary();
            }
        }
    }

    private string _tcpPortText = "502";

    /// <summary>网口目标端口。文本承载以便逐字符输入时不触发非法值异常。</summary>
    public string TcpPortText
    {
        get => _tcpPortText;
        set
        {
            if (SetProperty(ref _tcpPortText, value))
            {
                RaiseConnectionSummary();
            }
        }
    }

    /// <summary>连接期间配置只读：不允许中途换端口/换模式（底层链路在 Open 时就已定死）。</summary>
    public bool IsConnectionConfigEditable => !IsConnected;

    // ---- 数据源 / 角色：真机（主站）· 仿真（从站）----
    // 串口/网口只决定「用哪种通道」，数据源决定「我们扮演谁」：
    //   真机 = 我们是主站，主动去连现场电表/串口服务器（配的是对方地址）；
    //   仿真 = 我们是从站，在本机守住一个串口或 TCP 端口对外应答（配的是我们自己的口/端口），
    //          别人（第三方 645 调试软件、另一台主站）来问就答，数据由内置仿真电表提供。

    private DataSourceMode _dataSource = DataSourceMode.Real;

    public DataSourceMode DataSource
    {
        get => _dataSource;
        private set
        {
            if (!SetProperty(ref _dataSource, value))
            {
                return;
            }

            RaisePropertyChanged(nameof(IsRealMeterSource));
            RaisePropertyChanged(nameof(IsSimulatedSource));
            RaisePropertyChanged(nameof(DataSourceHint));
            RaisePropertyChanged(nameof(ReadingWallPlaceholder));
            RaisePropertyChanged(nameof(IsNetworkHostEditable));
            RaisePropertyChanged(nameof(ConnectButtonText));
            RaisePropertyChanged(nameof(DisconnectButtonText));
            RaiseCommandStates();
            RaiseConnectionSummary();
        }
    }

    /// <summary>真机：我们是主站，直连现场电表/串口服务器。</summary>
    public bool IsRealMeterSource
    {
        get => _dataSource == DataSourceMode.Real;
        set
        {
            if (value)
            {
                DataSource = DataSourceMode.Real;
            }
        }
    }

    /// <summary>仿真：我们是从站，在本机串口/端口上扮演电表，对外应答别人的请求。</summary>
    public bool IsSimulatedSource
    {
        get => _dataSource == DataSourceMode.Simulated;
        set
        {
            if (value)
            {
                DataSource = DataSourceMode.Simulated;
            }
        }
    }

    /// <summary>真机 + 网口才需要填对方 IP；仿真 + 网口是本机监听，地址固定 0.0.0.0。</summary>
    public bool IsNetworkHostEditable => IsNetworkMode && !IsSimulatedSource;

    /// <summary>数据源说明行：切换后我们扮演谁、参数是填谁的，一句话说清。</summary>
    public string DataSourceHint => _dataSource switch
    {
        DataSourceMode.Simulated when IsNetworkMode =>
            "仿真：本机就是这个端口上的电表（监听 0.0.0.0），别人连本机 IP:端口来问就答；本机不主动外连。",
        DataSourceMode.Simulated =>
            $"仿真：本机占用串口 {(string.IsNullOrWhiteSpace(SerialPortName) ? "<未填>" : SerialPortName.Trim())} 扮演电表，外部主站从该口问就答；本机不主动外连。",
        _ => "真机：直连现场电表或串口服务器（配的是对方地址）。",
    };

    /// <summary>「连接」按钮在仿真下的语义是启动对外服务，文案跟着变，免得以为还要去连谁。</summary>
    public string ConnectButtonText => IsSimulatedSource ? "启动仿真" : "连接";

    public string DisconnectButtonText => IsSimulatedSource ? "停止仿真" : "断开";

    /// <summary>当前配置的一行摘要，实时跟随输入变化（标题栏徽标与左侧面板徽标共用）。</summary>
    public string ConnectionSummary
    {
        get
        {
            if (IsSimulatedSource)
            {
                return _selectedMode == ConnectionMode.Network
                    ? $"仿真 · 监听 0.0.0.0:{TcpPortText}"
                    : $"仿真 · {PortOrPlaceholder(SerialPortName)} {BaudRateText}-{FrameFormatText}";
            }

            return _selectedMode switch
            {
                ConnectionMode.Serial => $"串口 · {PortOrPlaceholder(SerialPortName)} {BaudRateText}-{FrameFormatText}",
                _ => $"网口 · {(string.IsNullOrWhiteSpace(TcpHost) ? "<未填>" : TcpHost.Trim())}:{TcpPortText}",
            };
        }
    }

    private static string PortOrPlaceholder(string? port)
        => string.IsNullOrWhiteSpace(port) ? "<未填>" : port.Trim();

    /// <summary>标题栏协议徽标：规约 + 当前连接配置。</summary>
    public string ProtocolBadge => $"DL/T645-2007 · {ConnectionSummary}";

    private void RaiseConnectionSummary()
    {
        RaisePropertyChanged(nameof(ConnectionSummary));
        RaisePropertyChanged(nameof(ProtocolBadge));
        RaisePropertyChanged(nameof(DataSourceHint));
    }

    // ---- 仿真从站：数据源 = 仿真时，它就是「我们这台电表」 ----

    /// <summary>仿真期间卡片墙刷新节拍（毫秒），与真机 1 秒轮询同频。</summary>
    public const int SimulationRefreshIntervalMs = 1000;

    private MeterSlaveServer? _slaveServer;

    /// <summary>
    /// 仿真运行期间「本机对外供数」的那份数据源，与从站共享同一个实例：
    /// 卡片墙显示的数值就是外部主站来问会拿到的数值，不是另开一份假数据。
    /// </summary>
    private IMeterDataSource? _simulationSource;

    /// <summary>仿真期间的卡片墙刷新定时器；停止仿真/释放时立刻收掉，避免回调打在已释放的集合上。</summary>
    private System.Threading.Timer? _simulationTicker;

    /// <summary>
    /// 是否让仿真自带定时刷新。默认开；单元测试置 false 后手工调 <see cref="PublishSimulationSnapshot"/>，
    /// 避免后台线程与断言竞争同一批集合。
    /// </summary>
    internal bool AutoRefreshSimulation { get; set; } = true;

    private string _simulationStatus = "未启动";

    /// <summary>仿真服务状态与对外应答计数；真机模式下恒为「未启动」。</summary>
    public string SimulationStatus
    {
        get => _simulationStatus;
        private set => SetProperty(ref _simulationStatus, value);
    }


    // ---- 统计属性（消费 StatisticsChanged 快照，不自己记账）----

    private long _txCount;

    public long TxCount
    {
        get => _txCount;
        private set => SetProperty(ref _txCount, value);
    }

    private long _rxCount;

    public long RxCount
    {
        get => _rxCount;
        private set => SetProperty(ref _rxCount, value);
    }

    private long _timeoutCount;

    public long TimeoutCount
    {
        get => _timeoutCount;
        private set => SetProperty(ref _timeoutCount, value);
    }

    private long _errorCount;

    public long ErrorCount
    {
        get => _errorCount;
        private set => SetProperty(ref _errorCount, value);
    }

    private double _lastRoundTripMs;

    public double LastRoundTripMs
    {
        get => _lastRoundTripMs;
        private set => SetProperty(ref _lastRoundTripMs, value);
    }

    // ---- 绑定集合 ----

    /// <summary>可勾选的数据项清单，来自 <see cref="DataItemCatalog"/>，默认全选。</summary>
    public ObservableCollection<DataItemOption> DataItems { get; } = [];

    /// <summary>实时电参数卡片墙，按 DataId 去重就地更新。</summary>
    public ObservableCollection<MeterDataItemViewModel> Readings { get; } = [];

    /// <summary>卡片墙是否还没有任何点位——空墙时显示一段引导文案，而不是一片黑。</summary>
    public bool IsReadingWallEmpty => Readings.Count == 0;

    /// <summary>空墙引导文案：按当前角色说明「为什么还没有点」。仿真时强调这些点就是对外提供的数据。</summary>
    public string ReadingWallPlaceholder => IsSimulatedSource
        ? "点「启动仿真」，本机就是这个端口上的电表。\n对外提供的电能/电压/电流等点位会实时显示在这里，外部主站来问时给的就是这些数。"
        : "点「启动轮询」或「单次读取」，从现场电表读回的电参数会显示在这里。";

    /// <summary>报文监视条目，上限 <see cref="MaxFrameLogEntries"/> 条，满则移除最旧。</summary>
    public ObservableCollection<FrameLogEntry> FrameLog { get; } = [];

    // ---- 三相电压趋势图（LiveCharts2）----
    // 三条曲线各挂一个 ObservableCollection<double> 滚动缓冲；缓冲只在 IUiDispatcher 调度后的界面线程上增删
    // （LiveCharts2 在 WPF 下从后台线程改序列数据会随机渲染异常甚至崩溃）。

    private readonly ObservableCollection<double> _voltagePointsA = [];
    private readonly ObservableCollection<double> _voltagePointsB = [];
    private readonly ObservableCollection<double> _voltagePointsC = [];

    /// <summary>三相电流滚动缓冲（与电压缓冲同窗口长度、同刷新节拍）。</summary>
    private readonly ObservableCollection<double> _currentPointsA = [];

    private readonly ObservableCollection<double> _currentPointsB = [];
    private readonly ObservableCollection<double> _currentPointsC = [];

    /// <summary>三条电压趋势线（A/B/C 相），绑定 CartesianChart.Series。</summary>
    public ObservableCollection<ISeries> VoltageSeries { get; }

    /// <summary>三条电流趋势线（A/B/C 相，虚线区分于电压实线）。</summary>
    public ObservableCollection<ISeries> CurrentSeries { get; }

    /// <summary>横轴：滚动采样序号，隐藏刻度。</summary>
    public Axis[] VoltageXAxes { get; }

    /// <summary>纵轴：固定量程 180~260V。</summary>
    public Axis[] VoltageYAxes { get; }

    /// <summary>电流纵轴：自适应量程（现场电流量级差异大，固定量程不是顶格就是贴底）。</summary>
    public Axis[] CurrentYAxes { get; }

    /// <summary>250V 上限警戒线（红色虚线水平参考线），绑定 CartesianChart.Sections。</summary>
    public RectangularSection[] VoltageSections { get; }

    /// <summary>电流图没有警戒线（不存在「电流上限」这种固定阈值）。</summary>
    public RectangularSection[] CurrentSections { get; } = [];

    /// <summary>三相电压是否一项都没勾选——为 true 时图表区显示空态提示（不报错）。</summary>
    public bool IsVoltageChartUnsubscribed => !DataItems.Any(option =>
        option.IsSelected && FindVoltageBuffer(option.Definition.DataId) is not null);

    /// <summary>三相电流是否一项都没勾选。</summary>
    public bool IsCurrentChartUnsubscribed => !DataItems.Any(option =>
        option.IsSelected && FindCurrentBuffer(option.Definition.DataId) is not null);

    // ---- 趋势图量纲切换：电压 ⇄ 电流（同一块画布、同一条时间轴）----

    private TrendKind _trend = TrendKind.Voltage;

    /// <summary>当前趋势图展示的物理量。</summary>
    public TrendKind Trend
    {
        get => _trend;
        private set
        {
            if (!SetProperty(ref _trend, value))
            {
                return;
            }

            RaisePropertyChanged(nameof(IsVoltageTrend));
            RaisePropertyChanged(nameof(IsCurrentTrend));
            RaisePropertyChanged(nameof(TrendSeries));
            RaisePropertyChanged(nameof(TrendYAxes));
            RaisePropertyChanged(nameof(TrendSections));
            RaisePropertyChanged(nameof(TrendTitle));
            RaisePropertyChanged(nameof(TrendLegendHint));
            RaisePropertyChanged(nameof(IsTrendChartUnsubscribed));
            RaisePropertyChanged(nameof(TrendEmptyHint));
        }
    }

    public bool IsVoltageTrend => _trend == TrendKind.Voltage;

    public bool IsCurrentTrend => _trend == TrendKind.Current;

    /// <summary>当前量纲对应的三条曲线。</summary>
    public ObservableCollection<ISeries> TrendSeries => IsVoltageTrend ? VoltageSeries : CurrentSeries;

    public Axis[] TrendYAxes => IsVoltageTrend ? VoltageYAxes : CurrentYAxes;

    public RectangularSection[] TrendSections => IsVoltageTrend ? VoltageSections : CurrentSections;

    public string TrendTitle => IsVoltageTrend
        ? $"三相电压趋势（最近 {MaxTrendPoints} 次采样）"
        : $"三相电流趋势（最近 {MaxTrendPoints} 次采样）";

    /// <summary>图例右侧的说明：电压标注警戒线，电流标注单位与量程自适应。</summary>
    public string TrendLegendHint => IsVoltageTrend
        ? "— — 250V 上限警戒线"
        : "A/B/C 相电流 · 单位 A · 量程自适应";

    public bool IsTrendChartUnsubscribed => IsVoltageTrend ? IsVoltageChartUnsubscribed : IsCurrentChartUnsubscribed;

    public string TrendEmptyHint => IsVoltageTrend
        ? "未订阅三相电压——请在左侧勾选 A/B/C 相电压数据项"
        : "未订阅三相电流——请在左侧勾选 A/B/C 相电流数据项";

    // ---- 命令 ----

    public DelegateCommand ConnectCommand { get; }

    public DelegateCommand DisconnectCommand { get; }

    public DelegateCommand StartPollingCommand { get; }

    public DelegateCommand StopPollingCommand { get; }

    public DelegateCommand ReadOnceCommand { get; }

    /// <summary>重新枚举本机串口（连接期间禁用）。</summary>
    public DelegateCommand RefreshSerialPortsCommand { get; }

    /// <summary>把链路切到串口（连接期间禁用）。</summary>
    public DelegateCommand SelectSerialModeCommand { get; }

    /// <summary>把链路切到网口（连接期间禁用）。</summary>
    public DelegateCommand SelectNetworkModeCommand { get; }

    /// <summary>把数据源切到真机（连接期间禁用）。</summary>
    public DelegateCommand SelectRealSourceCommand { get; }

    /// <summary>把数据源切到仿真（连接期间禁用）。</summary>
    public DelegateCommand SelectSimulatedSourceCommand { get; }

    /// <summary>趋势图切到三相电压。</summary>
    public DelegateCommand SelectVoltageTrendCommand { get; }

    /// <summary>趋势图切到三相电流。</summary>
    public DelegateCommand SelectCurrentTrendCommand { get; }

    public DelegateCommand ExportReadingsCommand { get; }

    public DelegateCommand ExportFrameLogCommand { get; }

    private bool HasSelectedDataItem => DataItems.Any(option => option.IsSelected);

    // ---- 命令实现（CanExecute 是第一道防线，命令体内仍 try/catch 兜底，不让异常打穿界面）----

    private void ExecuteConnect()
    {
        if (!TryBuildConnectionProfile(out ConnectionProfile profile))
        {
            return;
        }

        // 数据源 = 仿真：我们扮演电表，不连任何外部设备——「连接」在这里的含义是把服务端开起来。
        // 端口/串口由本机占用，别人连过来问就答；因此不走主站链路，也不产生主站读数。
        if (IsSimulatedSource)
        {
            if (TryStartSimulationSlave(profile))
            {
                IsConnected = true;
                StatusMessage = profile.Mode == ConnectionMode.Network
                    ? $"仿真已启动：本机在 0.0.0.0:{profile.NetworkPort} 扮演电表，等外部主站来问。"
                    : $"仿真已启动：本机占用串口 {profile.SerialPortName} 扮演电表，等外部主站来问。";
            }

            return;
        }

        try
        {
            // 装配方注入的是 TransportHost 时，按界面配置整条链路重建（串口/网口互换）；
            // 单元测试注入的固定替身不实现 ITransportHost，走原路径直接 Open。
            if (_transport is ITransportHost host)
            {
                host.Replace(() => AppTransportFactory.Create(profile));
            }

            _transport.Open();
            IsConnected = _transport.IsOpen;
            StatusMessage = IsConnected ? $"已连接：{profile.Describe()}" : "连接未成功（底层链路未打开）";
        }
        catch (Exception ex)
        {
            IsConnected = _transport.IsOpen;
            StatusMessage = $"连接失败：{ex.Message}";
        }
    }

    private void ExecuteDisconnect()
    {
        try
        {
            if (_service.IsPolling)
            {
                _service.Stop(); // Stop 幂等
                IsPolling = _service.IsPolling;
            }

            if (IsSimulatedSource)
            {
                // 仿真时主站侧链路从未打开，只需把对外服务收掉（端口/串口随之释放）。
                StopSimulationSlave();
                IsConnected = false;
                StatusMessage = "仿真已停止，端口/串口已释放。";
                return;
            }

            _transport.Close();
            IsConnected = _transport.IsOpen;
            StatusMessage = "已断开";
        }
        catch (Exception ex)
        {
            StatusMessage = $"断开异常：{ex.Message}";
        }
    }

    private void ExecuteStartPolling()
    {
        if (!TryBuildAddress(out byte[] address))
        {
            return;
        }

        IReadOnlyList<byte[]> dataIds = SelectedDataIds();
        if (dataIds.Count == 0)
        {
            StatusMessage = "请至少选择一个数据项后再启动轮询。";
            return;
        }

        try
        {
            _service.Start(new PollingOptions
            {
                MeterAddress = address,
                DataIds = dataIds,
            });
            IsPolling = _service.IsPolling;
            StatusMessage = "轮询已启动。";
        }
        catch (Exception ex)
        {
            IsPolling = _service.IsPolling;
            StatusMessage = $"启动轮询失败：{ex.Message}";
        }
    }

    private void ExecuteStopPolling()
    {
        try
        {
            _service.Stop();
            IsPolling = _service.IsPolling;
            StatusMessage = "轮询已停止。";
        }
        catch (Exception ex)
        {
            StatusMessage = $"停止轮询异常：{ex.Message}";
        }
    }

    private void ExecuteReadOnce()
    {
        if (!TryBuildAddress(out byte[] address))
        {
            return;
        }

        IReadOnlyList<byte[]> dataIds = SelectedDataIds();
        if (dataIds.Count == 0)
        {
            StatusMessage = "请至少选择一个数据项后再单次读取。";
            return;
        }

        try
        {
            MeterReadResult result = _service.ReadOnce(address, dataIds[0], ReadOnceTimeout);
            ApplyReadResult(result, DateTimeOffset.Now);
            StatusMessage = result.IsSuccess
                ? $"单次读取成功：{result.ItemName} = {result.Value} {result.Unit}"
                : $"单次读取失败：{result.ErrorMessage}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"单次读取异常：{ex.Message}";
        }
    }

    private void ExecuteExportReadings()
    {
        try
        {
            IReadOnlyList<ReadingRecord> records = _readingRecorder.Snapshot();
            string? path = _saveFileDialog.PromptSavePath(
                "CSV 文件 (*.csv)|*.csv",
                $"读数记录_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            if (path is null)
            {
                return; // 用户取消，不动状态栏
            }

            // UTF-8 必须带 BOM：无 BOM 的 UTF-8 在中文版 Excel 里直接打开会乱码。
            File.WriteAllText(path, ReadingCsvFormatter.Format(records), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            StatusMessage = $"已导出 {records.Count} 条读数记录：{path}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"导出读数失败：{ex.Message}";
        }
    }

    private void ExecuteExportFrameLog()
    {
        try
        {
            // FrameLog 只在界面线程增删，导出命令也在界面线程发起，直接拷贝即可。
            FrameLogEntry[] entries = [.. FrameLog];
            string? path = _saveFileDialog.PromptSavePath(
                "文本文件 (*.txt)|*.txt",
                $"报文日志_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
            if (path is null)
            {
                return;
            }

            File.WriteAllText(path, FrameLogFormatter.Format(entries), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            // 监视窗口封顶 500 条，导出的就是当前窗口内容——它是监视器不是黑匣子，提示里不掩饰。
            StatusMessage = $"已导出 {entries.Length} 条报文（监视窗口上限 {MaxFrameLogEntries} 条）：{path}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"导出报文失败：{ex.Message}";
        }
    }

    private bool TryBuildAddress(out byte[] address)
    {
        if (MeterAddressParser.TryParse(MeterAddressText, out address))
        {
            return true;
        }

        StatusMessage = $"电表地址非法，需 12 位十六进制（显示序）：{MeterAddressText}";
        return false;
    }

    /// <summary>
    /// 把界面上的文本参数解析成 <see cref="ConnectionProfile"/>；任何一项非法都在状态栏给出中文提示并整体失败
    /// （不做「先连上再报参数错」的半吊子处理）。
    /// </summary>
    private bool TryBuildConnectionProfile(out ConnectionProfile profile)
    {
        switch (_selectedMode)
        {
            case ConnectionMode.Network:
                if (!int.TryParse(TcpPortText?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int networkPort))
                {
                    profile = new ConnectionProfile();
                    StatusMessage = $"网口端口必须是整数（1~65535）：{TcpPortText}";
                    return false;
                }

                // 仿真 + 网口：我们是从站，地址固定为本机全零监听，界面不填对方 IP；端口就是我们对外提供的端口。
                string host = IsSimulatedSource ? "0.0.0.0" : TcpHost?.Trim() ?? string.Empty;

                profile = new ConnectionProfile
                {
                    Mode = ConnectionMode.Network,
                    Host = host,
                    NetworkPort = networkPort,
                };
                break;

            case ConnectionMode.Serial:
            default:
                if (!SerialFrameFormat.TryParse(FrameFormatText, out int dataBits, out Parity parity, out StopBits stopBits))
                {
                    profile = new ConnectionProfile();
                    StatusMessage = $"帧格式非法：{FrameFormatText}（应形如 8E1 = 8 数据位·偶校验·1 停止位）";
                    return false;
                }

                if (!int.TryParse(BaudRateText?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int baudRate))
                {
                    profile = new ConnectionProfile();
                    StatusMessage = $"波特率必须是整数（300~921600）：{BaudRateText}";
                    return false;
                }

                // 仿真 + 串口：我们就占这一个口扮演电表，不需要第二个口，也不需要虚拟串口对——
                // 外部主站（另一台电脑或第三方调试软件）从这根线上问过来即可。
                string masterPort = SerialPortName?.Trim() ?? string.Empty;

                profile = new ConnectionProfile
                {
                    Mode = ConnectionMode.Serial,
                    SerialPortName = masterPort,
                    BaudRate = baudRate,
                    DataBits = dataBits,
                    Parity = parity,
                    StopBits = stopBits,
                };
                break;
        }

        // 统一走工厂校验，保证「界面提示」与「真正造链路时的判定」用的是同一套规则。
        if (AppTransportFactory.Validate(profile) is { } error)
        {
            StatusMessage = error;
            return false;
        }

        return true;
    }

    /// <summary>
    /// 重新枚举串口。策略：候选列表全量刷新；当前端口不在列表里就切到第一个可用端口；
    /// 一个都没有时保留用户手填值，只给出行内提示（不覆盖状态栏）。
    /// </summary>
    private void ExecuteRefreshSerialPorts()
    {
        string[] ports;
        try
        {
            ports = SerialPort.GetPortNames()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(PortSortKey)
                .ThenBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex)
        {
            SerialPortHint = $"枚举串口失败：{ex.Message}";
            return;
        }

        AvailableSerialPorts.Clear();
        foreach (string port in ports)
        {
            AvailableSerialPorts.Add(port);
        }

        if (ports.Length == 0)
        {
            SerialPortHint = "未检测到串口设备，可直接在「端口」框手工输入（如 COM3）。";
            return;
        }

        SerialPortHint = $"已检测 {ports.Length} 个串口：{string.Join("、", ports)}";
        if (!ports.Contains(SerialPortName, StringComparer.OrdinalIgnoreCase))
        {
            SerialPortName = ports[0];
        }
    }

    /// <summary>串口排序键：按 COM 后缀数字排，避免 COM10 排在 COM2 前面。</summary>
    private static int PortSortKey(string portName)
        => portName.Length > 3 && int.TryParse(portName.AsSpan(3), NumberStyles.Integer, CultureInfo.InvariantCulture, out int index)
            ? index
            : int.MaxValue;

    // ---- 仿真从站：我们的角色就是「这台电表」，随「启动仿真 / 停止仿真」起停 ----

    /// <summary>
    /// 按当前配置把仿真从站开起来：网口 → 在本机端口上监听，等外部主站连过来；
    /// 串口 → 占用配置的那个串口，等总线上的主站来问。返回 false 表示没起来（状态栏已给原因）。
    /// </summary>
    private bool TryStartSimulationSlave(ConnectionProfile profile)
    {
        // 从站地址跟随界面上的电表地址：外部主站按哪个地址问，我们从站就按哪个地址答。
        if (!MeterAddressParser.TryParse(MeterAddressText, out byte[] address))
        {
            StatusMessage = $"电表地址非法，仿真从站无法据此应答：{MeterAddressText}";
            return false;
        }

        MeterSlaveServerSettings settings = profile.Mode == ConnectionMode.Network
            ? new MeterSlaveServerSettings
            {
                Kind = SimulatorServerKind.Tcp,
                ListenAddress = "0.0.0.0",
                ListenPort = profile.NetworkPort,
            }
            : new MeterSlaveServerSettings
            {
                Kind = SimulatorServerKind.Serial,
                SerialPortName = profile.SerialPortName,
                BaudRate = profile.BaudRate,
                DataBits = profile.DataBits,
                Parity = profile.Parity,
                StopBits = profile.StopBits,
            };

        try
        {
            // 从站与卡片墙共用同一份仿真源：界面上看到的点，就是外部主站问到时拿到的值。
            IMeterDataSource source = SimulatedTransportFactory.CreateDataSource();
            MeterSlaveServer server = new(SimulatedTransportFactory.CreateSlave(address, dataSource: source), settings);
            server.StateChanged += OnSimulationStateChanged;
            server.FrameServed += OnSlaveFrameServed;
            server.Start();

            _slaveServer = server;
            _simulationSource = source;
            // 报文监视按「本次对外应答会话」计数：上一轮的帧留着会让人误以为刚启动就被问了几十次。
            FrameLog.Clear();
            StartSimulationTicker();
            // 不必等外部主站来问：先把「本机对外提供的点位」铺上墙，操作者立刻能看到自己正在供什么数。
            PublishSimulationSnapshot();
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = IsNetworkMode
                ? $"仿真启动失败：{ex.Message}（端口 {profile.NetworkPort} 可能已被其它程序占用，换一个端口再试）"
                : $"仿真启动失败：{ex.Message}（串口可能正被其它程序占用）";
            return false;
        }
    }

    private void OnSimulationStateChanged(object? sender, EventArgs e) => _dispatcher.Post(RefreshSimulationStatus);

    /// <summary>
    /// 把「本机对外供数的当前值」铺到卡片墙：按勾选的数据项逐个取仿真源当前值，走正常读数链路
    /// （<see cref="ApplyReadResult"/>），所以数值精度、单位、分组、电压趋势与真机读数完全一致。
    /// 取消勾选的点会从墙上移除——勾选清单就是对外提供点位的清单。
    /// </summary>
    internal void PublishSimulationSnapshot()
    {
        if (_simulationSource is not { } source)
        {
            return;
        }

        DateTimeOffset now = DateTimeOffset.Now;
        foreach (DataItemOption option in DataItems)
        {
            byte[] dataId = option.Definition.DataId;
            if (!option.IsSelected)
            {
                MeterDataItemViewModel? stale = Readings.FirstOrDefault(reading => reading.DataId.SequenceEqual(dataId));
                if (stale is not null)
                {
                    Readings.Remove(stale);
                }

                continue;
            }

            if (!source.TryGetValue(dataId, out decimal value))
            {
                continue;
            }

            ApplyReadResult(
                new MeterReadResult
                {
                    IsSuccess = true,
                    DataId = dataId,
                    ItemName = option.Definition.Name,
                    Value = value,
                    Unit = option.Definition.Unit,
                },
                now);
        }

        RefreshSimulationStatus();
    }

    private void StartSimulationTicker()
    {
        StopSimulationTicker();
        if (!AutoRefreshSimulation)
        {
            return;
        }

        _simulationTicker = new System.Threading.Timer(
            _ => _dispatcher.Post(PublishSimulationSnapshot),
            state: null,
            dueTime: SimulationRefreshIntervalMs,
            period: SimulationRefreshIntervalMs);
    }

    private void StopSimulationTicker()
    {
        System.Threading.Timer? ticker = _simulationTicker;
        _simulationTicker = null;
        ticker?.Dispose();
    }

    /// <summary>
    /// 从站每应答一帧：写进报文监视（视角是「我们这台表」：收到 R / 回出 T），
    /// 再按应答帧解析出读数刷卡片墙——仿真时没有主站侧读数事件，这就是界面上唯一的数据来源。
    /// </summary>
    private void OnSlaveFrameServed(object? sender, SlaveFrameEventArgs e)
        => _dispatcher.Post(() =>
        {
            DateTimeOffset now = DateTimeOffset.Now;
            // 从站视角：收到的请求记为 Rx，我们回出去的应答记为 Tx（监视窗口里的「接收/发送」在此就是「收到问/答出去」）。
            AppendFrameLog(FrameDirection.Rx, e.Request, now);
            AppendFrameLog(FrameDirection.Tx, e.Response, now.AddMilliseconds(2));

            MeterReadResult result = _protocol.TryParseResponse(e.Response);
            if (result.IsSuccess)
            {
                ApplyReadResult(result, now);
            }

            RefreshSimulationStatus();
        });

    private void AppendFrameLog(FrameDirection direction, byte[] frame, DateTimeOffset timestamp)
    {
        FrameLog.Add(new FrameLogEntry(direction, frame, timestamp));
        while (FrameLog.Count > MaxFrameLogEntries)
        {
            FrameLog.RemoveAt(0);
        }

        ExportFrameLogCommand.RaiseCanExecuteChanged();
    }

    private void RefreshSimulationStatus()
    {
        if (_slaveServer is not { } server)
        {
            SimulationStatus = "未启动";
            return;
        }

        SimulationStatus = server.BoundPort > 0
            ? $"对外应答中 · 监听 0.0.0.0:{server.BoundPort} · 已接入 {server.ClientCount} 个主站 · 已应答 {server.ResponseCount} 帧 · 供数 {Readings.Count} 项"
            : $"对外应答中 · 串口 {SerialPortName} · 已应答 {server.ResponseCount} 帧 · 供数 {Readings.Count} 项";
    }

    private void StopSimulationSlave()
    {
        MeterSlaveServer? server = _slaveServer;
        _slaveServer = null;
        _simulationSource = null;
        StopSimulationTicker();
        SimulationStatus = "未启动";

        if (server is null)
        {
            return;
        }

        server.StateChanged -= OnSimulationStateChanged;
        server.FrameServed -= OnSlaveFrameServed;
        server.Dispose();
    }

    private IReadOnlyList<byte[]> SelectedDataIds()
        => DataItems.Where(option => option.IsSelected).Select(option => option.Definition.DataId).ToList();

    private void RaiseCommandStates()
    {
        ConnectCommand.RaiseCanExecuteChanged();
        DisconnectCommand.RaiseCanExecuteChanged();
        StartPollingCommand.RaiseCanExecuteChanged();
        StopPollingCommand.RaiseCanExecuteChanged();
        ReadOnceCommand.RaiseCanExecuteChanged();
        RefreshSerialPortsCommand.RaiseCanExecuteChanged();
        SelectSerialModeCommand.RaiseCanExecuteChanged();
        SelectNetworkModeCommand.RaiseCanExecuteChanged();
        SelectRealSourceCommand.RaiseCanExecuteChanged();
        SelectSimulatedSourceCommand.RaiseCanExecuteChanged();
        RaisePropertyChanged(nameof(IsConnectionConfigEditable));
    }

    private void OnDataItemOptionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DataItemOption.IsSelected))
        {
            RaiseCommandStates();
            RaisePropertyChanged(nameof(IsVoltageChartUnsubscribed));
            RaisePropertyChanged(nameof(IsCurrentChartUnsubscribed));
            RaisePropertyChanged(nameof(IsTrendChartUnsubscribed));
            RaisePropertyChanged(nameof(TrendEmptyHint));
        }
    }

    // ---- 服务事件（三处全部经 IUiDispatcher.Post 回界面线程）----

    private void OnReadCompleted(object? sender, MeterReadResultEventArgs e)
    {
        // 记录追加不涉及界面元素，直接留在后台事件线程（缓冲自身线程安全）；命令可用态刷新须回界面线程。
        _readingRecorder.Append(e.Result, e.Timestamp);
        _dispatcher.Post(() =>
        {
            ApplyReadResult(e.Result, e.Timestamp);
            ExportReadingsCommand.RaiseCanExecuteChanged();
        });
    }

    private void OnFrameTransferred(object? sender, FrameTransferredEventArgs e)
        => _dispatcher.Post(() =>
        {
            FrameLog.Add(new FrameLogEntry(e.Direction, e.Frame, e.Timestamp));
            while (FrameLog.Count > MaxFrameLogEntries)
            {
                FrameLog.RemoveAt(0);
            }

            ExportFrameLogCommand.RaiseCanExecuteChanged();
        });

    private void OnStatisticsChanged(object? sender, StatisticsChangedEventArgs e)
        => _dispatcher.Post(() =>
        {
            CommStatistics snapshot = e.Snapshot;
            TxCount = snapshot.TxFrameCount;
            RxCount = snapshot.RxFrameCount;
            TimeoutCount = snapshot.TimeoutCount;
            ErrorCount = snapshot.ErrorCount;
            LastRoundTripMs = snapshot.LastRoundTripMs;
        });

    /// <summary>
    /// 读取结果统一更新路径（轮询 ReadCompleted 与 ReadOnce 共用）。
    /// 带 DataId 的结果按 DataId 去重就地更新/新增卡片；无 DataId 的失败（超时/校验和错/异常应答无 DI）
    /// 无法对应到具体卡片，只反映到状态栏。
    /// </summary>
    private void ApplyReadResult(MeterReadResult result, DateTimeOffset timestamp)
    {
        if (result.DataId is not { } dataId)
        {
            if (!result.IsSuccess && result.ErrorMessage is { } message)
            {
                StatusMessage = $"读取失败：{message}";
            }

            return;
        }

        MeterDataItemViewModel? existing = Readings.FirstOrDefault(reading => reading.DataId.SequenceEqual(dataId));
        if (existing is null)
        {
            string itemName = result.ItemName ?? DataItemCatalog.Find(dataId)?.Name ?? HexFormat.Spaced(dataId);
            existing = new MeterDataItemViewModel(dataId, itemName);
            Readings.Add(existing);
        }

        existing.Update(result, timestamp);

        if (result.IsSuccess && result.Value is { } value)
        {
            AppendTrendPoint(dataId, value);
        }
    }

    /// <summary>
    /// 命中三相电压/电流 DI（显示序比对）时把值追加到对应滚动缓冲，超窗口裁掉最旧点。
    /// 两条量纲各存各的缓冲：切换按钮只换「画哪一组」，不会因为切过去而从空线重画。
    /// 本方法只会在 <see cref="ApplyReadResult"/>（已经 <see cref="IUiDispatcher"/> 调度到界面线程）内调用。
    /// </summary>
    private void AppendTrendPoint(byte[] dataId, decimal value)
    {
        if ((FindVoltageBuffer(dataId) ?? FindCurrentBuffer(dataId)) is not { } buffer)
        {
            return;
        }

        buffer.Add((double)value);
        while (buffer.Count > MaxTrendPoints)
        {
            buffer.RemoveAt(0);
        }
    }

    private ObservableCollection<double>? FindVoltageBuffer(byte[] dataId)
    {
        if (dataId.SequenceEqual(DataItemCatalog.VoltagePhaseA.DataId))
        {
            return _voltagePointsA;
        }

        if (dataId.SequenceEqual(DataItemCatalog.VoltagePhaseB.DataId))
        {
            return _voltagePointsB;
        }

        return dataId.SequenceEqual(DataItemCatalog.VoltagePhaseC.DataId) ? _voltagePointsC : null;
    }

    private ObservableCollection<double>? FindCurrentBuffer(byte[] dataId)
    {
        if (dataId.SequenceEqual(DataItemCatalog.CurrentPhaseA.DataId))
        {
            return _currentPointsA;
        }

        if (dataId.SequenceEqual(DataItemCatalog.CurrentPhaseB.DataId))
        {
            return _currentPointsB;
        }

        return dataId.SequenceEqual(DataItemCatalog.CurrentPhaseC.DataId) ? _currentPointsC : null;
    }

    public void Dispose()
    {
        _service.ReadCompleted -= OnReadCompleted;
        _service.FrameTransferred -= OnFrameTransferred;
        _service.StatisticsChanged -= OnStatisticsChanged;

        foreach (DataItemOption option in DataItems)
        {
            option.PropertyChanged -= OnDataItemOptionChanged;
        }

        StopSimulationSlave();

        _service.Dispose();
        _transport.Dispose();
    }
}
