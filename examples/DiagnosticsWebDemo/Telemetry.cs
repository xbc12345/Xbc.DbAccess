using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

/// <summary>
/// 遥测宿主：静态持有 ActivitySource 与 provider，防止 GC 回收导致 listener 断开。
/// </summary>
internal static class Telemetry
{
    /// <summary>Web 层调用链 ActivitySource（与库内 Xbc.DbAccess 源组成两级调用链）。</summary>
    public static readonly ActivitySource Web = new("DiagnosticsWebDemo");

    public static TracerProvider? Tracer { get; set; }

    public static MeterProvider? Meter { get; set; }
}
