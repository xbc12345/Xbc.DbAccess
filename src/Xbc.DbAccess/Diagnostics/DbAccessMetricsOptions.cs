namespace Xbc.DbAccess.Diagnostics
{
    /// <summary>
    /// DbAccess 指标选项，经 <c>AddDbAccessMetrics</c> 注册配置，在首次解析数据库访问工厂时应用。
    /// </summary>
    public sealed class DbAccessMetricsOptions
    {
        /// <summary>
        /// 慢查询告警阈值，计时方式与 <see cref="DbAccessMetrics.SqlDurationMetricName"/> 指标一致，不含连接获取时间，默认值为 null（表示禁用）。
        /// </summary>
        public TimeSpan? SlowQueryThreshold { get; set; }
    }
}
