using System.IO.Ports;

namespace Dlt645Master.App.Services;

/// <summary>链路类型：串口（RS485/RS232）· 网口（TCP 透明传输）。是否用真表由「数据源」开关决定，不属于链路。</summary>
public enum ConnectionMode
{
    /// <summary>真实串口。</summary>
    Serial,

    /// <summary>网口 TCP（通常对接串口服务器/网关）。</summary>
    Network,
}

/// <summary>
/// 一次连接的完整参数快照（界面装配 → 链路工厂的唯一输入，不可变）。
/// 两种链路共用一张表，只取各自用到的字段：串口用 <see cref="SerialPortName"/> 起的一组，
/// 网口用 <see cref="Host"/>/<see cref="NetworkPort"/>。好处是切换链路时已填的参数不丢。
/// </summary>
public sealed record ConnectionProfile
{
    public ConnectionMode Mode { get; init; } = ConnectionMode.Serial;

    // ---- 串口 ----

    public string SerialPortName { get; init; } = "COM1";

    public int BaudRate { get; init; } = 2400;

    public int DataBits { get; init; } = 8;

    public Parity Parity { get; init; } = Parity.Even;

    public StopBits StopBits { get; init; } = StopBits.One;

    // ---- 网口 ----

    public string Host { get; init; } = "192.168.1.100";

    public int NetworkPort { get; init; } = 502;

    /// <summary>单行端点描述，用于状态栏与标题栏徽标（如「串口 · COM3 2400-8E1」）。</summary>
    public string Describe() => Mode switch
    {
        ConnectionMode.Serial =>
            $"串口 · {SerialPortName} {BaudRate}-{DataBits}{ParityLetter(Parity)}{StopBitsLetter(StopBits)}",
        ConnectionMode.Network => $"网口 · {Host}:{NetworkPort}",
        _ => "未知连接方式",
    };

    /// <summary>校验位字母（规约/串口工具通用写法）：N 无 · E 偶 · O 奇 · M 标记 · S 空格。</summary>
    public static string ParityLetter(Parity parity) => parity switch
    {
        Parity.None => "N",
        Parity.Even => "E",
        Parity.Odd => "O",
        Parity.Mark => "M",
        Parity.Space => "S",
        _ => "?",
    };

    /// <summary>停止位写法：1 / 1.5 / 2。</summary>
    public static string StopBitsLetter(StopBits stopBits) => stopBits switch
    {
        StopBits.One => "1",
        StopBits.OnePointFive => "1.5",
        StopBits.Two => "2",
        _ => "?",
    };
}
