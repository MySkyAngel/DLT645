namespace Dlt645Master.Transport.Network;

/// <summary>
/// TCP 链路参数。DL/T645 本身是串口规约，走网口时通常是「串口服务器/网关」把 RS485 透明转发成 TCP，
/// 因此本层只做字节流透传，不做任何规约解析——组帧/解析仍由上层 <c>Dlt645Protocol</c> 负责。
/// </summary>
public sealed class TcpTransportSettings
{
    /// <summary>目标主机，IP 或域名（如 192.168.1.100、meter-gw.local）。</summary>
    public string Host { get; init; } = "192.168.1.100";

    /// <summary>目标端口（常见 502、4001、5000，视串口服务器配置而定）。</summary>
    public int Port { get; init; } = 502;

    /// <summary>建链超时。默认 3 秒——比规约应答超时（通常 0.3~1 秒）宽，避免把慢网关误判为不可达。</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>关闭 Nagle 算法：DL/T645 帧很短（十几字节），攒包会额外引入几十毫秒延迟。</summary>
    public bool NoDelay { get; init; } = true;
}
