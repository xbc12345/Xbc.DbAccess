using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 连接池回收异常，池化连接归还入池后仍被使用时抛出（如借用者缓存了连接引用、归还后继续使用）。
    /// </summary>
    public sealed class PoolingDbConnectionRecycledException : DbException
    {
        /// <summary>
        /// 连接唯一标识。
        /// </summary>
        public Guid ConnectionId { get; }

        /// <summary>
        /// 初始化连接池回收异常。
        /// </summary>
        internal PoolingDbConnectionRecycledException(Guid connectionId, string message) : base(message)
        {
            ConnectionId = connectionId;
        }
    }
}
