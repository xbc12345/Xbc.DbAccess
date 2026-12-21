using System.Data;
using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 数据库访问接口，提供 SQL 执行、连接作用域与事务管理能力，连接获取/释放与命令创建由框架托管。
    /// </summary>
    public interface IDbAccess : IDisposable
    {
        /// <summary>
        /// 数据库方言组件集。
        /// </summary>
        DbAccessProviderFactory ProviderFactory { get; }

        /// <summary>
        /// 数据库访问工厂。
        /// </summary>
        IDbAccessFactory Factory { get; }

        /// <summary>
        /// 默认命令超时时间（秒），为 null（默认）时使用提供程序默认值。
        /// </summary>
        int? CommandTimeout { get; set; }

        /// <summary>
        /// 开启连接作用域，作用域内的多个操作将共享同一连接，根作用域释放时连接归还至连接管理器。
        /// <para>已有活动事务时复用事务连接（该作用域不释放连接，连接随事务结束归还），否则从连接管理器获取；
        /// 嵌套开启时子作用域时共享父作用域连接，须按后进先出顺序释放，乱序释放会级联移除其上层作用域并记录日志，不抛异常。</para>
        /// </summary>
        Task<DbConnectionScope> BeginConnectionScopeAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 开启事务，根事务持有独占连接，根事务释放时连接归还连接管理器。
        /// <para>已有连接作用域时复用作用域连接（该事务不释放连接，连接随作用域结束归还），否则从连接管理器获取；
        /// 已开启事务时嵌套为子事务，子事务复用父事务连接与事务对象，提交随外层事务生效，回滚仅作用于自身，须按后进先出顺序释放。
        /// 同一实例禁止以 Task.WhenAll 等方式并发调用各自开启事务的方法，分叉的异步流共享执行上下文，
        /// 并发事务会在共享事务栈上相互嵌套，产生部分提交。</para>
        /// </summary>
        Task<DbTransaction> BeginTransactionAsync(IsolationLevel isolationLevel = IsolationLevel.Unspecified, CancellationToken cancellationToken = default);

        /// <summary>
        /// 执行非查询 SQL 语句，返回受影响的行数。
        /// </summary>
        Task<int> ExecuteNonQueryAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// 执行非查询 SQL 语句或存储过程，返回受影响的行数。
        /// </summary>
        Task<int> ExecuteNonQueryAsync(string sql, CommandType commandType, DbParameter[] parameters = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// 执行查询 SQL 语句，返回结果集中的第一行第一列。
        /// <para>返回值遵循 ADO.NET 契约：结果集为空（零行）时返回 null，有行但第一列为 NULL 时返回 <see cref="DBNull.Value"/>。</para>
        /// </summary>
        Task<object> ExecuteScalarAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// 执行查询 SQL 语句或存储过程，返回结果集中的第一行第一列。
        /// </summary>
        Task<object> ExecuteScalarAsync(string sql, CommandType commandType, DbParameter[] parameters = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// 执行查询 SQL 语句，返回 <see cref="DbDataReader"/>。
        /// </summary>
        Task<DbDataReader> ExecuteReaderAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// 执行查询 SQL 语句或存储过程，返回 <see cref="DbDataReader"/>。
        /// </summary>
        Task<DbDataReader> ExecuteReaderAsync(string sql, CommandType commandType, DbParameter[] parameters = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// 执行查询 SQL 语句，返回 <see cref="DataSet"/>。
        /// </summary>
        Task<DataSet> ExecuteDataSetAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// 执行查询 SQL 语句或存储过程，返回 <see cref="DataSet"/>。
        /// </summary>
        Task<DataSet> ExecuteDataSetAsync(string sql, CommandType commandType, DbParameter[] parameters = null, CancellationToken cancellationToken = default);
    }
}
