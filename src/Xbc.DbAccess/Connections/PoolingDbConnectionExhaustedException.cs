using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 连接池耗尽异常，池满载且在 <see cref="DbConnectionPoolOptions.ConnectionWaitTimeout"/> 内未等到可用连接时抛出。
    /// </summary>
    public sealed class PoolingDbConnectionExhaustedException : DbException
    {
        /// <summary>
        /// 初始化连接池耗尽异常。
        /// </summary>
        internal PoolingDbConnectionExhaustedException(int maxSize)
            : base($"连接池已耗尽，等待超时仍未获得连接（最大连接数 {maxSize}）。")
        {
        }
    }
}
