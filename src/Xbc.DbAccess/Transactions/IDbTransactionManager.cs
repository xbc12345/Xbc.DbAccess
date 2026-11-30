using System.Data;
using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 数据库事务管理器接口，负责事务的创建和生命周期管理。
    /// <para>已存在活动事务时再次开启将创建子事务（保存点实现），复用父事务的连接和事务对象；事务提交或回滚后自动清除当前活动事务的引用。</para>
    /// </summary>
    public interface IDbTransactionManager : IDbConnectionAccessor, IDisposable
    {
        /// <summary>
        /// 获取当前活动事务，若无活动事务则返回 null。
        /// </summary>
        DbTransaction CurrentTransaction { get; }

        /// <summary>
        /// 开启事务，连接来自连接管理器，由根事务负责释放。
        /// <para>获取连接与保存点语句异步执行；ADO.NET 无异步开启事务的标准 API，开启事务本身为同步调用。</para>
        /// </summary>
        /// <param name="transactionId">事务唯一标识。</param>
        /// <param name="isolationLevel">事务隔离级别，默认为 <see cref="IsolationLevel.Unspecified"/>。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        Task<DbTransaction> BeginTransactionAsync(Guid transactionId, IsolationLevel isolationLevel = IsolationLevel.Unspecified, CancellationToken cancellationToken = default);

        /// <summary>
        /// 开启事务，连接由调用方指定，事务不会释放该连接。
        /// <para>创建子事务（保存点）时异步执行保存点语句；ADO.NET 无异步开启事务的标准 API，开启事务本身为同步调用。</para>
        /// </summary>
        /// <param name="connection">已有的数据库连接，通常是当前父事务或连接作用域的连接。</param>
        /// <param name="transactionId">事务唯一标识。</param>
        /// <param name="isolationLevel">事务隔离级别，默认为 <see cref="IsolationLevel.Unspecified"/>。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        Task<DbTransaction> BeginTransactionAsync(DbConnection connection, Guid transactionId, IsolationLevel isolationLevel = IsolationLevel.Unspecified, CancellationToken cancellationToken = default);
    }
}
