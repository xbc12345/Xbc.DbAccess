using System.Collections.Concurrent;
using System.Data.Common;
using Xbc.DbAccess.Diagnostics;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 池化连接管理器，通过复用空闲连接降低数据库建连开销。
    /// <para>以信号量限制同时在借的连接数，每次借用消耗一个名额，归还入池时返还；等待名额的请求由连接回收或销毁时返还唤醒，不做超时轮询。</para>
    /// <para>借用时先用空闲连接，无可用空闲连接时才新建，名额先扣后取；预热/回补连接入池时不消耗名额（免费库存），被首次借出时才消耗名额，名额数恒等于 MaxPoolSize 减在借连接数。</para>
    /// <para>MaxPoolSize 限制同时在借的连接数，存活连接总数最多可达 MinPoolSize + MaxPoolSize，超限库存由空闲清理与超龄淘汰收敛。</para>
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

        private readonly SemaphoreSlim semaphore;// 可用连接名额信号量，总名额 MaxPoolSize
        private int refillStage;// 库存回补进行中标记，0 空闲 1 进行中（预热与定时清理回调可能并发触发，防重入）
        private readonly string validationQuery;// 健康检查命令文本（SELECT 1 附加方言 FROM 子句，如 Oracle 的 FROM DUAL）
        private readonly string sessionStateResetCommand;// 会话状态重置命令（按方言提供，回池时执行；null 表示该方言无复位命令）
        private readonly Timer cleanupTimer;// 清理定时器
        private readonly Statistics statistics;// 统计信息

        /// <summary>
        /// 初始化池化连接管理器。
        /// </summary>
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
            sessionStateResetCommand = sqlDialect?.SessionStateResetCommand;

            // 初始可用名额为 MaxPoolSize（预创建连接是免费库存，不占用名额）
            semaphore = new SemaphoreSlim(poolOptions.MaxPoolSize, poolOptions.MaxPoolSize);

            // 启动清理定时器
            cleanupTimer = new Timer(_ => CleanupIdleConnections(),
                null,
                poolOptions.CleanupInterval,
                poolOptions.CleanupInterval);
        }

        #region 预创建连接池
        /// <summary>
        /// 将预创建/回补的连接放入空闲队列（免费库存）。
        /// </summary>
        private void EnqueuePrecreatedConnection(PoolingDbConnection connection)
        {
            // 释放后 CurrentCount 仍可能读到释放前的值，复查 IsDisposed 防止连接滞留在无人排空的空闲队列
            if (IsDisposed || semaphore.CurrentCount == 0)
            {
                // 退订事件后销毁，不计入请求结局统计，名额从未消耗无需归还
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
        /// 异步回补空闲库存至 <see cref="DbConnectionPoolOptions.MinPoolSize"/>，首个借用（预热）与定时清理末尾共用。
        /// </summary>
        private void RefillPoolToMinPoolSize()
        {
            if (IsDisposed || poolOptions.MinPoolSize == 0)
                return;

            // 缺口为启动时快照，并发归还造成的少量过量由空闲清理收敛；防重入标记保证同一时刻只有一轮回补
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
                            connection = await CreateAndOpenConnectionAsync(CancellationToken.None).ConfigureAwait(false) as PoolingDbConnection;
                            EnqueuePrecreatedConnection(connection);
                        }
                        catch (Exception ex)
                        {
                            // Open 失败已由基类自清理（connection 为 null）；入池环节抛异常时连接尚未入池（追踪器可注入），在此兜底销毁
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
        /// <inheritdoc />
        /// <remarks>池满载时阻塞等待连接归还或销毁唤醒，超过等待超时仍无名额则抛 <see cref="PoolingDbConnectionExhaustedException"/>。</remarks>
        public override async Task<DbConnection> GetOrCreateAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            RefillPoolToMinPoolSize();// 库存不足时后台异步回补（兼首借预热），不阻塞借用

            statistics.RecordRequest();
            var startTimestamp = StopwatchClock.ElapsedTicks;

            // 无竞争快速路径：Wait(0) 有名额立即取走，无名额立即失败不阻塞
            if (semaphore.Wait(0))
                return await GetIdleOrCreateAsync(startTimestamp, cancellationToken).ConfigureAwait(false);

            // 满载时阻塞等待名额，由连接回收或销毁唤醒
            statistics.RecordQueued();

            bool acquired;
            try
            {
                acquired = await semaphore.WaitAsync(poolOptions.ConnectionWaitTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                statistics.RecordCancelled();
                statistics.RecordCancelledWhileQueued();
                throw;
            }
            catch (Exception ex)
            {
                // 排队阶段非取消异常（如管理器释放竞态使信号量已释放）不计入创建失败；异常原样传播给借用方，仅记日志留痕
                DbAccessDiagnosticLog.Warn(nameof(PoolingDbConnectionManager), "等待可用连接时发生非取消异常：{Exception}。", ex);
                throw;
            }

            // 超时仍无名额：记录连接池耗尽并抛出
            if (!acquired)
            {
                statistics.RecordExhausted();
                throw new PoolingDbConnectionExhaustedException(poolOptions.MaxPoolSize);
            }

            // 取得名额后与快速路径相同
            return await GetIdleOrCreateAsync(startTimestamp, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 已持有名额时获取连接，优先复用空闲连接，队列为空时创建新连接。
        /// </summary>
        private async Task<DbConnection> GetIdleOrCreateAsync(long startTimestamp, CancellationToken cancellationToken)
        {
            try
            {
                var connection = await TryGetIdleConnectionAsync(cancellationToken).ConfigureAwait(false);
                if (connection != null)
                {
                    // 登记与命中记账，与创建路径对称，请求结局记账统一由本方法完成
                    activeConnections.TryAdd(connection.ConnectionId, connection);
                    connectionTracker.MarkReacquired(connection.ConnectionId, StopwatchClock.GetDurationFrom(startTimestamp).TotalMilliseconds);
                    statistics.RecordHitIdle();
                    return connection;
                }
            }
            catch (OperationCanceledException)
            {
                // 空闲激活阶段借用者取消，TryGetIdleConnectionAsync 已销毁中断的连接
                RecordCancelledWithCleanup();
                throw;
            }

            PoolingDbConnection newConnection;
            try
            {
                newConnection = await CreateAndOpenConnectionAsync(cancellationToken).ConfigureAwait(false) as PoolingDbConnection;
            }
            catch (OperationCanceledException)
            {
                // 创建阶段借用者取消，CreateAndOpenConnectionAsync 已静默销毁中断的连接
                RecordCancelledWithCleanup();
                throw;
            }
            catch
            {
                statistics.RecordCreateFailed();
                ReturnSlotSafely();// 创建失败，归还名额
                throw;
            }

            activeConnections.TryAdd(newConnection.ConnectionId, newConnection);
            connectionTracker.StartTracking(newConnection.ConnectionId, ManagerId, StopwatchClock.GetDurationFrom(startTimestamp).TotalMilliseconds);
            statistics.RecordCreated();
            return newConnection;
        }

        /// <summary>
        /// 记账取消请求与中断连接销毁并归还名额，取消与销毁两笔必须成对。
        /// </summary>
        private void RecordCancelledWithCleanup()
        {
            statistics.RecordCancelled();
            statistics.RecordDestroyedByCancellation();
            ReturnSlotSafely();
        }

        /// <inheritdoc />
        protected override DbConnectionWrapper CreateDbConnectionWrapper()
        {
            var innerConnection = providerFactory.CreateConnection();
            var poolingDbConnection = new PoolingDbConnection(innerConnection)
            {
                ConnectionString = connectionOptions.ConnectionString
            };
            poolingDbConnection.Recycled += Connection_Recycled;
            poolingDbConnection.LifecycleEnded += Connection_LifecycleEnded;
            return poolingDbConnection;
        }

        /// <summary>
        /// 从空闲队列取出连接并激活为可用状态，激活失败的连接销毁跳过，队列耗尽返回 null，
        /// 借用者取消时销毁中断的连接并抛出 <see cref="OperationCanceledException"/>；登记与命中记账由调用方完成。
        /// </summary>
        private async Task<PoolingDbConnection> TryGetIdleConnectionAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested && idleConnections.TryDequeue(out var connection))
            {
                if (connection.IsDisposed)
                    continue;

                // 超过最大寿命的空闲连接直接销毁：NAT/负载均衡器静默断链的僵尸连接空闲时长不可见，只能靠总寿命拦截
                if (poolOptions.MaxLifetime > TimeSpan.Zero && connection.Age > poolOptions.MaxLifetime)
                {
                    connection.ActualDispose();
                    continue;
                }

                // 激活异常视同激活失败，连接不在活动连接字典，ActualDispose 不归还名额，无双重归还
                bool activated = false;
                try
                {
                    activated = await connection.ActivateAsync(
                        poolOptions.ValidationSkipInterval,
                        poolOptions.MaintenanceCommandTimeout,
                        validationQuery,
                        cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // 借用者取消中止获取：中断的连接状态未知必须销毁，向上传播由 GetIdleOrCreateAsync 统一记账
                    connection.ActualDispose();
                    throw;
                }
                catch (Exception ex)
                {
                    // 其他激活异常视同激活失败（如空闲连接重开时驱动报网络故障），转由下方统一销毁后继续尝试下一条
                    DbAccessDiagnosticLog.Warn(nameof(PoolingDbConnectionManager), "激活空闲连接失败：{Exception}。", ex);
                }

                if (!activated)
                {
                    // 激活连接失败时，实际释放连接资源，同时触发生命周期结束事件
                    connection.ActualDispose();
                    continue;
                }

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

            // 管理器已释放时直接释放连接
            if (IsDisposed)
            {
                DestroyConnection(connection);
                return;
            }

            // 先移除活动字典再走各出口：移除即宣告本路径自行归还名额（每个出口显式归还），
            // 后续销毁触发的生命周期事件在判别闸查不到此连接，只会记统计不会重复归还；
            // 移除若放在销毁之后，事件层会先归还名额，出口再显式归还一次，同一名额被还两次
            activeConnections.TryRemove(connectionId, out _);

            // 超过最大寿命的连接不入池，先归还名额后销毁（一直被借用的长寿命连接在归还时淘汰，新连接由下次借用现场创建）；
            // 销毁经生命周期结束事件计入 TotalReleased，销毁异常不吞掉已归还的名额
            if (poolOptions.MaxLifetime > TimeSpan.Zero && connection.Age > poolOptions.MaxLifetime)
            {
                ReturnSlotSafely();
                connection.ActualDispose();
                return;
            }

            // 入池前执行方言重置命令清理会话残留（临时表、SET 选项等），在归还线程同步执行避免拖慢快速路径，每次借还周期恰好执行一次；
            // 重置失败视同连接失效销毁（带残留的连接不得入池），销毁经生命周期结束事件同样计入 TotalReleased
            if (poolOptions.EnableSessionStateReset && !string.IsNullOrEmpty(sessionStateResetCommand))
            {
                try
                {
                    connection.ResetSessionState(sessionStateResetCommand, poolOptions.MaintenanceCommandTimeout);
                }
                catch
                {
                    ReturnSlotSafely();
                    connection.ActualDispose();
                    return;
                }
            }

            connectionTracker.MarkRecycled(connectionId);
            statistics.RecordRecycled();

            // 归还收尾期间管理器可能已释放，入队前复查；
            // 复查后仍有无锁窗口，滞留连接由 GC 兜底（释放中名额无需归还，信号量随管理器销毁）
            if (IsDisposed)
            {
                DestroyConnection(connection);
                return;
            }

            // 刷新空闲计时起点（会话重置耗时不计入空闲），先置已回收状态再入队，借用者出队看到的始终是已回收状态；
            // 入队时连接物理状态可能是 Open、Broken 或 Closed
            connection.MarkRecycledState();
            idleConnections.Enqueue(connection);

            // 必须先入队再归还名额，先归还会令等待者转而创建新连接，存活连接数超出上限
            ReturnSlotSafely();
        }
        #endregion

        #region 释放连接
        /// <summary>
        /// 物理销毁指定的连接（退订事件、结束追踪）。仅在管理器已释放后调用，销毁不涉及名额归还（信号量已随管理器销毁）。
        /// </summary>
        private void DestroyConnection(PoolingDbConnection connection)
        {
            // 取消订阅事件，避免调用 ActualDispose 方法时触发事件
            connection.LifecycleEnded -= Connection_LifecycleEnded;

            // 事件已退订，需显式结束追踪，否则追踪记录会永久滞留在追踪器中
            connectionTracker.EndTracking(connection.ConnectionId);
            connection.ActualDispose();
        }

        /// <summary>
        /// 连接生命周期结束事件处理。
        /// </summary>
        private void Connection_LifecycleEnded(object sender, Guid connectionId)
        {
            if (sender is not PoolingDbConnection)
                return;

            // 所有到达此处的销毁统一先结束追踪（对未追踪的 id 是无害空操作），各分支只做各自的差异收尾
            connectionTracker.EndTracking(connectionId);

            // 释放中的连接已由 Dispose 流程统一销毁并结束追踪，迟到的释放事件跳过，避免操作已清空的集合与已销毁的信号量
            if (IsDisposed)
                return;

            // 名额归还的唯一判别闸：要不要在这里还名额，取决于销毁那一刻连接是否在借用中。
            // 字典查得到 = 借用方持有期间直接销毁的连接，名额未还，销毁即归还，仅两种来源：
            // 带未完成事务/enlist 的连接被回池防护销毁，或内部误调 ActualDispose（框架外部不可调用）；
            // 查不到 = 名额早已归还（回收时显式归还或预创建从未占用），只记销毁统计。
            if (activeConnections.TryRemove(connectionId, out _))
            {
                ReturnSlotSafely();
            }
            else
            {
                // 池内连接（空闲或归还途中），名额早就还过了或从未占过，只记销毁统计
                statistics.RecordReleased();
            }
        }

        /// <summary>
        /// 归还连接名额。调用方的 IsDisposed 检查与 Dispose 流程的 semaphore.Dispose() 之间无锁，
        /// 归还落在 Dispose 之后会抛 <see cref="ObjectDisposedException"/>，此处吞掉以保证归还安全。
        /// </summary>
        private void ReturnSlotSafely()
        {
            try
            {
                semaphore.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        /// <inheritdoc />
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

            // 管理器已释放时直接释放连接
            if (IsDisposed)
            {
                DestroyConnection(poolingConnection);
                return;
            }

            poolingConnection.Dispose();
        }
        #endregion

        #region 清理连接
        /// <summary>
        /// 清理空闲超时的连接，保留 MinPoolSize 下限，单轮限量处理避免拖累正常业务。
        /// </summary>
        private void CleanupIdleConnections()
        {
            if (IsDisposed)
                return;

            try
            {
                var processedCount = 0;// 已处理连接数
                var breakConnectionId = Guid.Empty;// 边界标记，用于跳出循环

                while (processedCount < poolOptions.MaxPoolSize && idleConnections.TryDequeue(out var connection))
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
                            breakConnectionId = connection.ConnectionId;// 第一次保留连接时记录其 ID 作为边界标记
                        else if (connection.ConnectionId == breakConnectionId)
                            break;// 绕行一圈回到边界连接即终止
                    }
                }

                // Dispose 等待超时放弃后继续释放，本轮处理期间重新入队的保留连接无人再清理，在此补排空覆盖该窗口
                if (IsDisposed)
                {
                    while (idleConnections.TryDequeue(out var connection))
                    {
                        DestroyConnection(connection);
                    }

                    return;
                }

                // 清理后空闲库存可能因超龄淘汰塌陷到 MinPoolSize 之下，异步回补维持下限
                RefillPoolToMinPoolSize();
            }
            catch (Exception ex)
            {
                DbAccessDiagnosticLog.Error(nameof(PoolingDbConnectionManager), "清理空闲连接时发生异常：{Exception}。", ex);
            }
        }
        #endregion

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                // 停止定时器并等待在途回调结束，最长等 3 秒；超时放弃等待，回调把保留连接重新入队的残留由其末尾补排空覆盖
                var waitHandle = new ManualResetEvent(false);
                cleanupTimer.Dispose(waitHandle);
                waitHandle.WaitOne(TimeSpan.FromSeconds(3));
                waitHandle.Dispose();

                // 清理活动连接
                foreach (var connection in activeConnections.Values)
                {
                    DestroyConnection(connection);
                }

                // 使用中释放属调用方误用（.NET 惯例为未定义行为），入口守卫已拒绝新请求，此处仅做单次排空
                while (idleConnections.TryDequeue(out var idle))
                {
                    DestroyConnection(idle);
                }

                // 释放信号量
                semaphore.Dispose();
            }
        }

        #region 连接统计信息
        /// <inheritdoc />
        public override IDbConnectionStatistics GetStatistics()
        {
            ThrowIfDisposed();
            return statistics.GetSnapshot(activeConnections.Count, idleConnections.Count);
        }

        /// <summary>
        /// 连接统计信息。
        /// </summary>
        private class Statistics
        {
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
            private long totalCancelledWhileQueued;
            private long totalDestroyedByCancellation;

            public Statistics(bool isEnabled, int minPoolSize, int maxPoolSize)
            {
                this.isEnabled = isEnabled;
                this.minPoolSize = minPoolSize;
                this.maxPoolSize = maxPoolSize;
            }

            public void RecordRequest()
            {
                if (isEnabled)
                    Interlocked.Increment(ref totalRequests);
            }

            public void RecordCreated()
            {
                if (isEnabled)
                    Interlocked.Increment(ref totalCreated);
            }

            public void RecordCreateFailed()
            {
                if (isEnabled)
                    Interlocked.Increment(ref totalCreateFailed);
            }

            public void RecordReleased()
            {
                if (isEnabled)
                    Interlocked.Increment(ref totalReleased);
            }

            public void RecordHitIdle()
            {
                if (isEnabled)
                    Interlocked.Increment(ref totalHits);
            }

            public void RecordRecycled()
            {
                if (isEnabled)
                    Interlocked.Increment(ref totalRecycled);
            }
            public void RecordExhausted()
            {
                if (isEnabled)
                    Interlocked.Increment(ref totalExhausted);
            }

            public void RecordQueued()
            {
                if (isEnabled)
                    Interlocked.Increment(ref totalQueued);
            }

            public void RecordCancelled()
            {
                if (isEnabled)
                    Interlocked.Increment(ref totalCancelled);
            }

            public void RecordCancelledWhileQueued()
            {
                if (isEnabled)
                    Interlocked.Increment(ref totalCancelledWhileQueued);
            }

            public void RecordDestroyedByCancellation()
            {
                if (isEnabled)
                    Interlocked.Increment(ref totalDestroyedByCancellation);
            }

            /// <summary>
            /// 获取统计信息快照。
            /// </summary>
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
                    TotalCancelledWhileQueued = Interlocked.Read(ref totalCancelledWhileQueued),
                    TotalDestroyedByCancellation = Interlocked.Read(ref totalDestroyedByCancellation),
                };
            }
        }
        #endregion
    }
}
