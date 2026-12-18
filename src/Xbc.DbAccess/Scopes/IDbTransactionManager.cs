using System.Data;
using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 数据库事务管理器，维护单个调用链的事务栈，事务应按后进先出（LIFO）顺序完成。
    /// </summary>
    internal interface IDbTransactionManager : IDbConnectionAccessor, IDisposable
    {
        /// <summary>
        /// 当前活动的事务，无活动事务时返回 null。
        /// </summary>
        DbTransaction CurrentTransaction { get; }

        /// <summary>
        /// 开启事务，连接来自连接管理器，由根事务负责释放。
        /// <para>ADO.NET 无异步开启事务的 API，开启事务为同步调用，仅获取连接与保存点语句异步执行。</para>
        /// </summary>
        Task<DbTransaction> BeginTransactionAsync(Guid scopeId, IsolationLevel isolationLevel = IsolationLevel.Unspecified, CancellationToken cancellationToken = default);

        /// <summary>
        /// 开启事务，连接由调用方指定，事务不会释放该连接。
        /// <para>ADO.NET 无异步开启事务的 API，开启事务为同步调用，仅保存点语句异步执行。</para>
        /// </summary>
        Task<DbTransaction> BeginTransactionAsync(DbConnection connection, Guid scopeId, IsolationLevel isolationLevel = IsolationLevel.Unspecified, CancellationToken cancellationToken = default);
    }
}
