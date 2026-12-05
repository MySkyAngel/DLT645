using Dlt645Master.Core.Transport;
using Dlt645Master.Transport.Network;
using Dlt645Master.Transport.Serial;

namespace Dlt645Master.App.Services;

/// <summary>
/// 按 <see cref="ConnectionProfile"/> 造链路的单一入口：界面「连接」与集成测试共用本工厂，
/// 保证「界面配置 → 链路参数」的映射只有一处，不会出现界面显示 COM3、实际连 COM1 这类鬼故事。
/// </summary>
public static class AppTransportFactory
{
    /// <summary>
    /// 校验配置并返回错误文案（null 表示通过）。界面先调它给出中文提示，
    /// 免得把工厂抛出的异常原文（英文、带指向）直接甩到状态栏。
    /// </summary>
    public static string? Validate(ConnectionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        switch (profile.Mode)
        {
            case ConnectionMode.Serial:
                if (string.IsNullOrWhiteSpace(profile.SerialPortName))
                {
                    return "请填写串口名（如 COM3）。";
                }

                if (profile.BaudRate is < 300 or > 921600)
                {
                    return $"波特率超出范围（300~921600）：{profile.BaudRate}";
                }

                if (profile.DataBits is < 5 or > 8)
                {
                    return $"数据位需在 5~8 之间：{profile.DataBits}";
                }

                return null;

            case ConnectionMode.Network:
                if (string.IsNullOrWhiteSpace(profile.Host))
                {
                    return "请填写网口地址（IP 或域名）。";
                }

                if (profile.NetworkPort is < 1 or > 65535)
                {
                    return $"网口端口需在 1~65535 之间：{profile.NetworkPort}";
                }

                return null;

            default:
                return $"未知连接方式：{profile.Mode}";
        }
    }

    /// <summary>造一条链路（尚未打开）。配置非法时抛 <see cref="ArgumentException"/>。</summary>
    public static ITransport Create(ConnectionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (Validate(profile) is { } error)
        {
            throw new ArgumentException(error, nameof(profile));
        }

        return profile.Mode switch
        {
            ConnectionMode.Serial => new SerialPortTransport(new SerialPortSettings
            {
                PortName = profile.SerialPortName.Trim(),
                BaudRate = profile.BaudRate,
                DataBits = profile.DataBits,
                Parity = profile.Parity,
                StopBits = profile.StopBits,
            }),
            ConnectionMode.Network => new TcpTransport(new TcpTransportSettings
            {
                Host = profile.Host.Trim(),
                Port = profile.NetworkPort,
            }),
            _ => throw new ArgumentOutOfRangeException(nameof(profile), profile.Mode, "未知连接方式。"),
        };
    }
}
