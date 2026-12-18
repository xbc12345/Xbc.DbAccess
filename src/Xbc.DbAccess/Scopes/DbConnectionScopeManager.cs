using System.Data.Common;
using Xbc.DbAccess.Diagnostics;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 连接作用域管理器，维护单个调用链的作用域栈，作用域应按后进先出（LIFO）顺序释放。
    /// <para>非线程安全，设计为单个调用流程内使用，并发开启作用域会相互嵌套进同一个栈导致层级错乱。</para>
    /// </summary>
    internal sealed class DbConnectionScopeManager : DisposableBase, IDbConnectionScopeManager
    {
        private readonly IDbConnectionManager connectionManager;
        private readonly Stack<DbConnectionScope> scopeStack = new Stack<DbConnectionScope>();
        private readonly AsyncLock asyncLock = new AsyncLock();

        /// <inheritdoc/>
        public DbConnectionScope CurrentScope
        {
            get
            {
                ThrowIfDisposed();
                using (asyncLock.Lock())
                {
                    return scopeStack.Count > 0 ? scopeStack.Peek() : null;
                }
            }
        }

        /// <inheritdoc/> 
        public DbConnection CurrentConnection
        {
            get
            {
                ThrowIfDisposed();
                using (asyncLock.Lock())
                {
                    return scopeStack.Count > 0 ? scopeStack.Peek().Connection : null;
                }
            }
        }

        /// <summary>
        /// 初始化连接作用域管理器。
        /// </summary>
        public DbConnectionScopeManager(IDbConnectionManager connectionManager)
        {
            this.connectionManager = connectionManager;
        }

        /// <inheritdoc/>
        public async Task<DbConnectionScope> CreateScopeAsync(Guid scopeId, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            using (await asyncLock.LockAsync(cancellationToken).ConfigureAwait(false))
            {
                DbConnectionScope newScope;
                if (scopeStack.Count == 0)
                {
                    // 创建根作用域，根作用域需要管理连接的释放
                    var connection = await connectionManager.GetOrCreateAsync(cancellationToken).ConfigureAwait(false);
                    newScope = new DbConnectionScope(connection, true, scopeId);
                    newScope.LifecycleEnded += ConnectionScope_LifecycleEnded;
                }
                else
                {
                    // 创建子作用域，共享父作用域的连接，子作用域不需要管理连接的释放
                    var parentScope = scopeStack.Peek();
                    newScope = new DbConnectionScope(parentScope, scopeId);
                    newScope.LifecycleEnded += ConnectionScope_LifecycleEnded;
                }

                scopeStack.Push(newScope);
                return newScope;
            }
        }

        /// <inheritdoc/>
        public async Task<DbConnectionScope> CreateScopeAsync(DbConnection connection, Guid scopeId, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            using (await asyncLock.LockAsync(cancellationToken).ConfigureAwait(false))
            {
                DbConnectionScope newScope;
                if (scopeStack.Count == 0)
                {
                    // 创建根作用域，由于是外部创建的连接，不需要管理连接的释放
                    newScope = new DbConnectionScope(connection, false, scopeId);
                    newScope.LifecycleEnded += ConnectionScope_LifecycleEnded;
                }
                else
                {
                    var parentScope = scopeStack.Peek();
                    if (parentScope.Connection != connection)
                        throw new InvalidOperationException($"参数 '{nameof(connection)}' 与父连接作用域的连接不同，无法创建子连接作用域。");

                    // 创建子作用域，共享父作用域的连接，子作用域不需要管理连接的释放
                    newScope = new DbConnectionScope(parentScope, scopeId);
                    newScope.LifecycleEnded += ConnectionScope_LifecycleEnded;
                }

                scopeStack.Push(newScope);
                return newScope;
            }
        }

        /// <summary>
        /// 作用域生命周期结束事件处理。
        /// </summary>
        private void ConnectionScope_LifecycleEnded(object sender, Guid scopeId)
        {
            if (sender is not DbConnectionScope connectionScope)
                return;

            // 已释放时跳过，Dispose 流程会清空作用域栈，期间到达的释放事件无需再处理
            if (IsDisposed)
                return;

            try
            {
                using (asyncLock.Lock())
                {
                    if (scopeStack.Count == 0)
                        return;

                    // 正常路径，栈顶即已结束的作用域，直接弹出
                    if (scopeStack.Peek().ScopeId == connectionScope.ScopeId)
                    {
                        scopeStack.Pop();
                        return;
                    }

                    // 未按后进先出顺序释放（如根作用域先于子作用域释放）时不抛异常，异常会从 Dispose 通知中逃逸，
                    // 记录日志并移除已结束的作用域，恢复栈一致
                    DbAccessDiagnosticLog.Error(nameof(DbConnectionScopeManager), "连接作用域 '{ScopeId}' 未按照后进先出（LIFO）的顺序释放，已从作用域栈中移除。", connectionScope.ScopeId);

                    // 级联弹出违例作用域之上的子作用域，保持栈与真实嵌套顺序一致；
                    // 持锁时不调用子作用域的 Dispose，其生命周期结束事件会再次请求本管理器的锁，asyncLock 不可重入会造成死锁；
                    // 子作用域不拥有物理连接，用户随后释放不会有副作用
                    while (scopeStack.Count > 0)
                    {
                        var scope = scopeStack.Pop();
                        scope.LifecycleEnded -= ConnectionScope_LifecycleEnded;

                        // 弹到违例作用域自身为止，其下更早开启的作用域不受影响，保持原有顺序
                        if (scope.ScopeId == connectionScope.ScopeId)
                            break;
                    }
                }
            }
            catch (ObjectDisposedException)
            {
                // 上方守卫通过后、Lock() 前，管理器可能已在另一线程完成 Dispose，事件在此窗口到达
            }
        }

        /// <inheritdoc/>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                var scopesToDispose = new List<DbConnectionScope>();
                using (asyncLock.Lock())
                {
                    // 在锁内收集需要释放的作用域，避免在持有锁时调用 Dispose 导致死锁
                    while (scopeStack.Count > 0)
                    {
                        var connectionScope = scopeStack.Pop();
                        if (connectionScope != null)
                        {
                            // 取消订阅事件，避免触发该事件造成死锁
                            connectionScope.LifecycleEnded -= ConnectionScope_LifecycleEnded;
                            scopesToDispose.Add(connectionScope);
                        }
                    }
                }

                // 在锁外释放作用域，避免与 LifecycleEnded 事件中的锁顺序冲突导致死锁；
                // 连接释放异常由连接包装器内部兜底（DisposeInternal），排空不会因单个作用域中断
                foreach (var connectionScope in scopesToDispose)
                {
                    connectionScope.Dispose();
                }

                asyncLock.Dispose();
            }
        }
    }
}
