using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 连接作用域管理器，负责创建连接作用域并跟踪当前活动作用域。
    /// </summary>
    internal interface IDbConnectionScopeManager : IDbConnectionAccessor, IDisposable
    {
        /// <summary>
        /// 当前活动的连接作用域，若无则返回 null。
        /// </summary>
        IDbConnectionScope CurrentScope { get; }

        /// <summary>
        /// 创建新的连接作用域，连接来自连接管理器，由根作用域负责释放。
        /// </summary>
        /// <param name="scopeId">作用域唯一标识。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        Task<IDbConnectionScope> CreateScopeAsync(Guid scopeId, CancellationToken cancellationToken = default);

        /// <summary>
        /// 创建新的连接作用域，连接由调用方指定，作用域不会释放该连接。
        /// </summary>
        /// <param name="connection">已有的数据库连接，通常是当前父作用域或事务的连接。</param>
        /// <param name="scopeId">作用域唯一标识。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        Task<IDbConnectionScope> CreateScopeAsync(DbConnection connection, Guid scopeId, CancellationToken cancellationToken = default);
    }
}
