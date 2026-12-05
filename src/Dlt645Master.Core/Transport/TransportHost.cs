namespace Dlt645Master.Core.Transport;

/// <summary>
/// <see cref="ITransportHost"/> 的默认实现：持有一条「当前链路」，所有收发都转发给它。
/// 链路引用在锁内读取、在锁外调用，避免一次读写超时把整把锁占住（轮询线程与界面线程会同时碰到这里）。
/// </summary>
public sealed class TransportHost : ITransportHost
{
    private readonly object _gate = new();

    private ITransport? _inner;

    /// <summary>
    /// 是否已装配过链路。未装配时 <see cref="Open"/> 会抛 <see cref="InvalidOperationException"/>，
    /// 其余成员按「无链路 = 未打开」处理。
    /// </summary>
    public bool HasInnerTransport
    {
        get
        {
            lock (_gate)
            {
                return _inner is not null;
            }
        }
    }

    public bool IsOpen
    {
        get
        {
            lock (_gate)
            {
                return _inner?.IsOpen ?? false;
            }
        }
    }

    public void Replace(Func<ITransport> transportFactory)
    {
        ArgumentNullException.ThrowIfNull(transportFactory);

        lock (_gate)
        {
            if (_inner is { IsOpen: true })
            {
                throw new InvalidOperationException("链路正在使用中，请先断开连接再切换端口/模式。");
            }

            // 先建新的再释放旧的：工厂抛异常时（如参数非法）当前链路仍然可用，不会出现「两头皆空」。
            ITransport created = transportFactory();
            _inner?.Dispose();
            _inner = created;
        }
    }

    public void Open() => RequireInner().Open();

    /// <summary>关闭当前链路；未装配链路时静默返回（断开操作必须幂等，不能因为还没配链路就抛）。</summary>
    public void Close()
    {
        ITransport? inner;
        lock (_gate)
        {
            inner = _inner;
        }

        inner?.Close();
    }

    public void Send(byte[] frame) => RequireInner().Send(frame);

    public byte[]? ReceiveFrame(TimeSpan timeout) => RequireInner().ReceiveFrame(timeout);

    private ITransport RequireInner()
    {
        lock (_gate)
        {
            return _inner ?? throw new InvalidOperationException("尚未装配传输链路，无法收发。");
        }
    }

    public void Dispose()
    {
        ITransport? inner;
        lock (_gate)
        {
            inner = _inner;
            _inner = null;
        }

        inner?.Dispose();
    }
}
