using System.IO.Ports;
using System.Net;

namespace Dlt645Master.Transport.Simulation;

/// <summary>仿真从站对外提供服务的链路类型。</summary>
public enum SimulatorServerKind
{
    /// <summary>TCP 监听：等主站/调试工具连进来。</summary>
    Tcp,

    /// <summary>串口应答：占一个串口（通常配虚拟串口对 com0com 与主站对接）。</summary>
    Serial,
}

/// <summary>
/// 仿真从站服务参数。与主站的连接参数刻意分开：既可以让本机主站连 127.0.0.1 自测，
/// 也可以用「主站占 COM3、从站占 COM5」的虚拟串口对做双端联调。
/// </summary>
public sealed class MeterSlaveServerSettings
{
    public SimulatorServerKind Kind { get; init; } = SimulatorServerKind.Tcp;

    /// <summary>监听地址。0.0.0.0 表示所有网卡都接受（同网段其它机器的主站也能连）。</summary>
    public string ListenAddress { get; init; } = "0.0.0.0";

    /// <summary>监听端口。502 是电能表网关的常见端口；传 0 表示由系统分配（仅测试用）。</summary>
    public int ListenPort { get; init; } = 502;

    public string SerialPortName { get; init; } = "COM1";

    public int BaudRate { get; init; } = 2400;

    public int DataBits { get; init; } = 8;

    public Parity Parity { get; init; } = Parity.Even;

    public StopBits StopBits { get; init; } = StopBits.One;

    /// <summary>校验监听地址是否可解析（字符串形式便于界面直接绑定）。</summary>
    public bool TryGetListenAddress(out IPAddress address)
    {
        if (IPAddress.TryParse(ListenAddress?.Trim(), out IPAddress? parsed))
        {
            address = parsed;
            return true;
        }

        address = IPAddress.Any;
        return false;
    }
}
