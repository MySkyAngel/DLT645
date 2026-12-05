using System.Globalization;
using System.IO.Ports;

namespace Dlt645Master.App.Services;

/// <summary>
/// 帧格式（数据位+校验+停止位）的文本读写，形如 <c>8E1</c>——电能表调试现场的通行简写。
/// 之所以用一个文本框而不是三组下拉：现场资料/表铭牌都是这么写的，照抄即可，也顺手支持 1.5 停止位。
/// 接受大小写、空格与中文逗号；非法输入由 <see cref="TryParse"/> 返回 false，不抛异常。
/// </summary>
public static class SerialFrameFormat
{
    /// <summary>默认帧格式：DL/T645-2007 常用 8 数据位、偶校验、1 停止位。</summary>
    public const string Default = "8E1";

    public static bool TryParse(string? text, out int dataBits, out Parity parity, out StopBits stopBits)
    {
        dataBits = 8;
        parity = Parity.Even;
        stopBits = StopBits.One;

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string normalized = text.Trim().ToUpperInvariant()
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("，", string.Empty, StringComparison.Ordinal)
            .Replace(",", string.Empty, StringComparison.Ordinal);

        // 最短 8E1（3 字符），最长 8E1.5（5 字符，1.5 停止位）；超界直接判非法，不进后续逐位解析。
        if (normalized.Length is < 3 or > 5)
        {
            return false;
        }

        if (normalized[0] is < '5' or > '8')
        {
            return false;
        }

        Parity? parsedParity = normalized[1] switch
        {
            'N' => Parity.None,
            'E' => Parity.Even,
            'O' => Parity.Odd,
            'M' => Parity.Mark,
            'S' => Parity.Space,
            _ => null,
        };

        if (parsedParity is null)
        {
            return false;
        }

        StopBits? parsedStopBits = normalized[2..] switch
        {
            "1" => StopBits.One,
            "2" => StopBits.Two,
            "1.5" => StopBits.OnePointFive,
            _ => null,
        };

        if (parsedStopBits is null)
        {
            return false;
        }

        dataBits = normalized[0] - '0';
        parity = parsedParity.Value;
        stopBits = parsedStopBits.Value;
        return true;
    }

    /// <summary>把三要素写回 <c>8E1</c> 形式（界面初始化 / 错误提示里回显用）。</summary>
    public static string Format(int dataBits, Parity parity, StopBits stopBits)
        => $"{dataBits}{ConnectionProfile.ParityLetter(parity)}{ConnectionProfile.StopBitsLetter(stopBits)}";
}
