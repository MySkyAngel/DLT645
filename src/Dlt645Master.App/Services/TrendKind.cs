namespace Dlt645Master.App.Services;

/// <summary>
/// 趋势图当前展示的物理量。图谱只有一张，电压与电流共用同一块画布与同一条时间轴，
/// 用分段按钮切换——两量纲差两个数量级（V vs A），叠在一张图上会互相压扁，分开看才有意义。
/// </summary>
public enum TrendKind
{
    /// <summary>三相电压（V），固定 180~260 量程 + 250V 警戒线。</summary>
    Voltage,

    /// <summary>三相电流（A），自适应量程（现场电流从 0.1A 到 60A 都可能）。</summary>
    Current,
}
