using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 连接作用域，支持在同一连接上嵌套创建子作用域。
    /// </summary>
    internal sealed class DbConnectionScope : DisposableBase, IDbConnectionScope
    {
        private readonly bool manageConnection;
        private readonly DbConnection connection;
        private readonly DbConnectionScope parentScope;

        /// <summary>
        /// 作用域唯一标识。
        /// </summary>
        public Guid ScopeId { get; }

        /// <summary>
        /// 是否在作用域释放时自动释放连接。
        /// </summary>
        public bool ManageConnection => manageConnection;

        /// <summary>
        /// 父级连接作用域，根作用域返回 null。
        /// </summary>
        public DbConnectionScope ParentScope
        {
            get
            {
                ThrowIfDisposed();
                return parentScope;
            }
        }

        /// <summary>
        /// 嵌套层级，根作用域为 0。
        /// </summary>
        public int NestedLevel
        {
            get
            {
                ThrowIfDisposed();
                return parentScope?.NestedLevel + 1 ?? 0;
            }
        }

        /// <summary>
        /// 是否为根作用域（无父级作用域）。
        /// </summary>
        public bool IsRootScope
        {
            get
            {
                ThrowIfDisposed();
                return parentScope == null;
            }
        }

        /// <summary>
        /// 作用域内的数据库连接。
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
        internal event EventHandler<DbResourceLifecycleEndedEventArgs> LifecycleEnded;

        /// <summary>
        /// 初始化根作用域。
        /// </summary>
        /// <param name="connection">数据库连接。</param>
        /// <param name="manageConnection">是否在作用域释放时自动释放连接。</param>
        /// <param name="scopeId">作用域唯一标识。</param>
        public DbConnectionScope(DbConnection connection, bool manageConnection, Guid scopeId)
        {
            this.connection = connection ?? throw new ArgumentNullException(nameof(connection));
            this.manageConnection = manageConnection;
            ScopeId = scopeId;
        }

        /// <summary>
        /// 初始化子作用域，共享父作用域的连接，不管理连接释放。
        /// </summary>
        /// <param name="parentScope">父级连接作用域。</param>
        /// <param name="scopeId">作用域唯一标识。</param>
        internal DbConnectionScope(DbConnectionScope parentScope, Guid scopeId)
        {
            this.connection = parentScope.Connection;
            this.parentScope = parentScope;
            ScopeId = scopeId;
        }

        /// <summary>
        /// 释放连接资源并触发生命周期结束事件。
        /// <para>仅根作用域且管理连接时才释放连接。</para>
        /// </summary>
        /// <param name="disposing">是否释放托管资源。</param>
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
                    // 即使连接释放抛出异常也必须触发生命周期结束事件，
                    // 否则管理器的作用域栈永远不会弹出，后续无法创建新作用域
                    OnLifecycleEnded();
                }
            }
        }

        /// <summary>
        /// 触发作用域生命周期结束事件。
        /// </summary>
        private void OnLifecycleEnded()
        {
            LifecycleEnded?.Invoke(this, new DbResourceLifecycleEndedEventArgs()
            {
                ResourceId = ScopeId,
                ResourceType = DbResourceType.ConnectionScope,
                EndTime = DateTime.Now,
            });
        }
    }
}
