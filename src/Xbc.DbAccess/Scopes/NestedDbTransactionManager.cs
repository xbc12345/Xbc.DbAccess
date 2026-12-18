using System.Data;
using System.Data.Common;
using Xbc.DbAccess.Diagnostics;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 嵌套数据库事务管理器，维护单个调用链的事务栈，事务应按后进先出（LIFO）顺序完成。
    /// <para>非线程安全，设计为单个调用流程内使用，并发开启事务会相互嵌套进同一个栈导致保存点语义错误。</para>
    /// </summary>
    internal sealed class NestedDbTransactionManager : DisposableBase, IDbTransactionManager
    {
        private readonly IDbConnectionManager connectionManager;
        private readonly Stack<NestedDbTransaction> transactionStack = new Stack<NestedDbTransaction>();
        private readonly ISavepointSqlDialect savepointSqlDialect;
        private readonly AsyncLock syncLock = new AsyncLock();

        /// <inheritdoc/>
        public DbTransaction CurrentTransaction
        {
            get
            {
                ThrowIfDisposed();
                using (syncLock.Lock())
                {
                    return transactionStack.Count > 0 ? transactionStack.Peek() : null;
                }
            }
        }

        /// <inheritdoc/>
        public DbConnection CurrentConnection
        {
            get
            {
                ThrowIfDisposed();
                using (syncLock.Lock())
                {
                    return transactionStack.Count > 0 ? transactionStack.Peek().InnerConnection : null;
                }
            }
        }

        /// <summary>
        /// 初始化嵌套事务管理器。
        /// </summary>
        public NestedDbTransactionManager(IDbConnectionManager connectionManager, ISavepointSqlDialect savepointSqlDialect)
        {
            this.connectionManager = connectionManager;
            this.savepointSqlDialect = savepointSqlDialect;
        }

        /// <inheritdoc/>
        public async Task<DbTransaction> BeginTransactionAsync(Guid scopeId, IsolationLevel isolationLevel = IsolationLevel.Unspecified, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            using (await syncLock.LockAsync(cancellationToken).ConfigureAwait(false))
            {
                NestedDbTransaction newTransaction;
                if (transactionStack.Count == 0)
                {
                    var innerConnection = await connectionManager.GetOrCreateAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        var innerTransaction = innerConnection.BeginTransaction(isolationLevel);

                        // 创建根事务，该事务负责管理连接的释放
                        newTransaction = new NestedDbTransaction(innerTransaction, innerConnection, true, scopeId);
                        newTransaction.Completed += Transaction_Completed;
                    }
                    catch
                    {
                        // 如果开启事务时发生异常，需要释放连接以避免连接泄漏
                        connectionManager.Release(innerConnection);
                        throw;
                    }
                }
                else
                {
                    var parentTransaction = transactionStack.Peek();

                    // 保存点名称须短（部分数据库标识符长度有限）；数据库不支持保存点时跳过创建，子事务的 Commit/Rollback 将为 no-op
                    string savepointName = SqlIdentifierHelper.Generate("sp");
                    await BeginSavepointAsync(savepointName, parentTransaction, cancellationToken).ConfigureAwait(false);

                    // 创建子事务，复用父事务的连接和事务对象，不管理连接的释放
                    newTransaction = new NestedDbTransaction(parentTransaction, savepointName, savepointSqlDialect, scopeId);
                    newTransaction.Completed += Transaction_Completed;
                }

                transactionStack.Push(newTransaction);
                return newTransaction;
            }
        }

        /// <inheritdoc/>
        public async Task<DbTransaction> BeginTransactionAsync(DbConnection connection, Guid scopeId, IsolationLevel isolationLevel = IsolationLevel.Unspecified, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            using (await syncLock.LockAsync(cancellationToken).ConfigureAwait(false))
            {
                NestedDbTransaction newTransaction;
                if (transactionStack.Count == 0)
                {
                    var innerTransaction = connection.BeginTransaction(isolationLevel);

                    // 创建根事务，该事务不负责管理连接的释放
                    newTransaction = new NestedDbTransaction(innerTransaction, connection, false, scopeId);
                    newTransaction.Completed += Transaction_Completed;
                }
                else
                {
                    var parentTransaction = transactionStack.Peek();
                    if (parentTransaction.InnerConnection != connection)
                        throw new InvalidOperationException($"参数 '{nameof(connection)}' 与父事务的连接不同，无法创建子事务。");

                    // 保存点名称须短（部分数据库标识符长度有限）；数据库不支持保存点时跳过创建，子事务的 Commit/Rollback 将为 no-op
                    string savepointName = SqlIdentifierHelper.Generate("sp");
                    await BeginSavepointAsync(savepointName, parentTransaction, cancellationToken).ConfigureAwait(false);

                    // 创建子事务，复用父事务的连接和事务对象，不管理连接的释放
                    newTransaction = new NestedDbTransaction(parentTransaction, savepointName, savepointSqlDialect, scopeId);
                    newTransaction.Completed += Transaction_Completed;
                }

                transactionStack.Push(newTransaction);
                return newTransaction;
            }
        }

        /// <summary>
        /// 在父事务上创建保存点。
        /// </summary>
        /// <param name="savepointName">保存点名称。</param>
        /// <param name="parentTransaction">父级事务。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        private async Task BeginSavepointAsync(string savepointName, NestedDbTransaction parentTransaction, CancellationToken cancellationToken)
        {
            // 子事务回滚时回滚到该保存点；不支持保存点的数据库跳过创建
            if (savepointSqlDialect.IsSavepointSupported)
            {
                using (var savePointCommand = parentTransaction.InnerConnection.CreateCommand())
                {
                    savePointCommand.CommandText = savepointSqlDialect.CreateSavepoint(savepointName);
                    savePointCommand.Transaction = parentTransaction.InnerTransaction;
                    await savePointCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// 事务完成事件处理。
        /// </summary>
        private void Transaction_Completed(object sender, Guid scopeId)
        {
            if (sender is not NestedDbTransaction nestedTransaction)
                return;

            // 正在释放时跳过，此时锁可能已销毁，Lock() 会抛 ObjectDisposedException
            if (IsDisposed)
                return;

            try
            {
                using (syncLock.Lock())
                {
                    if (transactionStack.Count == 0)
                        return;

                    // 正常路径，栈顶即已完成的事务，直接弹出
                    if (transactionStack.Peek().ScopeId == nestedTransaction.ScopeId)
                    {
                        transactionStack.Pop();
                        return;
                    }

                    // 事务未按后进先出顺序完成（如根事务先于子事务完成）时不抛异常，异常会从 Dispose 通知中逃逸，
                    // 记录日志并移除已结束的事务，恢复栈一致
                    DbAccessDiagnosticLog.Error(nameof(NestedDbTransactionManager), "事务 '{ScopeId}' 未按照后进先出（LIFO）的顺序完成，已从事务栈中移除。", nestedTransaction.ScopeId);

                    // 级联弹出违例事务之上的子事务，保持栈与真实嵌套顺序一致；
                    // 持锁时不调用子事务的 Dispose，其完成事件会再次请求本管理器的锁，syncLock 不可重入会造成死锁；
                    // 子事务不持有物理资源，用户随后释放时回滚保存点失败仅记日志
                    while (transactionStack.Count > 0)
                    {
                        var transaction = transactionStack.Pop();
                        transaction.Completed -= Transaction_Completed;

                        // 弹到违例事务自身为止，其下更早开启的事务不受影响
                        if (transaction.ScopeId == nestedTransaction.ScopeId)
                            break;
                    }
                }
            }
            catch (ObjectDisposedException)
            {
                // 上方守卫通过后、Lock() 前，管理器可能已在另一线程完成 Dispose，事件在此窗口到达
            }
        }

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                var transactionsToDispose = new List<NestedDbTransaction>();
                using (syncLock.Lock())
                {
                    // 在锁内收集需要释放的事务，避免在持有锁时调用 Dispose 导致死锁
                    while (transactionStack.Count > 0)
                    {
                        var transaction = transactionStack.Pop();
                        if (transaction != null)
                        {
                            // 取消订阅事件，避免触发事件时造成死锁
                            transaction.Completed -= Transaction_Completed;
                            transactionsToDispose.Add(transaction);
                        }
                    }
                }

                // 在锁外释放事务，避免与 Commit/Rollback 中的锁顺序冲突导致死锁；
                // 回滚与事务释放的异常已在事务包装器内部兜底，排空不会因单个事务中断
                foreach (var transaction in transactionsToDispose)
                {
                    transaction.Dispose();
                }

                syncLock.Dispose();
            }
        }
    }
}
