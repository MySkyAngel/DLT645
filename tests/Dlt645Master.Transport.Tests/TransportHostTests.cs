using Dlt645Master.Core.Transport;
using FluentAssertions;
using Xunit;

namespace Dlt645Master.Transport.Tests;

/// <summary>链路宿主：运行期整条换链路的约束（未打开才许换、工厂失败不留空链路）。</summary>
public class TransportHostTests
{
    [Fact]
    public void Replace_WhileClosed_SwapsInnerTransportAndKeepsHostIdentity()
    {
        using var host = new TransportHost();
        var transport = new GreetingTransport("HTTP");

        host.Replace(() => transport);

        host.HasInnerTransport.Should().BeTrue();
        host.Open();
        host.IsOpen.Should().BeTrue();

        var buffer = new byte[4];
        host.Send(buffer); // 不抛即说明已转发到新链路
        transport.SendCount.Should().Be(1);
    }

    [Fact]
    public void Replace_WhileOpen_ThrowsAndKeepsCurrentTransport()
    {
        using var host = new TransportHost();
        host.Replace(() => new GreetingTransport("A"));
        host.Open();

        Action act = () => host.Replace(() => new GreetingTransport("B"));

        act.Should().Throw<InvalidOperationException>().WithMessage("*断开*");
        host.IsOpen.Should().BeTrue();
    }

    [Fact]
    public void Replace_FactoryThrows_KeepsPreviousTransportUsable()
    {
        using var host = new TransportHost();
        host.Replace(() => new GreetingTransport("A"));

        Action act = () => host.Replace(() => throw new ArgumentException("参数非法"));

        act.Should().Throw<ArgumentException>();
        host.HasInnerTransport.Should().BeTrue();
        host.Invoking(h => h.Open()).Should().NotThrow();
    }

    [Fact]
    public void Open_WithoutInnerTransport_Throws()
    {
        using var host = new TransportHost();

        host.Invoking(h => h.Open()).Should().Throw<InvalidOperationException>().WithMessage("*尚未装配*");
        host.IsOpen.Should().BeFalse();
    }

    [Fact]
    public void Close_WithoutInnerTransport_DoesNotThrow()
    {
        using var host = new TransportHost();

        host.Invoking(h => h.Close()).Should().NotThrow();
    }

    [Fact]
    public void Dispose_DisposesInnerTransport()
    {
        var transport = new GreetingTransport("A");
        var host = new TransportHost();
        host.Replace(() => transport);

        host.Dispose();

        transport.Disposed.Should().BeTrue();
        host.HasInnerTransport.Should().BeFalse();
    }

    /// <summary>最小 ITransport 替身：只记账，不真的收发。</summary>
    private sealed class GreetingTransport : ITransport
    {
        public GreetingTransport(string name) => Name = name;

        public string Name { get; }

        public int SendCount { get; private set; }

        public bool Disposed { get; private set; }

        public bool IsOpen { get; private set; }

        public void Open() => IsOpen = true;

        public void Close() => IsOpen = false;

        public void Send(byte[] frame) => SendCount++;

        public byte[]? ReceiveFrame(TimeSpan timeout) => null;

        public void Dispose()
        {
            Disposed = true;
            IsOpen = false;
        }
    }
}
