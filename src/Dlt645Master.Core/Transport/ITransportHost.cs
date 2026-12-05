namespace Dlt645Master.Core.Transport;

/// <summary>
/// 「可换链路」的传输宿主：对上层暴露的仍是 <see cref="ITransport"/>，但底层实现可在运行期整体替换
/// （串口 / 网口 / 仿真回环三种链路互换）。
/// 之所以做成能力接口而不是改 <c>MeterPollingService</c> 的构造签名：轮询服务只依赖 <see cref="ITransport"/>，
/// 装配方注入的实例若实现了本接口，就具备运行期重建链路的能力；单元测试注入的固定替身不需要实现它。
/// 约束——只能在未打开（<see cref="ITransport.IsOpen"/> == false）时替换，避免在轮询途中抽掉底层连接。
/// </summary>
public interface ITransportHost : ITransport
{
    /// <summary>
    /// 用 <paramref name="transportFactory"/> 创建的新链路替换当前链路（旧链路会被释放）。
    /// 已打开时抛 <see cref="InvalidOperationException"/>；同类型配置重复替换也允许（幂等重建）。
    /// </summary>
    void Replace(Func<ITransport> transportFactory);
}
