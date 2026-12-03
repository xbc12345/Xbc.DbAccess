using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 连接池连接耗尽异常，当池内无空闲连接且已达到最大连接数限制、等待超时仍无可用连接时抛出。
    /// </summary>
    public sealed class PoolingDbConnectionExhaustedException : DbException
    {
        /// <summary>
        /// 连接池最大连接数。
        /// </summary>
        public int MaxSize { get; }

        /// <summary>
        /// 初始化连接池连接耗尽异常。
        /// </summary>
        /// <param name="maxSize">连接池最大连接数。</param>
        public PoolingDbConnectionExhaustedException(int maxSize)
            : base($"连接池连接已耗尽，已达到最大连接数上限 {maxSize}。")
        {
            MaxSize = maxSize;
        }
    }
}
