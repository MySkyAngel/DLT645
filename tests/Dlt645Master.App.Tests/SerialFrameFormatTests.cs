using System.IO.Ports;
using Dlt645Master.App.Services;
using FluentAssertions;
using Xunit;

namespace Dlt645Master.App.Tests;

/// <summary>帧格式「8E1」文本与三要素之间的互转：现场手抄的写法必须都能认。</summary>
public class SerialFrameFormatTests
{
    [Theory]
    [InlineData("8E1", 8, Parity.Even, StopBits.One)]
    [InlineData("8n1", 8, Parity.None, StopBits.One)]
    [InlineData("8O2", 8, Parity.Odd, StopBits.Two)]
    [InlineData("7E1", 7, Parity.Even, StopBits.One)]
    [InlineData("8 E 1", 8, Parity.Even, StopBits.One)]
    [InlineData("8e1.5", 8, Parity.Even, StopBits.OnePointFive)]
    [InlineData("8M1", 8, Parity.Mark, StopBits.One)]
    [InlineData("8S1", 8, Parity.Space, StopBits.One)]
    public void TryParse_ValidText_ProducesFrameParameters(string text, int dataBits, Parity parity, StopBits stopBits)
    {
        SerialFrameFormat.TryParse(text, out int parsedDataBits, out Parity parsedParity, out StopBits parsedStopBits)
            .Should().BeTrue();

        parsedDataBits.Should().Be(dataBits);
        parsedParity.Should().Be(parity);
        parsedStopBits.Should().Be(stopBits);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("8E")]      // 缺停止位
    [InlineData("9E1")]     // 数据位越界
    [InlineData("8X1")]     // 非法校验位
    [InlineData("8E3")]     // 非法停止位
    [InlineData("8E1x")]    // 多余字符
    public void TryParse_InvalidText_ReturnsFalse(string? text)
    {
        SerialFrameFormat.TryParse(text, out _, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void Format_RoundTripsWithParse()
    {
        string text = SerialFrameFormat.Format(8, Parity.Even, StopBits.One);

        text.Should().Be("8E1");
        SerialFrameFormat.TryParse(text, out int dataBits, out Parity parity, out StopBits stopBits).Should().BeTrue();
        dataBits.Should().Be(8);
        parity.Should().Be(Parity.Even);
        stopBits.Should().Be(StopBits.One);
    }
}
