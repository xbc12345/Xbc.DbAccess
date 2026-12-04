using System.Collections.Concurrent;
using System.Data.Common;
using Xbc.DbAccess.Diagnostics;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 池化连接管理器，维护连接池以复用连接。
    /// <para>以信号量限制同时在借的连接数，每次借用消耗一个名额，归还入池时返还；等待名额由连接回收或销毁时返还唤醒，不做超时轮询。</para>
    /// <para>借用时先用空闲连接，无可用空闲连接时才新建，名额先扣后取；预热/回补连接不消耗名额（免费库存），由首个借用者消耗，名额数恒等于 MaxPoolSize 减在借连接数。</para>
    /// <para>MaxPoolSize 限制同时在借的连接数，空闲免费库存不计入该上限，存活连接总数最多可达 MinPoolSize + MaxPoolSize，超限库存由空闲清理与超龄淘汰收敛。</para>
    /// <para>MinPoolSize 决定预热创建的连接数并作为空闲清理下限；定时清理后库存低于下限时异步回补。</para>
    /// </summary>
    internal sealed class PoolingDbConnectionManager : DbConnectionManagerBase
    {
        private readonly DbConnectionPoolOptions poolOptions;

        // 空闲连接队列
        private readonly ConcurrentQueue<PoolingDbConnection> idleConnections
            = new ConcurrentQueue<PoolingDbConnection>();

        // 活动连接字典，键为 ConnectionId，值为 PoolingDbConnection
        private readonly ConcurrentDictionary<Guid, PoolingDbConnection> activeConnections
            = new ConcurrentDictionary<Guid, PoolingDbConnection>();

        // 可用连接名额信号量，总名额 MaxPoolSize，限制同时在借的连接数；
        // 预创建的空闲连接不占名额（免费库存），其首个借用者消耗名额，回收连接归还名额
        private readonly SemaphoreSlim connectionSemaphore;
        private int poolWarmupStage;// 预创建懒预热标记，0 为未开始，1 为已开始或已完成（含超时后转按需创建）
        private int refillStage;// 库存回补进行中标记，0 空闲 1 进行中（定时器回调可能重叠执行，防并发回补）
        private readonly string validationQuery;// 健康检查命令文本（SELECT 1 附加方言 FROM 子句，如 Oracle 的 FROM DUAL）
        private readonly string sessionStateResetCommand;// 会话状态重置命令（按方言提供，回池时执行；null 表示该方言无复位命令）
        private readonly Timer cleanupTimer;// 清理定时器
        private readonly Statistics statistics;// 统计信息

        /// <summary>
        /// 初始化池化连接管理器。
        /// </summary>
        /// <param name="connectionOptions">连接选项。</param>
        /// <param name="providerFactory">提供程序工厂。</param>
        /// <param name="connectionTracker">连接追踪器。</param>
        /// <param name="sqlDialect">SQL 方言，用于生成方言正确的健康检查命令与会话状态重置命令；null 时退回 SELECT 1 且不重置会话状态。</param>
        public PoolingDbConnectionManager(
            DbConnectionOptions connectionOptions,
            DbProviderFactory providerFactory,
            IDbConnectionTracker connectionTracker,
            ISqlDialect sqlDialect = null)
            : base(connectionOptions, providerFactory, connectionTracker)
        {
            poolOptions = connectionOptions.PoolOptions ?? new DbConnectionPoolOptions();
            poolOptions.Validate();

            // 初始化统计信息
            statistics = new Statistics(connectionOptions.EnableStatistics, poolOptions.MinPoolSize, poolOptions.MaxPoolSize);

            // SELECT 1 对 Oracle（23c 之前）不是合法语句，需附加方言的 FROM 子句
            validationQuery = "SELECT 1" + (sqlDialect?.ScalarSelectFromClause ?? string.Empty);

            // 会话状态重置命令按方言提供（null 表示该方言未提供重置命令，当前内置方言均未提供，会话残留由应用自行管理）
            sessionStateResetCommand = sqlDialect?.SessionStateResetCommand;

            // 初始可用名额全部为可创建余量（预创建连接是免费库存，不占用名额，见类注释的账目模型）
            connectionSemaphore = new SemaphoreSlim(poolOptions.MaxPoolSize, poolOptions.MaxPoolSize);

            // 启动清理定时器
            cleanupTimer = new Timer(_ => CleanupIdleConnections(),
                null,
                poolOptions.CleanupInterval,
                poolOptions.CleanupInterval);
        }

        #region 预创建连接池
        /// <summary>
        /// 按需预热连接池（预创建 MinPoolSize 个空闲连接）。
        /// <para>预创建移出构造函数以避免阻塞构造，首个借用请求触发同步预热；并发请求经 Exchange 去重后
        /// 跳过预热直接按需创建，不等待预热完成。已预热稳态经 volatile 读快速返回（借用热路径无原子写）。</para>
        /// <para>预热是尽力而为的库存优化，不承载容量语义（容量由名额信号量独立保证）。</para>
        /// </summary>
        private void EnsurePoolWarmedUp()
        {
            // 已预热后的稳态每次借用仅一次 volatile 读，Exchange 是原子写不放在稳态热路径上
            if (poolOptions.MinPoolSize == 0 || Volatile.Read(ref poolWarmupStage) == 1)
                return;

            // Exchange 原子去重保证预热仅执行一次，并发借用只有首个执行预热，其余跳过直接按需创建
            if (Interlocked.Exchange(ref poolWarmupStage, 1) == 1)
                return;

            InitializePool();
        }

        /// <summary>
        /// 预创建 <see cref="DbConnectionPoolOptions.MinPoolSize"/> 个空闲连接，首次借用请求时同步触发（不阻塞构造）。
        /// <para>最长阻塞 30 秒并记录超时日志；单条连接创建失败仅记录日志并跳过，后续按需创建。</para>
        /// </summary>
        private void InitializePool()
        {
            var tasks = new List<Task>();
            for (int i = 0; i < poolOptions.MinPoolSize; i++)
            {
                tasks.Add(Task.Run(async () =>
                {
                    // 管理器已释放即停止建连（提前退出省无谓建连开销）
                    if (IsDisposed)
                        return;

                    PoolingDbConnection connection = null;

                    try
                    {
                        connection = await CreateActiveConnectionAsync(CancellationToken.None).ConfigureAwait(false) as PoolingDbConnection;
                        EnqueuePrecreatedConnection(connection);
                    }
                    catch (Exception ex)
                    {
                        // Open 失败已由基类自清理（connection 为 null）；入库环节抛异常时连接尚未入库（追踪器可注入），在此兜底销毁
                        connection?.ActualDispose();
                        DbAccessDiagnosticLog.Error(nameof(PoolingDbConnectionManager), "初始化数据库连接池时发生异常：{Exception}。", ex);
                    }
                }));
            }

            if (!Task.WaitAll(tasks.ToArray(), TimeSpan.FromSeconds(30)))
                DbAccessDiagnosticLog.Warn(nameof(PoolingDbConnectionManager), "预创建数据库连接池超过 30 秒仍未完成，未完成的连接将转入按需创建。");
        }

        /// <summary>
        /// 预创建/回补连接入库（免费库存，不消耗名额）：管理器已释放或名额耗尽时直接销毁，否则标记回收后入空闲队列。
        /// <para>入库前复查 <see cref="DisposableBase.IsDisposed"/>：释放后 <see cref="SemaphoreSlim.CurrentCount"/>
        /// 仍可能读到释放前的值，不复查会把连接滞留在无人排空的空闲队列。</para>
        /// <para>名额判定与入库间无原子性，极端并发可能短暂超限少量库存，由空闲清理与超龄淘汰收敛；不计入请求结局统计。</para>
        /// </summary>
        private void EnqueuePrecreatedConnection(PoolingDbConnection connection)
        {
            if (IsDisposed || connectionSemaphore.CurrentCount == 0)
            {
                connection.LifecycleEnded -= Connection_LifecycleEnded;
                connection.ActualDispose();
                return;
            }

            // 先追踪再入队：并发借用者取走刚入队的连接时 MarkReacquired 才有追踪记录可更新
            connectionTracker.StartTracking(connection.ConnectionId, ManagerId, 0);
            connectionTracker.MarkRecycled(connection.ConnectionId);
            connection.MarkRecycledState();
            idleConnections.Enqueue(connection);
        }

        /// <summary>
        /// 异步回补空闲库存至 <see cref="DbConnectionPoolOptions.MinPoolSize"/>。
        /// <para>定时清理末尾触发（超龄淘汰不受下限保护，低流量下库存会塌陷）；回补任务在后台执行、不等待完成，
        /// 建连耗时不会阻塞清理回调；防重入标记保证同一时刻只有一轮回补；缺口启动时快照，并发归还造成的少量过量由空闲清理收敛。</para>
        /// </summary>
        private void RefillPoolToMinPoolSize()
        {
            if (IsDisposed || poolOptions.MinPoolSize == 0 || Volatile.Read(ref poolWarmupStage) == 0)
                return;

            int deficit = poolOptions.MinPoolSize - idleConnections.Count;
            if (deficit <= 0 || Interlocked.CompareExchange(ref refillStage, 1, 0) != 0)
                return;

            Task.Run(async () =>
            {
                try
                {
                    // 管理器已释放即停止建连（提前退出省无谓建连开销）
                    if (IsDisposed)
                        return;

                    for (int i = 0; i < deficit; i++)
                    {

                        PoolingDbConnection connection = null;
                        try
                        {
                            connection = await CreateActiveConnectionAsync(CancellationToken.None).ConfigureAwait(false) as PoolingDbConnection;
                            EnqueuePrecreatedConnection(connection);
                        }
                        catch (Exception ex)
                        {
                            // Open 失败已由基类自清理（connection 为 null）；入库环节抛异常时连接尚未入库（追踪器可注入），在此兜底销毁
                            connection?.ActualDispose();
                            DbAccessDiagnosticLog.Error(nameof(PoolingDbConnectionManager), "回补连接池库存时发生异常：{Exception}。", ex);
                        }
                    }
                }
                finally
                {
                    Volatile.Write(ref refillStage, 0);
                }
            });
        }
        #endregion

        #region 获取或创建连接
        /// <summary>
        /// 获取或创建连接，优先复用空闲连接。
        /// <para>池满载时阻塞等待连接归还或销毁唤醒；超过等待超时仍无名额则抛 <see cref="PoolingDbConnectionExhaustedException"/>。</para>
        /// </summary>
        /// <param name="cancellationToken">取消令牌。</param>
        public override async Task<DbConnection> GetOrCreateAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            EnsurePoolWarmedUp();

            statistics.RecordRequest();
            var startTimestamp = StopwatchClock.ElapsedTicks;

            // 无竞争时走非阻塞快速路径
            if (connectionSemaphore.Wait(0))// 有名额立即取走，无名额立即失败，不阻塞
                return await GetIdleOrCreateAsync(startTimestamp, cancellationToken).ConfigureAwait(false);

            // 满载时阻塞等待名额，由连接回收或销毁唤醒
            statistics.RecordQueued();
            bool isAcquired;

            try
            {
                isAcquired = await connectionSemaphore.WaitAsync(poolOptions.ConnectionWaitTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                statistics.RecordCancelled();
                throw;
            }

            if (!isAcquired)
            {
                statistics.RecordExhausted();
                throw new PoolingDbConnectionExhaustedException(poolOptions.MaxPoolSize);
            }

            // 取得许可证后与快速路径相同
            return await GetIdleOrCreateAsync(startTimestamp, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 已持有许可证时获取连接，优先复用空闲连接，队列为空时创建新连接。
        /// </summary>
        /// <param name="startTimestamp">获取连接的起始时间戳，用于记录真实耗时。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        private async Task<DbConnection> GetIdleOrCreateAsync(long startTimestamp, CancellationToken cancellationToken)
        {
            var connection = await TryGetIdleConnectionAsync(startTimestamp, cancellationToken).ConfigureAwait(false);
            if (connection != null)
                return connection;

            PoolingDbConnection newConnection;

            try
            {
                newConnection = await CreateActiveConnectionAsync(cancellationToken).ConfigureAwait(false) as PoolingDbConnection;
            }
            catch (OperationCanceledException)
            {
                statistics.RecordCancelled();
                statistics.RecordDestroyedByCancellation();
                ReleaseLicenseSafely();// 取消与失败同样归还许可证
                throw;
            }
            catch
            {
                statistics.RecordCreateFailed();
                ReleaseLicenseSafely();// 创建失败，归还许可证
                throw;
            }

            // 登记与记账环节不进上方 catch，连接已计入活动集合，吞异常会经活动销毁分支叠加归还造成超发
            activeConnections.TryAdd(newConnection.ConnectionId, newConnection);
            connectionTracker.StartTracking(newConnection.ConnectionId, ManagerId, StopwatchClock.GetDurationFrom(startTimestamp).TotalMilliseconds);
            statistics.RecordCreated();
            return newConnection;
        }

        /// <summary>
        /// 创建 <see cref="PoolingDbConnection"/> 包装器实例。
        /// </summary>
        protected override DbConnectionWrapper CreateDbConnectionWrapper()
        {
            var innerConnection = providerFactory.CreateConnection();
            var newConnection = new PoolingDbConnection(innerConnection)
            {
                ConnectionString = connectionOptions.ConnectionString
            };
            newConnection.Recycled += Connection_Recycled;
            newConnection.LifecycleEnded += Connection_LifecycleEnded;
            return newConnection;
        }

        /// <summary>
        /// 尝试从空闲连接队列获取连接。
        /// </summary>
        /// <param name="startTimestamp">获取连接的起始时间戳，用于记录耗时。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>获取到的连接，若队列中无可用连接则返回 null。</returns>
        private async Task<PoolingDbConnection> TryGetIdleConnectionAsync(long startTimestamp, CancellationToken cancellationToken)
        {
            while (idleConnections.TryDequeue(out var connection))
            {
                if (connection.IsDisposed)
                    continue;

                // 超过最大寿命的空闲连接直接销毁，防止 NAT/负载均衡器静默断链的僵尸连接流入借用者。
                // 空闲连接不占名额（回收时已归还 / 预创建从未消耗），销毁无需归还名额
                if (poolOptions.MaxLifetime > TimeSpan.Zero && connection.Age > poolOptions.MaxLifetime)
                {
                    connection.ActualDispose();
                    continue;
                }

                // 激活异常视同激活失败，连接不在活动集合，ActualDispose 不归还许可证，无双重归还
                bool activated = false;
                try
                {
                    activated = await connection.ActivateAsync(
                        poolOptions.ValidationSkipInterval,
                        poolOptions.MaintenanceCommandTimeout,
                        validationQuery,
                        cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // 忽略激活连接时发生的异常，视同激活失败；借用者取消单列统计，便于评估取消对健康连接的误杀
                    if (ex is OperationCanceledException)
                        statistics.RecordDestroyedByCancellation();
                }

                if (!activated)
                {
                    // 激活连接失败时，实际释放连接资源，同时触发生命周期结束事件
                    connection.ActualDispose();
                    continue;
                }

                // 登记与记账环节不进 catch，连接已计入活动集合，吞异常会按失败路径归还许可证造成超发
                activeConnections.TryAdd(connection.ConnectionId, connection);
                connectionTracker.MarkReacquired(connection.ConnectionId, StopwatchClock.GetDurationFrom(startTimestamp).TotalMilliseconds);
                statistics.RecordHitIdle();
                return connection;
            }

            return null;
        }
        #endregion

        #region 回收连接
        /// <summary>
        /// 连接回收事件处理。
        /// </summary>
        private void Connection_Recycled(object sender, Guid connectionId)
        {
            if (sender is not PoolingDbConnection connection)
                return;

            // 管理器已释放时直接释放连接，不入池
            if (IsDisposed)
            {
                DisposeConnection(connection);
                return;
            }

            // 从活动连接中移除
            activeConnections.TryRemove(connectionId, out _);

            // 连接已被释放（并发下 ActualDispose 可能晚于 Recycled 事件），不入队，仅归还许可证为可创建余量。
            // 当前调用图中本分支不可达，Active 状态下的 ActualDispose 均经创建失败退订（OnConnectionCreationFailed）、
            // 管理器释放退订（DisposeConnection）或 HasPendingTransaction 同线程销毁（先于 Recycled 事件触发），
            // 不会在 Recycled 事件之后再触发归还。作为纵深防御保留，防止未来新增 ActualDispose 调用者导致许可证双重归还
            if (connection.IsDisposed)
            {
                ReleaseLicenseSafely();
                return;
            }

            // 超过最大寿命的连接不入池，归还许可证为可创建余量后销毁换新（一直被借用的长寿命连接在归还时淘汰），
            // 由下一个借用者现场重建；销毁经生命周期结束事件统计并结束追踪，无需在此重复记账。
            // 先归还后销毁，销毁异常不吞掉已归还的名额，避免许可证泄漏
            if (poolOptions.MaxLifetime > TimeSpan.Zero && connection.Age > poolOptions.MaxLifetime)
            {
                ReleaseLicenseSafely();
                connection.ActualDispose();
                return;
            }

            // 入池前按方言执行重置命令清理临时表、SET 选项等会话残留，方言未提供命令时为无操作；
            // 在归还线程同步执行而非借用线程，避免拖慢快速路径，且每次借还周期恰好执行一次；
            // 重置失败视同连接失效销毁换新，带残留的连接不得入池
            if (poolOptions.EnableSessionStateReset && !string.IsNullOrEmpty(sessionStateResetCommand))
            {
                try
                {
                    connection.ResetSessionState(sessionStateResetCommand, poolOptions.MaintenanceCommandTimeout);
                }
                catch
                {
                    ReleaseLicenseSafely();
                    connection.ActualDispose();
                    return;
                }
            }

            // 空闲计时自归还起算（在会话重置完成后刷新，重置耗时同样不计入空闲）
            connectionTracker.MarkRecycled(connectionId);
            connection.RestartIdleClock();
            statistics.RecordRecycled();

            // 归还收尾期间管理器可能已释放，入队前复查；复查后仍有无锁窗口，滞留连接由 GC 兜底；
            // 释放中名额无需归还（信号量随管理器销毁），直接销毁连接
            if (IsDisposed)
            {
                DisposeConnection(connection);
                return;
            }

            // 入队时连接状态可能是 Open、Broken 或 Closed
            idleConnections.Enqueue(connection);

            // 必须先入队再归还许可证，先归还会令等待者转而创建新连接，存活连接数超出上限
            ReleaseLicenseSafely();
        }

        /// <summary>
        /// 释放单个连接，退订事件、结束追踪并实际释放资源（仅供管理器内部释放路径调用）。
        /// </summary>
        /// <param name="connection">要释放的连接。</param>
        private void DisposeConnection(PoolingDbConnection connection)
        {
            // 取消订阅事件，避免调用 ActualDispose 方法时触发事件
            connection.LifecycleEnded -= Connection_LifecycleEnded;

            // 事件已退订，需显式结束追踪，否则追踪记录会永久滞留在追踪器中
            connectionTracker.EndTracking(connection.ConnectionId);
            connection.ActualDispose();
        }
        #endregion

        #region 释放连接
        /// <summary>
        /// 连接生命周期结束事件处理。
        /// </summary>
        private void Connection_LifecycleEnded(object sender, Guid connectionId)
        {
            if (sender is not PoolingDbConnection)
                return;

            // 所有到达此处的销毁统一先结束追踪（对未追踪的 id 是无害空操作），各分支只做各自的差异收尾
            connectionTracker.EndTracking(connectionId);

            // 正在释放时跳过，Dispose 会先销毁连接再释放信号量，守卫前置避免窗口期对已清空的集合与已销毁的信号量继续操作；
            // 释放竞态窗口内经 ActualDispose 到达此处的连接，追踪已在上一步结束，不会永久滞留
            if (IsDisposed)
                return;

            // 该 TryRemove 是许可证归还的唯一判别闸。活动连接销毁（借用方持有的连接未走回池）时移除成功，说明名额尚未归还，在此归还；
            // 回池路径（Recycled 处理器）已先行移除字典并显式归还名额，移除失败只统计不归还。
            // 两处归还以此互斥为前提，新增销毁路径时必须二选一（先移除字典走显式归还，或直接 ActualDispose 走本闸），勿双重归还
            if (activeConnections.TryRemove(connectionId, out _))
            {
                // 销毁的是活动连接，归还其借用名额唤醒等待者
                ReleaseLicenseSafely();
            }
            else
            {
                // 销毁的是空闲连接，名额已在回收或预创建时归还，无需再归还
                statistics.RecordReleased();
            }
        }

        /// <summary>
        /// 归还连接名额许可证；信号量随管理器并发释放已销毁时吞掉 <see cref="ObjectDisposedException"/>，
        /// 覆盖入口状态检查与 Release 之间无锁的竞态窗口。
        /// </summary>
        private void ReleaseLicenseSafely()
        {
            try
            {
                connectionSemaphore.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        /// <summary>
        /// 释放指定的连接。
        /// </summary>
        /// <param name="connection">要释放的连接。</param>
        public override void Release(DbConnection connection)
        {
            if (connection == null)
                return;

            // 直接调用 Dispose 方法，池化连接会自动返回其所属连接池
            if (connection is not PoolingDbConnection poolingConnection)
            {
                DbAccessDiagnosticLog.Warn(nameof(PoolingDbConnectionManager), "释放的连接不是池化连接，已忽略：{ConnectionType}。", connection.GetType().ToString());
                return;
            }

            // 管理器释放中无法入池，直接销毁归还的连接防滞留，与回收事件的释放中分支同语义；已销毁的连接 ActualDispose 幂等直接返回
            if (IsDisposed)
            {
                DisposeConnection(poolingConnection);
                return;
            }

            poolingConnection.Dispose();
        }
        #endregion

        #region 清理连接
        /// <summary>
        /// 定时清理超时的空闲连接（保留 MinPoolSize 下限），单次限量处理，避免影响正常业务。
        /// </summary>
        private void CleanupIdleConnections()
        {
            if (IsDisposed)
                return;

            try
            {
                const int maxCheckCount = 100;// 单次最多检查 100 个
                var processedCount = 0;// 已处理连接数
                var breakConnectionId = Guid.Empty;// 边界标记，用于跳出循环

                while (processedCount < maxCheckCount && idleConnections.TryDequeue(out var connection))
                {
                    processedCount++;

                    if (connection.IsDisposed)
                        continue;

                    // 当前空闲连接数 = idleConnections.Count + 1（含当前连接）
                    int currentIdleCount = idleConnections.Count + 1;

                    // 超过最大寿命的连接无条件清理，寿命上限优先于 MinPoolSize 下限
                    bool lifetimeExpired = poolOptions.MaxLifetime > TimeSpan.Zero && connection.Age > poolOptions.MaxLifetime;
                    bool idleExpired = connection.IdleDuration > poolOptions.MaxIdleTime && currentIdleCount > poolOptions.MinPoolSize;

                    if (lifetimeExpired || idleExpired)
                    {
                        connection.ActualDispose();
                    }
                    else
                    {
                        // 保留连接，重新入队
                        idleConnections.Enqueue(connection);

                        if (breakConnectionId == Guid.Empty)
                        {
                            // 第一次保留连接时记录其 ID 作为边界标记
                            breakConnectionId = connection.ConnectionId;
                        }
                        else if (connection.ConnectionId == breakConnectionId)
                        {
                            // 绕行一圈回到边界连接即终止
                            break;
                        }
                    }
                }

                // Dispose 等待超时放弃后继续释放，本轮处理期间重新入队的保留连接无人再清理，在此补排空兜住该窗口
                if (IsDisposed)
                {
                    while (idleConnections.TryDequeue(out var connection))
                    {
                        DisposeConnection(connection);
                    }

                    return;
                }

                // 清理后空闲库存可能因超龄淘汰塌陷到 MinPoolSize 之下，异步回补兜住下限
                RefillPoolToMinPoolSize();
            }
            catch (Exception ex)
            {
                DbAccessDiagnosticLog.Error(nameof(PoolingDbConnectionManager), "清理空闲连接时发生异常：{Exception}。", ex);
            }
        }
        #endregion

        /// <summary>
        /// 释放资源。
        /// </summary>
        /// <param name="disposing">是否释放托管资源。</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                // 停止定时器并等待在途回调结束，最长等 3 秒；超时放弃等待，回调把保留连接重新入队的残留由其末尾补排空兜住
                var waitHandle = new ManualResetEvent(false);
                cleanupTimer.Dispose(waitHandle);
                waitHandle.WaitOne(TimeSpan.FromSeconds(3));
                waitHandle.Dispose();

                // 清理活动连接
                foreach (var connection in activeConnections.Values)
                {
                    DisposeConnection(connection);
                }

                // 使用中释放属调用方误用（.NET 惯例为未定义行为），入口守卫已拒绝新请求，此处仅做单次排空
                while (idleConnections.TryDequeue(out var idle))
                {
                    DisposeConnection(idle);
                }

                // 释放信号量
                connectionSemaphore.Dispose();
            }
        }

        #region 连接统计信息
        /// <summary>
        /// 获取当前连接池的统计信息。
        /// </summary>
        public override IDbConnectionStatistics GetStatistics()
        {
            ThrowIfDisposed();

            // 活动数/空闲数快照时从集合测量
            return statistics.GetSnapshot(activeConnections.Count, idleConnections.Count);
        }

        /// <summary>
        /// 统计信息。
        /// <para>只维护单调递增的事件累计器；活动/空闲仪表由 GetSnapshot 快照时从集合实时测量传入，恒等式天然成立。</para>
        /// </summary>
        private class Statistics
        {
            // 保持每个属性的顺序不变，与 PoolingDbConnectionStatistics 对应，方便维护
            private readonly bool isEnabled;

            // 通用累计器（单调递增，只计事件）
            private long totalRequests;
            private long totalCreated;
            private long totalCreateFailed;
            private long totalReleased;

            // 连接池累计器（单调递增，只计事件）
            private readonly int minPoolSize;
            private readonly int maxPoolSize;
            private long totalHits;
            private long totalExhausted;
            private long totalQueued;
            private long totalRecycled;
            private long totalCancelled;
            private long totalDestroyedByCancellation;

            public Statistics(bool isEnabled, int minPoolSize, int maxPoolSize)
            {
                this.isEnabled = isEnabled;
                this.minPoolSize = minPoolSize;
                this.maxPoolSize = maxPoolSize;
            }

            /// <summary>
            /// 记录连接请求。
            /// </summary>
            public void RecordRequest()
            {
                if (!isEnabled)
                    return;

                Interlocked.Increment(ref totalRequests);
            }

            /// <summary>
            /// 记录连接创建成功（含预创建与按需创建）。
            /// </summary>
            public void RecordCreated()
            {
                if (!isEnabled)
                    return;

                Interlocked.Increment(ref totalCreated);
            }

            /// <summary>
            /// 记录连接创建失败。
            /// </summary>
            public void RecordCreateFailed()
            {
                if (!isEnabled)
                    return;

                Interlocked.Increment(ref totalCreateFailed);
            }

            /// <summary>
            /// 记录空闲连接销毁（定时清理、激活失败等）。
            /// </summary>
            public void RecordReleased()
            {
                if (!isEnabled)
                    return;

                Interlocked.Increment(ref totalReleased);
            }

            /// <summary>
            /// 记录命中空闲连接。
            /// </summary>
            public void RecordHitIdle()
            {
                if (!isEnabled)
                    return;

                Interlocked.Increment(ref totalHits);
            }

            /// <summary>
            /// 记录连接回收。
            /// </summary>
            public void RecordRecycled()
            {
                if (!isEnabled)
                    return;

                Interlocked.Increment(ref totalRecycled);
            }

            /// <summary>
            /// 记录连接池耗尽。
            /// </summary>
            public void RecordExhausted()
            {
                if (!isEnabled)
                    return;

                Interlocked.Increment(ref totalExhausted);
            }

            /// <summary>
            /// 记录连接排队。
            /// </summary>
            public void RecordQueued()
            {
                if (!isEnabled)
                    return;

                Interlocked.Increment(ref totalQueued);
            }

            /// <summary>
            /// 记录借用者取消的请求（排队等待取消与创建中断取消）。
            /// </summary>
            public void RecordCancelled()
            {
                if (!isEnabled)
                    return;

                Interlocked.Increment(ref totalCancelled);
            }

            /// <summary>
            /// 记录因借用者取消而销毁的连接（激活阶段取消误杀健康空闲连接 / 创建阶段取消中断新建连接）。
            /// </summary>
            public void RecordDestroyedByCancellation()
            {
                if (!isEnabled)
                    return;

                Interlocked.Increment(ref totalDestroyedByCancellation);
            }

            /// <summary>
            /// 获取统计信息快照。
            /// </summary>
            /// <param name="activeCount">活动集合实时计数（调用方测量传入）。</param>
            /// <param name="idleCount">空闲队列实时计数（调用方测量传入）。</param>
            public IDbConnectionStatistics GetSnapshot(int activeCount, int idleCount)
            {
                if (!isEnabled)
                    return null;

                return new PoolingDbConnectionStatistics
                {
                    TotalRequests = Interlocked.Read(ref totalRequests),
                    TotalCreated = Interlocked.Read(ref totalCreated),
                    TotalCreateFailed = Interlocked.Read(ref totalCreateFailed),
                    TotalReleased = Interlocked.Read(ref totalReleased),
                    ActiveConnections = activeCount,
                    MinPoolSize = minPoolSize,
                    MaxPoolSize = maxPoolSize,
                    IdleConnections = idleCount,
                    TotalHits = Interlocked.Read(ref totalHits),
                    TotalRecycled = Interlocked.Read(ref totalRecycled),
                    TotalExhausted = Interlocked.Read(ref totalExhausted),
                    TotalQueued = Interlocked.Read(ref totalQueued),
                    TotalCancelled = Interlocked.Read(ref totalCancelled),
                    TotalDestroyedByCancellation = Interlocked.Read(ref totalDestroyedByCancellation),
                };
            }
        }
        #endregion
    }
}
