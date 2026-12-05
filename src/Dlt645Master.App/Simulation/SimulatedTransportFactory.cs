using Dlt645Master.App.Configuration;
using Dlt645Master.App.Services;
using Dlt645Master.Core.Configuration;
using Dlt645Master.Core.Transport;
using Dlt645Master.Transport.Simulation;

namespace Dlt645Master.App.Simulation;

/// <summary>
/// 仿真链路组装：预置基准值 → 波动数据源（随机游走）→ 仿真从站 → 内存回环传输（<see cref="LoopbackTransport"/>）。
/// App 的 DI 装配与集成测试共用本工厂，确保「从站地址 + 预置数据」是单一来源。
/// 预置了 <see cref="DataItemCatalog"/> 全部数据项的合理演示值，使默认全选时每一项都能读到成功值；
/// slice-05 起外层包一层 <see cref="FluctuatingMeterDataSource"/>，让卡片数值与趋势图真正动起来。
/// </summary>
public static class SimulatedTransportFactory
{
    /// <summary>仿真从站地址（显示序）：与界面电表地址默认值同源。</summary>
    public static byte[] DefaultSlaveAddress()
    {
        if (!MeterAddressParser.TryParse(AppDefaults.SimulatedMeterAddress, out byte[] address))
        {
            throw new InvalidOperationException($"内置仿真地址非法：{AppDefaults.SimulatedMeterAddress}");
        }

        return address;
    }

    /// <summary>
    /// 造「本机电表对外供数」的那份数据源：预置基准值 + 波动逻辑。
    /// 单独暴露是为了让界面能把同一份源上的当前值铺到卡片墙——仿真时用户看到的就是别人来问会拿到的数。
    /// </summary>
    /// <param name="seed">波动数据源随机种子；测试需要可复现序列时传固定值。</param>
    public static IMeterDataSource CreateDataSource(int? seed = null)
    {
        var baseline = new FixedMeterDataSource()
            .Set(DataItemCatalog.ForwardActiveEnergy.DataId, 12.34m)
            .Set(DataItemCatalog.ReverseActiveEnergy.DataId, 0.12m)
            .Set(DataItemCatalog.VoltagePhaseA.DataId, 220.1m)
            .Set(DataItemCatalog.VoltagePhaseB.DataId, 219.8m)
            .Set(DataItemCatalog.VoltagePhaseC.DataId, 220.5m)
            .Set(DataItemCatalog.CurrentPhaseA.DataId, 1.234m)
            .Set(DataItemCatalog.CurrentPhaseB.DataId, 1.210m)
            .Set(DataItemCatalog.CurrentPhaseC.DataId, 1.198m)
            .Set(DataItemCatalog.TotalActivePower.DataId, 0.8123m)
            .Set(DataItemCatalog.TotalPowerFactor.DataId, 0.96m) // 标定表基准，须落在钳制带 [0.93, 0.99] 内
            .Set(DataItemCatalog.GridFrequency.DataId, 50.00m);

        return new FluctuatingMeterDataSource(baseline, seed);
    }

    /// <summary>
    /// 只造「仿真从站」本体（不包装传输）。内存回环与「从站挂串口/网口」两种用法共用同一份
    /// 预置数据 + 波动逻辑，保证两种演示路径看到的数值口径一致。
    /// </summary>
    /// <param name="displayAddress">从站地址（显示序，高位在前）；传 null 用内置演示地址。</param>
    /// <param name="seed">波动数据源随机种子；测试需要可复现序列时传固定值。</param>
    /// <param name="dataSource">
    /// 复用的数据源（界面传入自己那份，使卡片墙与对外应答读到同一串值）；传 null 则新建一份。
    /// </param>
    public static IMeterSlave CreateSlave(byte[]? displayAddress = null, int? seed = null, IMeterDataSource? dataSource = null)
    {
        byte[] address = displayAddress ?? DefaultSlaveAddress();
        return new Dlt645MeterSlave(address, dataSource ?? CreateDataSource(seed));
    }

    /// <param name="seed">波动数据源的随机种子；测试需要可复现序列时传固定值，演示运行省略即可。</param>
    public static ITransport Create(int? seed = null) => new LoopbackTransport(CreateSlave(seed: seed));
}
