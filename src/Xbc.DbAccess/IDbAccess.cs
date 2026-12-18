using System.Data;
using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 数据库访问接口，提供 SQL 执行、连接作用域与事务管理能力，实例由数据库访问工厂创建。
    /// <para>连接获取/释放与命令创建由框架托管，各成员的连接生命周期约定见成员说明。</para>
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
        /// 默认命令超时时间（秒），null（默认）时使用提供程序驱动默认值。
        /// </summary>
        int? CommandTimeout { get; set; }

        /// <summary>
        /// 开启连接作用域，作用域内的多个操作共享同一连接。
        /// <para>已有活动事务时复用事务连接（该作用域不释放连接，连接随事务结束归还），否则从连接管理器获取，
        /// 由根作用域负责归还；嵌套开启时子作用域共享父作用域连接，须按后进先出顺序释放，
        /// 乱序释放会级联移除其上层作用域并记录日志，不抛异常。</para>
        /// </summary>
        /// <param name="cancellationToken">取消令牌。</param>
        Task<IDbConnectionScope> BeginConnectionScopeAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 开启事务。
        /// <para><b>注意</b>：同一实例禁止以 Task.WhenAll 等方式并发调用各自开启事务的方法，分叉的异步流共享执行上下文，
        /// 并发事务会在共享事务栈上相互嵌套为保存点父子事务，产生部分提交。需要并行时请使用独立实例。</para>
        /// </summary>
        /// <param name="isolationLevel">事务隔离级别。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        Task<DbTransaction> BeginTransactionAsync(IsolationLevel isolationLevel = IsolationLevel.Unspecified, CancellationToken cancellationToken = default);

        /// <summary>
        /// 执行非查询 SQL 语句，返回受影响的行数。
        /// </summary>
        /// <param name="sql">SQL 语句。</param>
        /// <param name="parameters">参数数组。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        Task<int> ExecuteNonQueryAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// 执行非查询 SQL 语句或存储过程，返回受影响的行数。
        /// </summary>
        /// <param name="sql">SQL 语句或存储过程名称。</param>
        /// <param name="commandType">命令类型。</param>
        /// <param name="parameters">参数数组。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        Task<int> ExecuteNonQueryAsync(string sql, CommandType commandType, DbParameter[] parameters = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// 执行查询 SQL 语句，返回结果集中的第一行第一列。
        /// <para>返回值遵循 ADO.NET 契约：结果集为空（零行）时返回 null，有行但第一列为 NULL 时返回 <see cref="DBNull.Value"/>。</para>
        /// </summary>
        /// <param name="sql">SQL 语句。</param>
        /// <param name="parameters">参数数组。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        Task<object> ExecuteScalarAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// 执行查询 SQL 语句或存储过程，返回结果集中的第一行第一列。
        /// </summary>
        /// <param name="sql">SQL 语句或存储过程名称。</param>
        /// <param name="commandType">命令类型。</param>
        /// <param name="parameters">参数数组。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        Task<object> ExecuteScalarAsync(string sql, CommandType commandType, DbParameter[] parameters = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// 执行查询 SQL 语句，返回 <see cref="DbDataReader"/>。
        /// <para>连接生命周期由框架管理：存在事务或连接作用域时由对应管理器负责，否则连接在读取器释放时
        /// 自动释放或回收到连接池。返回的读取器必须先于所在的连接作用域或事务结束而释放，
        /// 否则作用域释放时连接被回收，读取器将不可用。</para>
        /// </summary>
        /// <param name="sql">SQL 语句。</param>
        /// <param name="parameters">参数数组。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        Task<DbDataReader> ExecuteReaderAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// 执行查询 SQL 语句或存储过程，返回 <see cref="DbDataReader"/>。
        /// </summary>
        /// <param name="sql">SQL 语句或存储过程名称。</param>
        /// <param name="commandType">命令类型。</param>
        /// <param name="parameters">参数数组。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        Task<DbDataReader> ExecuteReaderAsync(string sql, CommandType commandType, DbParameter[] parameters = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// 执行查询 SQL 语句，返回 <see cref="DataSet"/>。
        /// </summary>
        /// <param name="sql">SQL 语句。</param>
        /// <param name="parameters">参数数组。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        Task<DataSet> ExecuteDataSetAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default);

        /// <summary>
        /// 执行查询 SQL 语句或存储过程，返回 <see cref="DataSet"/>。
        /// </summary>
        /// <param name="sql">SQL 语句或存储过程名称。</param>
        /// <param name="commandType">命令类型。</param>
        /// <param name="parameters">参数数组。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        Task<DataSet> ExecuteDataSetAsync(string sql, CommandType commandType, DbParameter[] parameters = null, CancellationToken cancellationToken = default);
    }
}
