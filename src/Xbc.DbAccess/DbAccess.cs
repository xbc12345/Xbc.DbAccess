using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using Xbc.DbAccess.Diagnostics;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 数据库访问实现，提供 SQL 执行、连接作用域与事务管理能力。
    /// <para>连接与事务经 AsyncLocal 上下文路由到当前异步调用链，执行入口在返回 Task 前同步初始化上下文，
    /// async 方法内的写入会随方法返回而丢失。</para>
    /// <para>同一实例禁止以 Task.WhenAll 等方式并发开启事务或在事务、连接作用域内并发执行，
    /// 分叉的异步流共享执行上下文与同一连接，并发事务会相互嵌套产生部分提交，并发命令会被驱动拒绝</para>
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
            /// 获取当前连接，事务管理器优先级最高，其次为连接作用域管理器，两者均无活动连接时返回 null。
            /// </summary>
            public DbConnection GetCurrentConnection()
            {
                return GetConnectionAccessor()?.CurrentConnection;
            }

            /// <summary>
            /// 获取当前连接访问器，事务管理器优先级最高，其次为连接作用域管理器，两者均无活动连接时返回 null。
            /// </summary>
            public IDbConnectionAccessor GetConnectionAccessor()
            {
                var transManager = TransactionManager;
                if (transManager?.CurrentConnection != null)
                    return transManager;

                var scopeManager = ConnectionScopeManager;
                if (scopeManager?.CurrentConnection != null)
                    return scopeManager;

                return null;
            }
        }

        private readonly IDbConnectionTracker connectionTracker;
        private readonly IDbAccessFactory factory;

        private readonly AsyncLocal<DbAccessContext> dbAccessContexts = new AsyncLocal<DbAccessContext>();// 使用 AsyncLocal 支持异步上下文传播

        // 以弱引用登记所有上下文供 Dispose 排空；分叉的异步流结束后上下文可被回收，登记表不随请求量无限增长
        private readonly ConcurrentDictionary<int, WeakReference<DbAccessContext>> allContexts
            = new ConcurrentDictionary<int, WeakReference<DbAccessContext>>();

        private int contextSequence;// 登记表唯一键
        private int sweepBaseline = 64; // 登记规模达到基线两倍时清扫一次，并发竞态下清扫幂等
        private readonly string metricsProviderName;// 指标使用的提供程序名称
        private readonly AsyncLocal<Activity> currentExecutionActivity = new AsyncLocal<Activity>();// 当前异步调用链上的 SQL 执行 span（AsyncLocal 隔离并发执行流，未接 listener 时为 null）

        /// <inheritdoc />
        public DbAccessProviderFactory ProviderFactory => factory.ProviderFactory;

        /// <inheritdoc />
        public IDbAccessFactory Factory => factory;

        /// <inheritdoc />
        public int? CommandTimeout { get; set; }

        internal DbAccess(IDbAccessFactory factory, IDbConnectionTracker connectionTracker)
        {
            this.factory = factory;
            this.connectionTracker = connectionTracker;

            // 解析指标使用的提供程序名称
            metricsProviderName = DbAccessMetrics.GetProviderName(ProviderFactory.DbProviderFactory);
        }

        /// <summary>
        /// 确保数据库访问上下文已创建。
        /// <para>AsyncLocal 的写入必须发生在返回 Task 前的调用者上下文中，放入 async 方法内部会随方法返回而丢失，
        /// 导致事务与作用域内的后续执行无法路由事务连接，所有开启上下文的入口均在 async 逻辑之前同步调用本方法。</para>
        /// </summary>
        private void EnsureDbAccessContext()
        {
            if (dbAccessContexts.Value == null)
            {
                var context = new DbAccessContext()
                {
                    ConnectionScopeManager = new DbConnectionScopeManager(factory.ConnectionManager),
                    TransactionManager = new NestedDbTransactionManager(factory.ConnectionManager, ProviderFactory.SqlDialect.Savepoint),
                };

                // 初始化当前线程（AsyncLocal）的上下文，并登记到 allContexts 以便释放时统一释放（弱引用 + 惰性清扫）
                dbAccessContexts.Value = context;
                var sequence = Interlocked.Increment(ref contextSequence);
                allContexts.TryAdd(sequence, new WeakReference<DbAccessContext>(context));

                // 入口虽然检查过未释放，但从检查到登记完成之间，Dispose 可能在另一线程已经排空结束，刚登记的上下文会漏网；
                // 所以登记完再补一次检查，若已释放就就地清理刚建的资源并抛 ObjectDisposedException
                if (IsDisposed)
                {
                    dbAccessContexts.Value = null;
                    context.ConnectionScopeManager.Dispose();
                    context.TransactionManager.Dispose();
                    throw new ObjectDisposedException(GetType().ToString());
                }

                // 死引用惰性清扫：仅移除目标已回收的弱引用，活引用原地保留，与 Dispose 排空（活引用照常释放）、并发登记互不干扰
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

#if DEBUG
        internal void EnsureDbAccessContextForTest()
        {
            EnsureDbAccessContext();
        }
#endif

        /// <summary>
        /// 获取或创建连接，优先使用入口快照的连接访问器（事务/连接作用域路由），无访问器时从连接管理器获取独立连接，后者无论成败均记录获取耗时指标。
        /// </summary>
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

        #region 连接作用域和事务
        /// <inheritdoc />
        public Task<DbConnectionScope> BeginConnectionScopeAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            EnsureDbAccessContext();

            var scopeId = Guid.NewGuid();
            var currentContext = dbAccessContexts.Value;

            // 如果当前已开启了事务，使用事务中的连接来开启连接作用域
            var transactionConnection = currentContext.TransactionManager.CurrentConnection;
            if (transactionConnection != null)
                return currentContext.ConnectionScopeManager.CreateScopeAsync(transactionConnection, scopeId, cancellationToken);
            else
                return currentContext.ConnectionScopeManager.CreateScopeAsync(scopeId, cancellationToken);
        }

        /// <inheritdoc />
        public Task<DbTransaction> BeginTransactionAsync(IsolationLevel isolationLevel = IsolationLevel.Unspecified, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            EnsureDbAccessContext();

            var scopeId = Guid.NewGuid();
            var currentContext = dbAccessContexts.Value;

            // 如果当前已开启了连接作用域，使用作用域中的连接来开启事务
            var scopeConnection = currentContext.ConnectionScopeManager.CurrentConnection;
            if (scopeConnection != null)
                return currentContext.TransactionManager.BeginTransactionAsync(scopeConnection, scopeId, isolationLevel, cancellationToken);
            else
                return currentContext.TransactionManager.BeginTransactionAsync(scopeId, isolationLevel, cancellationToken);
        }
        #endregion

        #region 辅助方法
        /// <summary>
        /// 校验参数数量不超过当前方言单语句的参数上限，超限抛 <see cref="InvalidOperationException"/>。
        /// </summary>
        private void ValidateParameterCount(DbParameter[] parameters)
        {
            if (parameters == null || parameters.Length == 0)
                return;

            var maxParameterCount = ProviderFactory.SqlDialect.MaxParameterCount;
            if (parameters.Length > maxParameterCount)
                throw new InvalidOperationException($"参数数量 {parameters.Length} 超出方言上限 {maxParameterCount}。");
        }

        /// <summary>
        /// 创建命令并装配 SQL、命令类型、参数与事务，再应用提供程序级配置与命令超时。
        /// </summary>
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
                    // 嵌套事务需解包为内部事务再绑定，否则会抛异常
                    if (transaction is NestedDbTransaction transactionWrapper)
                        command.Transaction = transactionWrapper.InnerTransaction;
                    else
                        command.Transaction = transaction;
                }

                // 应用提供程序级配置（如 Oracle 的 BindByName）
                ProviderFactory.ConfigureCommand(command);

                // 应用实例级命令超时（null 时不覆盖驱动默认值）
                if (CommandTimeout.HasValue)
                    command.CommandTimeout = CommandTimeout.Value;

                return command;
            }
            catch
            {
                // 装配中断的命令先解除参数归属再释放，使调用方持有的参数数组可再次提交执行
                DisposeCommand(command);
                throw;
            }
        }

        /// <summary>
        /// 释放一次性命令，先清空参数集合解除归属，使调用方持有的参数数组可再次提交执行。
        /// </summary>
        private void DisposeCommand(DbCommand command)
        {
            if (command == null)
                return;

            command.Parameters.Clear();
            command.Dispose();
        }
        #endregion

        #region ExecuteNonQuery
        /// <inheritdoc />
        public Task<int> ExecuteNonQueryAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
        {
            return ExecuteNonQueryAsync(sql, CommandType.Text, parameters, cancellationToken);
        }

        /// <inheritdoc />
        public Task<int> ExecuteNonQueryAsync(string sql, CommandType commandType, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNullOrWhiteSpace(sql, nameof(sql));

            ThrowIfDisposed();
            ValidateParameterCount(parameters);
            EnsureDbAccessContext();

            return ExecuteNonQueryCoreAsync(sql, commandType, parameters, null, cancellationToken);
        }

        /// <summary>
        /// 经可复用命令租约执行非查询 SQL 语句，返回受影响的行数。
        /// </summary>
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
        /// 执行非查询语句，一次性执行与可复用命令两个入口共用。
        /// </summary>
        private async Task<int> ExecuteNonQueryCoreAsync(string sql, CommandType commandType, DbParameter[] parameters, ReusableCommand reusableCommand, CancellationToken cancellationToken)
        {
            // 须在任何 await 之前同步快照上下文，并发异步流可能改变共享的 AsyncLocal，二次读取会绑定不一致的事务或误判释放职责
            var context = dbAccessContexts.Value;
            var connectionAccessor = context.GetConnectionAccessor();
            var manageConnection = connectionAccessor == null;
            var transaction = context.TransactionManager.CurrentTransaction;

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
                    // 一次性执行的命令由本次执行释放，租约执行的命令由租约释放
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
                // 独立获取的连接（快照无访问器）由本次执行自管归还，不依赖执行期间的上下文状态
                if (manageConnection)
                    factory.ConnectionManager.Release(connection);
            }
        }
        #endregion

        #region ExecuteScalar
        /// <inheritdoc />
        public Task<object> ExecuteScalarAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
        {
            return ExecuteScalarAsync(sql, CommandType.Text, parameters, cancellationToken);
        }

        /// <inheritdoc />
        public Task<object> ExecuteScalarAsync(string sql, CommandType commandType, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNullOrWhiteSpace(sql, nameof(sql));

            ThrowIfDisposed();
            ValidateParameterCount(parameters);
            EnsureDbAccessContext();

            return ExecuteScalarCoreAsync(sql, commandType, parameters, null, cancellationToken);
        }

        /// <summary>
        /// 经可复用命令租约执行查询 SQL 语句，返回结果集中第一行第一列的值。
        /// </summary>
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
        /// 执行标量查询，一次性执行与可复用命令两个入口共用。
        /// </summary>
        private async Task<object> ExecuteScalarCoreAsync(string sql, CommandType commandType, DbParameter[] parameters, ReusableCommand reusableCommand, CancellationToken cancellationToken)
        {
            // 须在任何 await 之前同步快照上下文，并发异步流可能改变共享的 AsyncLocal，二次读取会绑定不一致的事务或误判释放职责
            var context = dbAccessContexts.Value;
            var connectionAccessor = context.GetConnectionAccessor();
            var manageConnection = connectionAccessor == null;
            var transaction = context.TransactionManager.CurrentTransaction;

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
                    // 一次性执行的命令由本次执行释放，租约执行的命令由租约释放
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
                // 独立获取的连接（快照无访问器）由本次执行自管归还，不依赖执行期间的上下文状态
                if (manageConnection)
                    factory.ConnectionManager.Release(connection);
            }
        }
        #endregion

        #region ExecuteReader
        /// <inheritdoc />
        public Task<DbDataReader> ExecuteReaderAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
        {
            return ExecuteReaderAsync(sql, CommandType.Text, parameters, cancellationToken);
        }

        /// <inheritdoc />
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
            // 须在任何 await 之前同步快照上下文，并发异步流可能改变共享的 AsyncLocal，二次读取会绑定不一致的事务或误判释放职责
            var context = dbAccessContexts.Value;
            var connectionAccessor = context.GetConnectionAccessor();
            var transaction = context.TransactionManager.CurrentTransaction;
            var manageConnection = connectionAccessor == null;

            var connection = await GetOrCreateConnectionAsync(connectionAccessor, cancellationToken).ConfigureAwait(false);
            var operation = nameof(ExecuteReaderAsync);
            long startTimestamp = 0;
            DbCommand command = null;
            bool readerReturned = false;// 是否成功返回读取器，用于判断是否需要归还连接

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
                DisposeCommand(command);
                throw;
            }
            finally
            {
                // 读取器成功返回后连接由 DbDataReaderWrapper 接管，未返回时归还独立获取的连接
                if (!readerReturned && manageConnection)
                    factory.ConnectionManager.Release(connection);
            }
        }
        #endregion

        #region ExecuteDataSet
        /// <inheritdoc />
        public Task<DataSet> ExecuteDataSetAsync(string sql, DbParameter[] parameters = null, CancellationToken cancellationToken = default)
        {
            return ExecuteDataSetAsync(sql, CommandType.Text, parameters, cancellationToken);
        }

        /// <inheritdoc />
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
                throw new NotSupportedException($"当前的提供程序 '{ProviderFactory.DbProviderFactory.GetType()}' 不支持 DbDataAdapter。");

            // 须在任何 await 之前同步快照上下文，并发异步流可能改变共享的 AsyncLocal，二次读取会绑定不一致的事务或误判释放职责
            var context = dbAccessContexts.Value;
            var connectionAccessor = context.GetConnectionAccessor();
            var manageConnection = connectionAccessor == null;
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
                            // Fill 对未打开的连接会隐式打开并在结束时关闭，已打开的连接则保持打开不关闭
                            adapter.SelectCommand = command;
                            adapter.Fill(dataSet);

                            // 适配器 Dispose 会连带释放 SelectCommand 并禁止再访问参数集合，归属解除须在释放前完成，
                            // 此处是成功路径唯一有效的解除点（仅 Clear，Dispose 由 finally 统一收口）
                            command.Parameters.Clear();
                        }

                        RecordExecutionSuccess(operation, sql, startTimestamp);
                        return dataSet;
                    }
                    finally
                    {
                        // 成功路径的归属已在 Fill 后解除，此处是失败路径的有效解除点；命令被适配器连带释放时，
                        // 多数驱动的 Clear 为空操作，严格驱动抛 ObjectDisposedException 被吞，后续 Dispose 幂等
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
        /// 标记连接为活动状态，开始 SQL 执行 span 与指标计时，返回计时起始时间戳。
        /// </summary>
        private long BeginExecution(DbConnection connection, string sql, string operation)
        {
            // 非 DbConnectionWrapper 连接无追踪记录（无 ConnectionId），跳过标记
            if (connection is DbConnectionWrapper dbConnectionWrapper)
                connectionTracker?.MarkActive(dbConnectionWrapper.ConnectionId, sql);

            // 开始 SQL 执行 span（未接监听器时为 null，跳过 AsyncLocal 写入，避免纯开销的上下文复制）
            var activity = DbAccessActivitySource.StartExecution(metricsProviderName, operation, sql);
            if (activity != null)
                currentExecutionActivity.Value = activity;

            return StopwatchClock.ElapsedTicks;
        }

        /// <summary>
        /// 记录一次成功执行的 SQL 指标并结束 SQL 执行 span（状态 Ok），耗时达到慢查询阈值时输出告警日志。
        /// </summary>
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
        /// 记录一次失败执行的 SQL 指标并结束 SQL 执行 span（状态 Error，附带异常详情）。
        /// </summary>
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
        /// </summary>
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
        /// <inheritdoc />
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
