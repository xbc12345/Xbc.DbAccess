namespace Xbc.DbAccess.Diagnostics
{
    /// <summary>
    /// DbAccess 指标选项，经 <see cref="DbAccessServiceCollectionExtensions.AddDbAccessMetrics"/> 注册配置，在首次解析数据库访问工厂时应用。
    /// </summary>
    public sealed class DbAccessMetricsOptions
    {
        /// <summary>
        /// 慢查询告警阈值，null 表示禁用。
        /// </summary>
        public TimeSpan? SlowQueryThreshold { get; set; }
    }
}
