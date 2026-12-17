using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 连接管理器接口，负责连接的获取与释放。
    /// </summary>
    public interface IDbConnectionManager : IDbConnectionStatisticsProvider, IDisposable
    {
        /// <summary>
        /// 管理器唯一标识。
        /// </summary>
        Guid ManagerId { get; }

        /// <summary>
        /// 连接字符串。
        /// </summary>
        string ConnectionString { get; }

        /// <summary>
        /// 获取或创建连接。
        /// </summary>
        Task<DbConnection> GetOrCreateAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 释放指定的连接，非本管理器创建的连接忽略不释放。
        /// </summary>
        void Release(DbConnection connection);
    }
}
