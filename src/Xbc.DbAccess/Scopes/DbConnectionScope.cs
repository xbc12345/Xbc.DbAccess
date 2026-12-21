using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 连接作用域，子作用域共享父作用域的连接。
    /// </summary>
    public sealed class DbConnectionScope : DisposableBase
    {
        private readonly DbConnection connection;
        private readonly DbConnectionScope parentScope;
        private readonly bool manageConnection;

        /// <summary>
        /// 作用域唯一标识。
        /// </summary>
        public Guid ScopeId { get; }

        /// <summary>
        /// 作用域内的连接。
        /// </summary>
        internal DbConnection Connection
        {
            get
            {
                ThrowIfDisposed();
                return connection;
            }
        }

        /// <summary>
        /// 作用域生命周期结束事件。
        /// </summary>
        internal event EventHandler<Guid> LifecycleEnded;

        /// <summary>
        /// 初始化根作用域。
        /// </summary>
        internal DbConnectionScope(DbConnection connection, bool manageConnection, Guid scopeId)
        {
            this.connection = connection;
            this.manageConnection = manageConnection;
            ScopeId = scopeId;
        }

        /// <summary>
        /// 初始化子作用域，共享父作用域的连接，不管理连接释放。
        /// </summary>
        internal DbConnectionScope(DbConnectionScope parentScope, Guid scopeId)
        {
            this.connection = parentScope.Connection;
            this.parentScope = parentScope;
            ScopeId = scopeId;
        }

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try
                {
                    // 如果需要管理连接的释放，且是根作用域，才释放连接
                    if (manageConnection && parentScope == null)
                        connection.Dispose();
                }
                finally
                {
                    // 释放抛异常也须触发生命周期结束事件，否则作用域栈无法弹栈，后续无法创建新作用域
                    OnLifecycleEnded();
                }
            }
        }

        /// <summary>
        /// 触发作用域生命周期结束事件。
        /// </summary>
        private void OnLifecycleEnded()
        {
            LifecycleEnded?.Invoke(this, ScopeId);
        }
    }
}
