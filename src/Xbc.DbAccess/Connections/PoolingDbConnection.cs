using System.Data;
using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 池化连接，由 <see cref="PoolingDbConnectionManager"/> 管理，关闭或释放即归还入池复用，物理销毁由连接池决策。
    /// </summary>
    internal sealed class PoolingDbConnection : DbConnectionWrapper
    {
        // 连接状态机
        private const int State_Created = 0;     // 已创建（尚未打开）
        private const int State_Active = 1;      // 活动状态（已打开，可使用）
        private const int State_Recycling = 2;   // 回收中（正在返回连接池）
        private const int State_Recycled = 3;    // 已回收（在空闲队列中）
        private const int State_Disposed = 4;    // 已释放
        private int state = State_Created;// 新创建的连接初始状态为已创建
        private string initialDatabase;// 初始数据库名称，用于激活时重置数据库上下文
        private volatile DbTransaction pendingTransaction;// 当前挂起的根事务（未完成），用于回收/复用防护
        private volatile bool hasPendingEnlistment;// 连接上是否挂有未解除的 System.Transactions enlist，用于回收/复用防护
        private readonly long createdAtTimestamp = StopwatchClock.ElapsedTicks;// 创建时刻的共享单调时钟时间戳，用于最大寿命判定
        private long lastActiveTimestamp = StopwatchClock.ElapsedTicks;// 初始创建或归还入池时刷新，IdleDuration 自该时刻起算

        /// <summary>
        /// 连接存活时长，用于连接池的最大寿命判定。
        /// </summary>
        internal TimeSpan Age => StopwatchClock.GetDurationFrom(createdAtTimestamp);

        /// <summary>
        /// 距初始创建或最近一次归还入池的时长；连接处于池内空闲时即为空闲时长，用于健康检查跳过间隔与空闲清理判定。
        /// </summary>
        internal TimeSpan IdleDuration => StopwatchClock.GetDurationFrom(Volatile.Read(ref lastActiveTimestamp));

        /// <summary>
        /// 连接回收事件。
        /// </summary>
        public event EventHandler<Guid> Recycled;

        /// <summary>
        /// 连接是否已回收（含回收中）或已释放。
        /// </summary>
        public bool IsRecycled
        {
            get
            {
                int currentState = Volatile.Read(ref state);
                return currentState == State_Recycling || currentState == State_Recycled || currentState == State_Disposed;
            }
        }

        /// <inheritdoc />
        public override bool IsDisposed => Volatile.Read(ref state) == State_Disposed;

        /// <summary>
        /// 初始化池化连接。
        /// </summary>
        public PoolingDbConnection(DbConnection innerConnection) : base(innerConnection)
        {
        }

        #region 打开连接
        /// <inheritdoc />
        public override void Open()
        {
            ThrowIfDisposed();
            ThrowIfRecycled();

            // 首次打开时捕获初始数据库名，供激活时重置数据库上下文
            innerConnection.Open();
            initialDatabase ??= innerConnection.Database;
            SetConnectionStateActive();
        }

        /// <inheritdoc />
        public async override Task OpenAsync(CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            ThrowIfRecycled();

            // 首次打开时捕获初始数据库名，供激活时重置数据库上下文
            await innerConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
            initialDatabase ??= innerConnection.Database;
            SetConnectionStateActive();
        }

        /// <summary>
        /// 设置连接状态为活动状态。
        /// </summary>
        private void SetConnectionStateActive()
        {
            Interlocked.Exchange(ref state, State_Active);
        }
        #endregion

        #region 回收连接
        /// <summary>
        /// 关闭连接（实际上将连接归还到连接池）。
        /// </summary>
        public override void Close()
        {
            ReturnToPool();
        }

        /// <summary>
        /// 释放连接（实际上将连接归还到连接池）。
        /// </summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
                ReturnToPool();
        }

        /// <summary>
        /// 归还连接入口（由 Close/Dispose 调用），防护失败时转销毁而非入池。
        /// </summary>
        private void ReturnToPool()
        {
            // 先尝试从 Active 转 Recycling，未打开过的 Created 连接也允许回收，其余状态（回收中/已回收/已释放）直接返回
            int originalState = Interlocked.CompareExchange(ref state, State_Recycling, State_Active);
            if (originalState != State_Active)
            {
                originalState = Interlocked.CompareExchange(ref state, State_Recycling, State_Created);
                if (originalState != State_Created)
                    return;
            }

            // 带未完成事务或 enlist 的连接禁止回池（会污染下一个借用者），直接销毁
            if (pendingTransaction != null || hasPendingEnlistment)
            {
                ActualDispose();
                return;
            }

            // 回收收尾（刷新空闲计时起点并置已回收状态）由管理器的回收事件完成
            Recycled?.Invoke(this, ConnectionId);
        }

        /// <summary>
        /// 将连接置为已回收状态并刷新空闲计时起点，正常归还与预创建直接入池共用。
        /// </summary>
        internal void MarkRecycledState()
        {
            Interlocked.Exchange(ref lastActiveTimestamp, StopwatchClock.ElapsedTicks);
            Interlocked.Exchange(ref state, State_Recycled);
        }

        /// <summary>
        /// 若连接已回收则抛出 <see cref="PoolingDbConnectionRecycledException"/>。
        /// </summary>
        private void ThrowIfRecycled()
        {
            if (IsRecycled)
                throw new PoolingDbConnectionRecycledException(ConnectionId, $"连接已被回收，连接ID: {ConnectionId}。");
        }
        #endregion

        #region 激活连接
        /// <summary>
        /// 激活并测试连接是否可用，成功返回 true，失败返回 false，借用者取消抛出 <see cref="OperationCanceledException"/>。
        /// </summary>
        /// <param name="skipInterval">空闲时长不超过该值且连接已打开时跳过健康检查直接复用。</param>
        /// <param name="commandTimeout">健康检查命令超时（秒）。</param>
        /// <param name="commandText">健康检查命令文本（按方言提供）。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        internal async Task<bool> ActivateAsync(TimeSpan skipInterval, int commandTimeout, string commandText, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            // 挂事务或 enlist 的连接不可激活复用（正常在回池时已销毁，此处防御竞态窗口），判定失败由连接池销毁重建
            if (pendingTransaction != null || hasPendingEnlistment)
                return false;

            // 连接已打开且空闲时长在跳过间隔内，无需验证直接复用
            if (innerConnection.State == ConnectionState.Open && IdleDuration <= skipInterval)
            {
                try
                {
                    ResetDatabaseContext();// 重置数据库上下文
                    SetConnectionStateActive();// 设置连接状态为 Active
                    return true;
                }
                catch
                {
                    // 重置失败不放弃：关闭后落穿慢速路径修复（重开 + 完整验证），修复失败仍由销毁兜底
                    innerConnection.Close();
                }
            }

            // 需要打开或重新打开连接
            switch (innerConnection.State)
            {
                case ConnectionState.Closed:
                    await innerConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
                    break;
                case ConnectionState.Broken:// 断链连接先关闭再重开
                    innerConnection.Close();
                    await innerConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
                    break;
            }

            try
            {
                ResetDatabaseContext();
            }
            catch (Exception)
            {
                innerConnection.Close();
                return false;
            }

            // 健康检查：失败返回 false，借用者取消抛出 OperationCanceledException 向上传播
            if (!await IsConnectionValidAsync(commandText, commandTimeout, cancellationToken).ConfigureAwait(false))
            {
                innerConnection.Close();
                return false;
            }

            SetConnectionStateActive();
            return true;
        }

        /// <summary>
        /// 重置数据库上下文为初始数据库。
        /// </summary>
        private void ResetDatabaseContext()
        {
            // 数据库被修改过则重置回初始数据库，避免残留访问其他数据库
            if (!string.Equals(innerConnection.Database, initialDatabase, StringComparison.OrdinalIgnoreCase))
                innerConnection.ChangeDatabase(initialDatabase);
        }

        /// <summary>
        /// 执行健康检查命令测试连接是否可用，结果为 1 时返回 true 否则 false；借用者取消抛出 <see cref="OperationCanceledException"/>，不视为连接失败。
        /// </summary>
        private async Task<bool> IsConnectionValidAsync(string commandText, int commandTimeout, CancellationToken cancellationToken)
        {
            try
            {
                using (var command = innerConnection.CreateCommand())
                {
                    command.CommandType = CommandType.Text;
                    command.CommandText = commandText;
                    command.CommandTimeout = commandTimeout;

                    object result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                    return result?.ToString() == "1";
                }
            }
            catch (OperationCanceledException)
            {
                throw;// 借用者取消属请求结局而非连接健康问题，向上传播以中止获取
            }
            catch
            {
                return false;// 测试失败，连接不可用
            }
        }

        /// <summary>
        /// 执行会话状态重置命令，将连接恢复到干净会话后再入池；命令按方言提供，多语句以分号批合并为单次往返。
        /// </summary>
        internal void ResetSessionState(string resetCommand, int commandTimeout)
        {
            using (var command = innerConnection.CreateCommand())
            {
                command.CommandType = CommandType.Text;
                command.CommandText = resetCommand;
                command.CommandTimeout = commandTimeout;
                command.ExecuteNonQuery();
            }
        }
        #endregion

        #region 释放连接
        /// <summary>
        /// 物理销毁连接并触发生命周期结束事件，区别于 Dispose/Close 的归还入池。
        /// </summary>
        internal void ActualDispose()
        {
            int originalState = Interlocked.Exchange(ref state, State_Disposed);
            if (originalState == State_Disposed)
                return;

            DisposeInternal();
            OnLifecycleEnded();
        }

        /// <summary>
        /// 销毁前置 Disposed 终态，使 DisposeInternal 中 base.Close → ReturnToPool 的状态转换全部落空。
        /// </summary>
        protected override void MarkDisposed()
        {
            Interlocked.Exchange(ref state, State_Disposed);
        }
        #endregion

        #region 事务管理
        /// <inheritdoc />
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
        {
            ThrowIfDisposed();
            ThrowIfRecycled();

            var transaction = base.BeginDbTransaction(isolationLevel);

            // 记录挂起事务，ReturnToPool 与 ActivateAsync 的挂事务防护依赖该记录
            pendingTransaction = transaction;
            return transaction;
        }

        /// <summary>
        /// 清除挂起事务跟踪，仅当清除的正是当前跟踪的事务时生效，乱序完成不会误清后续新事务。
        /// </summary>
        internal void ClearPendingTransaction(DbTransaction transaction)
        {
            if (ReferenceEquals(pendingTransaction, transaction))
                pendingTransaction = null;
        }

        /// <inheritdoc />
        public override void EnlistTransaction(System.Transactions.Transaction transaction)
        {
            ThrowIfDisposed();
            ThrowIfRecycled();

            base.EnlistTransaction(transaction);
            hasPendingEnlistment = transaction != null;
        }
        #endregion

        #region 重写父类方法
        /// <inheritdoc />
        public override DataTable GetSchema()
        {
            ThrowIfDisposed();
            ThrowIfRecycled();
            return innerConnection.GetSchema();
        }

        /// <inheritdoc />
        public override DataTable GetSchema(string collectionName)
        {
            ThrowIfDisposed();
            ThrowIfRecycled();
            return innerConnection.GetSchema(collectionName);
        }

        /// <inheritdoc />
        public override DataTable GetSchema(string collectionName, string[] restrictionValues)
        {
            ThrowIfDisposed();
            ThrowIfRecycled();
            return innerConnection.GetSchema(collectionName, restrictionValues);
        }

        /// <inheritdoc />
        protected override DbCommand CreateDbCommand()
        {
            ThrowIfDisposed();
            ThrowIfRecycled();
            return innerConnection.CreateCommand();
        }

        /// <inheritdoc />
        public override void ChangeDatabase(string databaseName)
        {
            ThrowIfDisposed();
            ThrowIfRecycled();
            innerConnection.ChangeDatabase(databaseName);
        }
        #endregion
    }
}
