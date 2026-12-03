using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 连接池连接已被回收的异常，当连接被回收后继续使用时抛出。
    /// </summary>
    public sealed class PoolingDbConnectionRecycledException : DbException
    {
        /// <summary>
        /// 连接唯一标识。
        /// </summary>
        public Guid ConnectionId { get; }

        /// <summary>
        /// 初始化连接池连接回收异常。
        /// </summary>
        /// <param name="connectionId">连接唯一标识。</param>
        /// <param name="message">异常消息。</param>
        public PoolingDbConnectionRecycledException(Guid connectionId, string message) : base(message)
        {
            ConnectionId = connectionId;
        }
    }
}
