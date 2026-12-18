using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using Xbc.DbAccess.Diagnostics;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 数据库访问实现，由数据库访问工厂创建；方言差异由方言组件集承载，本类无方言分支。
    /// <para>连接与事务经 AsyncLocal 上下文路由到当前异步调用链；执行入口在返回 Task 前同步初始化上下文，
    /// async 方法内的写入会随方法返回而丢失。</para>
    /// <para>注意：同一实例禁止以 Task.WhenAll 等方式并发开启事务，分叉的异步流共享执行上下文，
    /// 并发事务会在共享事务栈上相互嵌套为保存点父子事务，产生部分提交；事务或连接作用域内同样禁止
    /// 并发执行，分叉的异步流共享同一连接，并发命令会被驱动拒绝（如要求 MARS、读取器占用冲突）。
    /// 需要并行时请使用独立实例。</para>
    /// </summary>
    internal sealed class DbAccess : DisposableBase, IDbAccess
    {
        /// <summary>
        /// 数据库访问上下文，维护当前异步调用链的连接作用域管理器和事务管理器。
        /// </summary>
        private class DbAccessContext
        {
            public IDbConnectionScopeManager ConnectionScopeManager { get; set; }

            public IDbTransactionManager TransactionManager { get; set; }

            /// <summary>
            /// 获取当前连接。
            /// <para>事务管理器优先级最高，其次为连接作用域管理器，两者均无活动连接时返回 null。</para>
            /// </summary>
            public DbConnection GetCurrentConnection()
            {
                return GetConnectionAccessor()?.CurrentConnection;
            }

            /// <summary>
            /// 获取当前连接访问器。
            /// <para>事务管理器优先级最高，其次为连接作用域管理器，两者均无活动连接时返回 null。</para>
            /// </summary>
            public IDbConnectionAccessor GetConnectionAccessor()
            {
                var transManager = TransactionManager;
                if (transManager?.HasActiveConnection == true)
                    return transManager;

                var scopeManager = ConnectionScopeManager;
                if (scopeManager?.HasActiveConnection == true)
                    return scopeManager;

                return null;
            }
        }

        private readonly IDbAccessFactory factory;

        // 使用 AsyncLocal 支持异步上下文传播
        private readonly AsyncLocal<DbAccessContext> dbAccessContexts = new AsyncLocal<DbAccessContext>();

        // 以弱引用登记所有上下文供 Dispose 排空；分叉的异步流结束后上下文可被回收，登记表不随请求量无限增长
        private readonly ConcurrentDictionary<int, WeakReference<DbAccessContext>> allContexts = new ConcurrentDictionary<int, WeakReference<DbAccessContext>>();

        // 上下文登记序号（原子递增），作登记表唯一键
        private int contextSequence;

        // 清扫基线（上次清扫后的登记表规模）：登记使规模达到基线两倍时清扫一次；并发竞态下清扫幂等，多触发无碍
        private int sweepBaseline = 64;

        private readonly IDbConnectionTracker connectionTracker;

        // 指标使用的提供程序名称（构造时解析一次，避免每次执行时重复解析）
        private readonly string metricsProviderName;

        // 当前异步调用链上的 SQL 执行 span（AsyncLocal 隔离同一实例上的并发执行流；未接 listener 时为 null）
        private readonly AsyncLocal<Activity> currentExecutionActivity = new AsyncLocal<Activity>();

        /// <summary>
        /// 数据库方言组件集。
        /// </summary>
        public DbAccessProviderFactory ProviderFactory => factory.ProviderFactory;

        /// <summary>
        /// 数据库访问工厂。
        /// </summary>
        public IDbAccessFactory Factory => factory;

        /// <inheritdoc />
        public int? CommandTimeout { get; set; }

        /// <summary>
        /// 初始化数据库访问实例。
        /// </summary>
        /// <param name="factory">数据库访问工厂。</param>
        /// <param name="connectionTracker">连接追踪器。</param>
        internal DbAccess(IDbAccessFactory factory, IDbConnectionTracker connectionTracker)
        {
            this.factory = factory ?? throw new ArgumentNullException(nameof(factory));
            this.connectionTracker = connectionTracker;

            // 解析指标使用的提供程序名称
            metricsProviderName = DbAccessMetrics.GetProviderName(ProviderFactory.DbProviderFactory);
        }

        /// <summary>
        /// 确保数据库访问上下文已创建。
        /// <para>AsyncLocal 的写入必须发生在调用者（返回 Task 前）的执行上下文中：若放入 async 方法内部，写入会随方法返回而丢失，
        /// 导致事务与作用域内的后续执行无法路由事务连接，因此所有开启上下文的入口均在 async 逻辑之前同步调用本方法。</para>
        /// </summary>
#if DEBUG
        internal void EnsureDbAccessContext()
#else
        private void EnsureDbAccessContext()
#endif
        {
            if (dbAccessContexts.Value == null)
            {
                var context = new DbAccessContext()
                {
                    ConnectionScopeManager = new DbConnectionScopeManager(factory.ConnectionManager),
                    TransactionManager = new NestedDbTransactionManager(factory.ConnectionManager, ProviderFactory.SqlDialect.Savepoint),
                };

                // 初始化当前线程（AsyncLocal）的上下文，并登记到 allContexts 以便释放时统一释放（弱引用 + 惰性清扫，见字段说明）
                dbAccessContexts.Value = context;
                var sequence = Interlocked.Increment(ref contextSequence);
                allContexts.TryAdd(sequence, new WeakReference<DbAccessContext>(context));

                // 入口虽然检查过未释放，但从检查到登记完成之间，Dispose 可能在另一线程已经排空结束，
                // 刚登记的上下文会漏网；所以登记完再补一次检查，若已释放就就地清理刚建的资源并抛 ObjectDisposedException
                if (IsDisposed)
                {
                    dbAccessContexts.Value = null;
                    context.ConnectionScopeManager.Dispose();
                    context.TransactionManager.Dispose();
                    throw new ObjectDisposedException(GetType().ToString());
                }

                // 死引用惰性清扫：仅移除目标已回收的弱引用，活引用原地保留，
                // 与 Dispose 排空（活引用照常释放）、并发登记互不干扰
                if (allContexts.Count >= sweepBaseline * 2)
                {
                    foreach (var pair in allContexts)
                    {
                        // TryGetTarget 返回 false 说明弱引用的目标上下文已被 GC 回收（死引用），从登记簿移除
                        if (!pair.Value.TryGetTarget(out _))
                            allContexts.TryRemove(pair.Key, out _);
                    }

                    sweepBaseline = allContexts.Count;
                }
            }
        }

        #region 连接管理
        /// <summary>
        /// 获取或创建连接，优先使用入口快照的连接访问器（事务/连接作用域路由），
        /// 无访问器时从连接管理器获取独立连接，后者无论成功或失败均记录获取耗时指标。
        /// </summary>
        /// <param name="connectionAccessor">入口同步段快照的连接访问器，可为 null。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        private async Task<DbConnection> GetOrCreateConnectionAsync(IDbConnectionAccessor connectionAccessor, CancellationToken cancellationToken = default)
        {
            if (connectionAccessor != null)
                return connectionAccessor.CurrentConnection;

            // 从连接管理器获取连接，记录获取耗时与错误类型（成功与失败两路径均记录）
            var startTimestamp = StopwatchClock.ElapsedTicks;
            try
            {
                var connection = await factory.ConnectionManager.GetOrCreateAsync(cancellationToken).ConfigureAwait(false);
                DbAccessMetrics.RecordConnectionAcquire(metricsProviderName, StopwatchClock.GetDurationFrom(startTimestamp).TotalSeconds);
                return connection;
            }
            catch (Exception ex)
            {
                // 失败路径同样记录指标，error.type 使获取失败次数可见
                DbAccessMetrics.RecordConnectionAcquire(metricsProviderName, StopwatchClock.GetDurationFrom(startTimestamp).TotalSeconds, ex);
                throw;
            }
        }
        #endregion

        #region 连接作用域和事务
        /// <summary>
        /// 开启连接作用域。
        /// <para>并发警示：同一实例上分叉的异步流（Task.WhenAll 等）共享同一上下文，作用域内禁止并发开启或并发执行，
        /// 需要并行时请使用独立实例。</para>
        /// </summary>
        /// <param name="cancellationToken">取消令牌。</param>
        public Task<IDbConnectionScope> BeginConnectionScopeAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            EnsureDbAccessContext();

            var scopeId = Guid.NewGuid();
            var currentContext = dbAccessContexts.Value;

            // 如果当前正在执行事务，使用事务中的连接来开启连接作用域
            var transactionConnection = currentContext.TransactionManager.CurrentConnection;
            if (transactionConnection != null)
                return currentContext.ConnectionScopeManager.CreateScopeAsync(transactionConnection, scopeId, cancellationToken);
            else
                return currentContext.ConnectionScopeManager.CreateScopeAsync(scopeId, cancellationToken);
        }

        /// <summary>
        /// 开启事务。
        /// <para>并发警示：同一实例上分叉的异步流（Task.WhenAll 等）共享同一上下文，并发开启的事务会相互嵌套为保存点父子事务产生部分提交，
        /// 需要并行时请使用独立实例。</para>
        /// </summary>
        /// <param name="isolationLevel">事务隔离级别。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public Task<DbTransaction> BeginTransactionAsync(IsolationLevel isolationLevel = IsolationLevel.Unspecified, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            EnsureDbAccessContext();

            var scopeId = Guid.NewGuid();
            var currentContext = dbAccessContexts.Value;

            // 如果当前已开启了连接作用域，使用连接作用域中的连接来开启事务
            var scopeConnection = currentContext.ConnectionScopeManager.CurrentConnection;
            if (scopeConnection != null)
                return currentContext.TransactionManager.BeginTransactionAsync(scopeConnection, scopeId, isolationLevel, cancellationToken);
            else
                return currentContext.TransactionManager.BeginTransactionAsync(scopeId, isolationLevel, cancellationToken);
        }
        #endregion

        #region 辅助方法
        /// <summary>
        /// 校验语句参数数量不超过当前方言的单语句参数上限，超限抛 <see cref="InvalidOperationException"/>，
        /// 优于提供程序的底层报错（如 Oracle 的 ORA-01036）。
        /// <para>调用位置约定为各执行入口的同步段、<see cref="EnsureDbAccessContext"/> 之前，
        /// 参数无效时不初始化任何执行上下文（同步抛出，不进 Task）。</para>
        /// </summary>
        /// <param name="parameters">参数数组，可为 null。</param>
        private void ValidateParameterCount(DbParameter[] parameters)
        {
            if (parameters == null)
                return;

            var maxParameterCount = ProviderFactory.SqlDialect.MaxParameterCount;
            if (parameters.Length > maxParameterCount)
                throw new InvalidOperationException($"语句参数数量 {parameters.Length} 超出当前方言上限 {maxParameterCount}，请分批执行或缩小条件范围。");
        }

        /// <summary>
        /// 创建并完成配置的命令：装配 SQL、命令类型、参数与事务（<c>NestedDbTransaction</c> 解包为内部事务），
        /// 再应用提供程序级配置（如 Oracle 的 BindByName）与实例级命令超时。
        /// <para>装配或配置中断时先解除参数归属并释放命令再抛出，调用方参数数组可再次提交。</para>
        /// </summary>
        /// <param name="connection">连接。</param>
        /// <param name="sql">SQL 语句或存储过程名称。</param>
        /// <param name="commandType">命令类型。</param>
        /// <param name="transaction">事务。</param>
        /// <param name="parameters">参数数组。</param>
        internal DbCommand CreateConfiguredCommand(DbConnection connection, string sql, CommandType commandType, DbTransaction transaction, DbParameter[] parameters)
        {
            DbCommand command = null;
            try
            {
                command = connection.CreateCommand();
                command.CommandText = sql;
                command.CommandType = commandType;

                if (parameters != null && parameters.Length > 0)
                    command.Parameters.AddRange(parameters);

                if (transaction != null)
                {
                    // 包装事务需解包为内部事务再绑定
                    if (transaction is NestedDbTransaction transactionWrapper)
                        command.Transaction = transactionWrapper.InnerTransaction;
                    else
                        command.Transaction = transaction;
                }

                ProviderFactory.ConfigureCommand(command);

                // 应用实例级命令超时（null 时不覆盖驱动默认值）；池维护命令与 bulk 原生路径有各自的超时来源，不经此处
                if (CommandTimeout.HasValue)
                    command.CommandTimeout = CommandTimeout.Value;

                return command;
            }
            catch
            {
                // 装配或配置中断的命令已持有参数，先解除归属再释放，避免命令对象随异常失联导致归属永久卡死
                DisposeCommand(command);
                throw;
            }
        }

        /// <summary>
        /// 释放一次性命令，先清空参数集合解除参数的集合归属（多数驱动的 Dispose 不解除 Parent 引用，
        /// 参数已属其他集合时再 AddRange 会抛底层异常），清空后调用方持有的参数数组可再次提交执行。
        /// </summary>
        /// <param name="command">待释放的命令，可为 null。</param>
        private void DisposeCommand(DbCommand command)
        {
            if (command == null)
                return;

            command.Parameters.Clear();
            command.Dispose();
        }
        #endregion

        #region ExecuteNonQuery
        /// <summary>
        /// 执行非查询 SQL 语句，返回受影响的行数。
        /// </summary>
        /// <param name="sql">SQL 语句。</param>
        /// <param name="parameters">参数数组。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public Task<int> ExecuteNonQueryAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
        {
            return ExecuteNonQueryAsync(sql, CommandType.Text, parameters, cancellationToken);
        }

        /// <summary>
        /// 执行非查询 SQL 语句或存储过程，返回受影响的行数。
        /// </summary>
        /// <param name="sql">SQL 语句或存储过程名称。</param>
        /// <param name="commandType">命令类型。</param>
        /// <param name="parameters">参数数组。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public Task<int> ExecuteNonQueryAsync(string sql, CommandType commandType, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNullOrWhiteSpace(sql, nameof(sql));

            ThrowIfDisposed();
            ValidateParameterCount(parameters);
            EnsureDbAccessContext();

            return ExecuteNonQueryCoreAsync(sql, commandType, parameters, null, cancellationToken);
        }

        /// <summary>
        /// 经可复用命令租约执行非查询 SQL 语句，返回受影响的行数（内部 API，供批量写入的逐条路径使用）。
        /// </summary>
        /// <param name="reusableCommand">可复用命令租约（经 <see cref="ReusableCommandExtensions.CreateReusableCommand"/> 创建）。</param>
        /// <param name="sql">SQL 语句。</param>
        /// <param name="parameters">参数数组。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        internal Task<int> ExecuteNonQueryAsync(ReusableCommand reusableCommand, string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(reusableCommand, nameof(reusableCommand));
            Guard.ThrowIfNullOrWhiteSpace(sql, nameof(sql));

            ThrowIfDisposed();
            ValidateParameterCount(parameters);
            EnsureDbAccessContext();

            return ExecuteNonQueryCoreAsync(sql, CommandType.Text, parameters, reusableCommand, cancellationToken);
        }

        /// <summary>
        /// 执行非查询语句的核心实现（一次性执行与可复用命令共用）。
        /// </summary>
        private async Task<int> ExecuteNonQueryCoreAsync(
            string sql,
            CommandType commandType,
            DbParameter[] parameters,
            ReusableCommand reusableCommand,
            CancellationToken cancellationToken)
        {
            // 同步快照上下文（须在任何 await 之前读取），分叉的兄弟异步流可能在此期间改变共享的 AsyncLocal
            // 上下文，await 之后二次读取会绑定到不一致的事务或误判连接释放职责（独立连接泄漏）
            var context = dbAccessContexts.Value;
            var connectionAccessor = context.GetConnectionAccessor();
            var manageConnection = connectionAccessor == null;// 独立获取的连接（无作用域/事务）由本次执行自管归还
            var transaction = context.TransactionManager.CurrentTransaction;

            // 连接始终从当前上下文解析（作用域/事务内取上下文连接，独立执行时借还独立连接）；
            // 租约复用跟随该连接，上下文连接变化时租约重建命令（换连接），跨上下文复用租约无需校验即语义正确
            var connection = await GetOrCreateConnectionAsync(connectionAccessor, cancellationToken).ConfigureAwait(false);

            var operation = nameof(ExecuteNonQueryAsync);
            long startTimestamp = 0;

            try
            {
                // 标记连接为活动状态并开始计时（自此处起纳入 try，借出的连接在任何后续异常下均经 finally 归还）
                startTimestamp = BeginExecution(connection, sql, operation);

                // 获取命令，一次性执行每次新建；复用执行由租约按当前连接与事务配置（连接变化时重建命令跟随上下文）
                var command = reusableCommand != null
                    ? reusableCommand.AcquireCommand(connection, sql, transaction, parameters)
                    : CreateConfiguredCommand(connection, sql, commandType, transaction, parameters);

                try
                {
                    int rowsAffected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

                    RecordExecutionSuccess(operation, sql, startTimestamp);
                    return rowsAffected;
                }
                finally
                {
                    // 一次性执行的命令用完即释放（先解除参数归属）；复用执行的命令由租约持有
                    if (reusableCommand == null)
                        DisposeCommand(command);
                }
            }
            catch (Exception ex)
            {
                RecordExecutionError(operation, ex, startTimestamp);
                throw;
            }
            finally
            {
                // 独立获取的连接（快照无访问器）由本次执行自管归还，租约路径同样如此（租约连接跟随每次执行解析），不依赖执行期间的上下文状态
                if (manageConnection)
                    factory.ConnectionManager.Release(connection);
            }
        }
        #endregion

        #region ExecuteScalar
        /// <summary>
        /// 执行查询 SQL 语句，返回结果集中第一行第一列的值。
        /// <para>返回值遵循 ADO.NET 契约：结果集为空（零行）时返回 null，有行但第一列为 NULL 时返回 <see cref="DBNull.Value"/>（原样透传，不做转换）。</para>
        /// </summary>
        /// <param name="sql">SQL 语句。</param>
        /// <param name="parameters">参数数组。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public Task<object> ExecuteScalarAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
        {
            return ExecuteScalarAsync(sql, CommandType.Text, parameters, cancellationToken);
        }

        /// <summary>
        /// 执行查询 SQL 语句或存储过程，返回结果集中第一行第一列的值。
        /// </summary>
        /// <param name="sql">SQL 语句或存储过程名称。</param>
        /// <param name="commandType">命令类型。</param>
        /// <param name="parameters">参数数组。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public Task<object> ExecuteScalarAsync(string sql, CommandType commandType, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNullOrWhiteSpace(sql, nameof(sql));

            ThrowIfDisposed();
            ValidateParameterCount(parameters);
            EnsureDbAccessContext();

            return ExecuteScalarCoreAsync(sql, commandType, parameters, null, cancellationToken);
        }

        /// <summary>
        /// 经可复用命令租约执行查询 SQL 语句，返回结果集中第一行第一列的值（内部 API，供批量写入的逐条路径使用）。
        /// </summary>
        /// <param name="reusableCommand">可复用命令租约（经 <see cref="ReusableCommandExtensions.CreateReusableCommand"/> 创建）。</param>
        /// <param name="sql">SQL 语句。</param>
        /// <param name="parameters">参数数组。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        internal Task<object> ExecuteScalarAsync(ReusableCommand reusableCommand, string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(reusableCommand, nameof(reusableCommand));
            Guard.ThrowIfNullOrWhiteSpace(sql, nameof(sql));

            ThrowIfDisposed();
            ValidateParameterCount(parameters);
            EnsureDbAccessContext();

            return ExecuteScalarCoreAsync(sql, CommandType.Text, parameters, reusableCommand, cancellationToken);
        }

        /// <summary>
        /// 执行标量查询的核心实现（一次性执行与可复用命令共用）。
        /// </summary>
        private async Task<object> ExecuteScalarCoreAsync(
            string sql,
            CommandType commandType,
            DbParameter[] parameters,
            ReusableCommand reusableCommand,
            CancellationToken cancellationToken)
        {
            // 同步快照上下文（须在任何 await 之前读取），分叉的兄弟异步流可能在此期间改变共享的 AsyncLocal
            // 上下文，await 之后二次读取会绑定到不一致的事务或误判连接释放职责（独立连接泄漏）
            var context = dbAccessContexts.Value;
            var connectionAccessor = context.GetConnectionAccessor();
            var manageConnection = connectionAccessor == null;// 独立获取的连接（无作用域/事务）由本次执行自管归还
            var transaction = context.TransactionManager.CurrentTransaction;

            // 连接始终从当前上下文解析（作用域/事务内取上下文连接，独立执行时借还独立连接）；
            // 租约复用跟随该连接，上下文连接变化时租约重建命令（换连接），跨上下文复用租约无需校验即语义正确
            var connection = await GetOrCreateConnectionAsync(connectionAccessor, cancellationToken).ConfigureAwait(false);

            var operation = nameof(ExecuteScalarAsync);
            long startTimestamp = 0;

            try
            {
                // 标记连接为活动状态并开始计时（自此处起纳入 try，借出的连接在任何后续异常下均经 finally 归还）
                startTimestamp = BeginExecution(connection, sql, operation);

                // 获取命令，一次性执行每次新建；复用执行由租约按当前连接与事务配置（连接变化时重建命令跟随上下文）
                var command = reusableCommand != null
                    ? reusableCommand.AcquireCommand(connection, sql, transaction, parameters)
                    : CreateConfiguredCommand(connection, sql, commandType, transaction, parameters);

                try
                {
                    object result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

                    RecordExecutionSuccess(operation, sql, startTimestamp);
                    return result;
                }
                finally
                {
                    // 一次性执行的命令用完即释放（先解除参数归属）；复用执行的命令由租约持有
                    if (reusableCommand == null)
                        DisposeCommand(command);
                }
            }
            catch (Exception ex)
            {
                RecordExecutionError(operation, ex, startTimestamp);
                throw;
            }
            finally
            {
                // 独立获取的连接（快照无访问器）由本次执行自管归还，租约路径同样如此（租约连接跟随每次执行解析），不依赖执行期间的上下文状态
                if (manageConnection)
                    factory.ConnectionManager.Release(connection);
            }
        }
        #endregion

        #region ExecuteReader
        /// <summary>
        /// 执行查询 SQL 语句。
        /// <para>连接的生命周期由框架自动管理，存在事务或连接作用域时连接不会自动释放，由事务管理器或连接作用域
        /// 管理器负责；不存在时连接在读取器释放时自动释放或回收到连接池。</para>
        /// </summary>
        /// <param name="sql">SQL 语句。</param>
        /// <param name="parameters">参数数组。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public Task<DbDataReader> ExecuteReaderAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
        {
            return ExecuteReaderAsync(sql, CommandType.Text, parameters, cancellationToken);
        }

        /// <summary>
        /// 执行查询 SQL 语句或存储过程。
        /// <para>连接的生命周期由框架自动管理，存在事务或连接作用域时连接不会自动释放，由事务管理器或连接作用域
        /// 管理器负责；不存在时连接在读取器释放时自动释放或回收到连接池。</para>
        /// </summary>
        /// <param name="sql">SQL 语句或存储过程名称。</param>
        /// <param name="commandType">命令类型。</param>
        /// <param name="parameters">参数数组。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public Task<DbDataReader> ExecuteReaderAsync(string sql, CommandType commandType, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNullOrWhiteSpace(sql, nameof(sql));

            ThrowIfDisposed();
            ValidateParameterCount(parameters);
            EnsureDbAccessContext();

            return ExecuteReaderCoreAsync(sql, commandType, parameters, cancellationToken);
        }

        /// <summary>
        /// 执行读取器查询的核心实现。
        /// </summary>
        private async Task<DbDataReader> ExecuteReaderCoreAsync(string sql, CommandType commandType, DbParameter[] parameters, CancellationToken cancellationToken)
        {
            // 同步快照上下文（须在任何 await 之前读取），分叉的兄弟异步流可能在此期间改变共享的 AsyncLocal
            // 上下文，await 之后二次读取会绑定到不一致的事务或误判连接释放职责（独立连接泄漏）
            var context = dbAccessContexts.Value;
            var connectionAccessor = context.GetConnectionAccessor();
            var transaction = context.TransactionManager.CurrentTransaction;
            var manageConnection = connectionAccessor == null;// 只有不在事务或连接作用域中时（独立获取连接），才由读取器管理连接的释放

            var connection = await GetOrCreateConnectionAsync(connectionAccessor, cancellationToken).ConfigureAwait(false);

            var operation = nameof(ExecuteReaderAsync);
            long startTimestamp = 0;
            DbCommand command = null;
            bool readerReturned = false;

            try
            {
                // 标记连接为活动状态并开始计时（自此处起纳入 try，借出的连接在任何后续异常下均经 finally 归还）
                startTimestamp = BeginExecution(connection, sql, operation);

                command = CreateConfiguredCommand(connection, sql, commandType, transaction, parameters);
                var innerDataReader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

                // 由 DbDataReaderWrapper 管理连接和命令的生命周期
                var dataReader = new DbDataReaderWrapper(innerDataReader, connection, command, manageConnection);

                RecordExecutionSuccess(operation, sql, startTimestamp);
                readerReturned = true;
                return dataReader;
            }
            catch (Exception ex)
            {
                RecordExecutionError(operation, ex, startTimestamp);

                // 执行失败时包装器尚未接管命令生命周期，需在此显式释放，避免异常路径泄漏 DbCommand
                DisposeCommand(command);
                throw;
            }
            finally
            {
                // 读取器成功返回后连接与命令由包装器接管；未返回时归还独立获取的连接
                if (!readerReturned && manageConnection)
                    factory.ConnectionManager.Release(connection);
            }
        }
        #endregion

        #region ExecuteDataSet
        /// <summary>
        /// 执行查询 SQL 语句。
        /// </summary>
        /// <param name="sql">SQL 语句。</param>
        /// <param name="parameters">参数数组。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public Task<DataSet> ExecuteDataSetAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
        {
            return ExecuteDataSetAsync(sql, CommandType.Text, parameters, cancellationToken);
        }

        /// <summary>
        /// 执行查询 SQL 语句或存储过程。
        /// </summary>
        /// <param name="sql">SQL 语句或存储过程名称。</param>
        /// <param name="commandType">命令类型。</param>
        /// <param name="parameters">参数数组。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        public Task<DataSet> ExecuteDataSetAsync(string sql, CommandType commandType, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNullOrWhiteSpace(sql, nameof(sql));

            ThrowIfDisposed();
            ValidateParameterCount(parameters);
            EnsureDbAccessContext();

            return ExecuteDataSetCoreAsync(sql, commandType, parameters, cancellationToken);
        }

        /// <summary>
        /// 执行数据集查询的核心实现。
        /// </summary>
        private async Task<DataSet> ExecuteDataSetCoreAsync(string sql, CommandType commandType, DbParameter[] parameters, CancellationToken cancellationToken)
        {
            var adapter = ProviderFactory.DbProviderFactory.CreateDataAdapter();
            if (adapter == null)
                throw new NotSupportedException($"当前的提供程序不支持 DbDataAdapter，DataSet 系列方法不可用。");

            // 同步快照上下文（须在任何 await 之前读取），分叉的兄弟异步流可能在此期间改变共享的 AsyncLocal
            // 上下文，await 之后二次读取会绑定到不一致的事务或误判连接释放职责（独立连接泄漏）
            var context = dbAccessContexts.Value;
            var connectionAccessor = context.GetConnectionAccessor();
            var manageConnection = connectionAccessor == null;// 独立获取的连接（无作用域/事务）由本次执行自管归还
            var transaction = context.TransactionManager.CurrentTransaction;

            var connection = await GetOrCreateConnectionAsync(connectionAccessor, cancellationToken).ConfigureAwait(false);

            var operation = nameof(ExecuteDataSetAsync);
            long startTimestamp = 0;

            try
            {
                // 标记连接为活动状态并开始计时（自此处起纳入 try，借出的连接在任何后续异常下均经 finally 归还）
                startTimestamp = BeginExecution(connection, sql, operation);

                return await Task.Run(() =>
                {
                    var command = CreateConfiguredCommand(connection, sql, commandType, transaction, parameters);
                    try
                    {
                        var dataSet = new DataSet();
                        using (adapter)
                        {
                            // 执行 SQL 语句；如果连接未打开，Fill 方法会隐式打开并关闭连接，
                            // 连接在调用 Fill 前已打开时 Fill 方法不会关闭连接
                            adapter.SelectCommand = command;
                            adapter.Fill(dataSet);

                            // 须在适配器释放前解除归属（仅 Clear 不 Dispose，释放由 finally 统一收口）：
                            // 适配器 Dispose 会连带释放 SelectCommand，SQLite 等驱动进入 finally 后已禁止访问
                            // 参数集合，其容错 Clear 失效，此处是成功路径唯一有效的归属解除点
                            command.Parameters.Clear();
                        }

                        RecordExecutionSuccess(operation, sql, startTimestamp);
                        return dataSet;
                    }
                    finally
                    {
                        // 适配器 Dispose 会连带释放 SelectCommand（BCL 行为），此处容错清理仅覆盖失败路径，
                        // 命令已被连带释放时归属随释放消失，跳过 Clear 仅执行幂等 Dispose
                        try
                        {
                            command.Parameters.Clear();
                        }
                        catch (ObjectDisposedException)
                        {
                        }

                        command.Dispose();
                    }
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                RecordExecutionError(operation, ex, startTimestamp);
                throw;
            }
            finally
            {
                // 独立获取的连接（快照无访问器）由本次执行自管归还，不依赖执行期间的上下文状态
                if (connectionAccessor == null)
                    factory.ConnectionManager.Release(connection);
            }
        }
        #endregion

        #region OTel
        /// <summary>
        /// 标记连接为活动状态，开始 SQL 执行 span 与指标计时。
        /// </summary>
        /// <param name="connection">连接。</param>
        /// <param name="sql">SQL 语句。</param>
        /// <param name="operation">操作名称（如 ExecuteNonQuery），作为 span 的 db.operation tag。</param>
        /// <returns>指标计时的起始时间戳。</returns>
        private long BeginExecution(DbConnection connection, string sql, string operation)
        {
            // 非 wrapper 连接没有追踪记录（无 ConnectionId 可对应），跳过标记，
            // 避免对不存在的 id（如 Guid.Empty）反复输出误导性告警
            if (connection is DbConnectionWrapper dbConnectionWrapper)
                connectionTracker?.MarkActive(dbConnectionWrapper.ConnectionId, sql);

            // 开始 SQL 执行 span（承载 SQL 文本供慢 SQL 定位）；未接监听器时返回 null，
            // 跳过 AsyncLocal 写入（写会复制执行上下文，未接监听时是纯开销）
            var activity = DbAccessActivitySource.StartExecution(metricsProviderName, operation, sql);
            if (activity != null)
                currentExecutionActivity.Value = activity;

            return StopwatchClock.ElapsedTicks;
        }

        /// <summary>
        /// 记录一次成功执行的 SQL 指标，并结束 SQL 执行 span（状态 Ok）；耗时达到慢查询阈值时输出告警日志。
        /// </summary>
        /// <param name="operation">操作名称（如 ExecuteNonQuery）。</param>
        /// <param name="sql">SQL 命令文本（用于慢查询告警）。</param>
        /// <param name="startTimestamp">起始时间戳。</param>
        private void RecordExecutionSuccess(string operation, string sql, long startTimestamp)
        {
            StopExecutionActivity(ActivityStatusCode.Ok);

            var duration = StopwatchClock.GetDurationFrom(startTimestamp);
            DbAccessMetrics.RecordSqlExecution(
                metricsProviderName,
                operation,
                duration.TotalSeconds);

            // 耗时达到慢查询阈值时经诊断日志输出 SQL 文本（阈值未设置时零操作）
            DbAccessDiagnostics.WarnIfSlowQuery(operation, sql, duration);
        }

        /// <summary>
        /// 记录一次失败执行的 SQL 指标，并结束 SQL 执行 span（状态 Error，附带异常详情）。
        /// </summary>
        /// <param name="operation">操作名称（如 ExecuteNonQuery）。</param>
        /// <param name="exception">执行抛出的异常。</param>
        /// <param name="startTimestamp">起始时间戳。</param>
        private void RecordExecutionError(string operation, Exception exception, long startTimestamp)
        {
            StopExecutionActivity(ActivityStatusCode.Error, exception);

            DbAccessMetrics.RecordSqlExecution(
                metricsProviderName,
                operation,
                StopwatchClock.GetDurationFrom(startTimestamp).TotalSeconds,
                exception);
        }

        /// <summary>
        /// 结束当前异步调用链上的 SQL 执行 span，设置状态、Stop 并复位。
        /// <para>成功与异常路径均经由 RecordExecutionSuccess / RecordExecutionError 触发，保证 span 必被 Stop。</para>
        /// </summary>
        /// <param name="status">span 结束状态。</param>
        /// <param name="exception">失败时的异常；status 为 Error 且非 null 时在 span 上记录 exception 事件与 error.type tag。</param>
        private void StopExecutionActivity(ActivityStatusCode status, Exception exception = null)
        {
            var activity = currentExecutionActivity.Value;
            if (activity == null)
                return;

            currentExecutionActivity.Value = null;

            // 失败 span 在 Stop 前记录 exception 事件与 error.type tag，异常信息随 span 导出
            if (status == ActivityStatusCode.Error && exception != null)
                DbAccessActivitySource.RecordException(activity, exception);

            activity.SetStatus(status);
            activity.Stop();

            // 恢复 Current 到父级，避免已 Stop 的 span 污染调用方后续 span 的父子关系
            if (Activity.Current == activity)
                Activity.Current = activity.Parent;
        }
        #endregion

        #region 释放资源
        /// <summary>
        /// 释放资源。
        /// </summary>
        /// <param name="disposing">是否释放托管资源。</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                // 释放所有线程（异步流）的上下文资源
                foreach (var pair in allContexts)
                {
                    allContexts.TryRemove(pair.Key, out _);

                    // 弱引用目标可能已被回收（分叉的异步流早已结束），跳过即可
                    if (!pair.Value.TryGetTarget(out var context))
                        continue;

                    // 释放连接作用域管理器，作用域内连接的释放异常已由连接包装器内部处理（DisposeInternal）
                    var scopeManager = context.ConnectionScopeManager;
                    scopeManager?.Dispose();

                    // 释放事务管理器，回滚与事务释放的异常已在事务包装器内部处理（DisposeRoot/DisposeChild）
                    var transManager = context.TransactionManager;
                    transManager?.Dispose();
                }

                dbAccessContexts.Value = null;
            }
        }
        #endregion
    }
}
