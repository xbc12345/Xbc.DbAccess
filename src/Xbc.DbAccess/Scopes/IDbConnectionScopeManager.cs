using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 连接作用域管理器，维护单个调用链的作用域栈，作用域应按后进先出（LIFO）顺序释放。
    /// </summary>
    internal interface IDbConnectionScopeManager : IDbConnectionAccessor, IDisposable
    {
        /// <summary>
        /// 当前活动的作用域，无活动作用域时返回 null。
        /// </summary>
        DbConnectionScope CurrentScope { get; }

        /// <summary>
        /// 创建新的连接作用域，连接来自连接管理器，由根作用域负责释放。
        /// </summary>
        Task<DbConnectionScope> CreateScopeAsync(Guid scopeId, CancellationToken cancellationToken = default);

        /// <summary>
        /// 创建新的连接作用域，连接由调用方指定，作用域不会释放该连接。
        /// </summary>
        Task<DbConnectionScope> CreateScopeAsync(DbConnection connection, Guid scopeId, CancellationToken cancellationToken = default);
    }
}
