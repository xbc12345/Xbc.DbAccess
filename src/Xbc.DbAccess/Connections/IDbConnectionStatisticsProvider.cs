namespace Xbc.DbAccess
{
    /// <summary>
    /// 连接统计信息提供程序。
    /// </summary>
    public interface IDbConnectionStatisticsProvider
    {
        /// <summary>
        /// 获取连接统计信息。
        /// </summary>
        IDbConnectionStatistics GetStatistics();
    }
}
