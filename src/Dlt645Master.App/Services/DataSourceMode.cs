namespace Dlt645Master.App.Services;

/// <summary>
/// 数据源：链路（串口/网口）不因此改变，只决定「对端那台电表」是谁。
/// 真机 = 现场电表/串口服务器；仿真 = 程序内置的仿真从站（随连接启停）。
/// </summary>
public enum DataSourceMode
{
    /// <summary>真机：直连现场设备。</summary>
    Real,

    /// <summary>仿真：内置从站在同一条链路上扮演电表，无需硬件。</summary>
    Simulated,
}
