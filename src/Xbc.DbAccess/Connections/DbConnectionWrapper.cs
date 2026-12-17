using System.Data;
using System.Data.Common;
using Xbc.DbAccess.Diagnostics;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 连接包装器，包装原生提供程序的连接并转发其成员，供非池化与池化连接复用。
    /// </summary>
    internal abstract class DbConnectionWrapper : DbConnection
    {
        /// <summary>
        /// 原生提供程序的连接。
        /// </summary>
        protected readonly DbConnection innerConnection;

        /// <summary>
        /// 连接唯一标识。
        /// </summary>
        public Guid ConnectionId { get; } = Guid.NewGuid();

        /// <summary>
        /// 内部原生连接（如 SqlConnection/NpgsqlConnection），供提供程序专属 API（如原生批量插入）解包使用，常规命令执行走本包装器。
        /// <para>禁止在此连接上直接开启事务：<c>BeginTransaction</c> 会绕过池化连接的挂起事务记录，带活事务的连接会被回池复用；事务一律经框架事务包装器获取。</para>
        /// </summary>
        internal DbConnection UnderlyingConnection => innerConnection;

        /// <summary>
        /// 生命周期结束事件，当前对象被释放时触发。
        /// </summary>
        internal event EventHandler<Guid> LifecycleEnded;

        /// <summary>
        /// 当前对象是否已释放。
        /// </summary>
        public abstract bool IsDisposed { get; }

        /// <summary>
        /// 连接字符串。
        /// </summary>
        public override string ConnectionString
        {
            get { return innerConnection.ConnectionString; }
            set { innerConnection.ConnectionString = value; }
        }

        /// <summary>
        /// 连接状态变化事件。
        /// </summary>
        public override event StateChangeEventHandler StateChange
        {
            add { innerConnection.StateChange += value; }
            remove { innerConnection.StateChange -= value; }
        }

        /// <summary>
        /// 数据库名称。
        /// </summary>
        public override string Database => innerConnection.Database;

        /// <summary>
        /// 数据源名称。
        /// </summary>
        public override string DataSource => innerConnection.DataSource;

        /// <summary>
        /// 服务器版本。
        /// </summary>
        public override string ServerVersion => innerConnection.ServerVersion;

        /// <summary>
        /// 连接状态。
        /// </summary>
        public override ConnectionState State => innerConnection.State;

        /// <summary>
        /// 连接超时时间。
        /// </summary>
        public override int ConnectionTimeout => innerConnection.ConnectionTimeout;

        /// <summary>
        /// 初始化连接包装器。
        /// </summary>
        public DbConnectionWrapper(DbConnection innerConnection)
        {
            this.innerConnection = innerConnection ?? throw new ArgumentNullException(nameof(innerConnection));
        }

        /// <summary>
        /// 打开连接。
        /// </summary>
        public override void Open()
        {
            ThrowIfDisposed();
            innerConnection.Open();
        }

        /// <summary>
        /// 打开连接。
        /// </summary>
        public async override Task OpenAsync(CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            await innerConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 关闭连接。
        /// </summary>
        public override void Close()
        {
            // 已释放的连接视为已关闭，直接返回（ADO.NET 惯例允许 Close 安全重复调用）
            if (IsDisposed)
                return;

            innerConnection.Close();
        }

        /// <summary>
        /// 当前对象已释放时抛出 <see cref="ObjectDisposedException"/>。
        /// </summary>
        protected virtual void ThrowIfDisposed()
        {
            if (IsDisposed)
                throw new ObjectDisposedException(GetType().ToString());
        }

        /// <summary>
        /// 静默销毁连接，关闭并释放内部连接资源，不触发生命周期结束事件。
        /// </summary>
        internal void DisposeInternal()
        {
            // 先置子类终态再释放
            MarkDisposed();

            try
            {
                if (innerConnection.State != ConnectionState.Closed)
                    innerConnection.Close();

                innerConnection.Dispose();
                base.Dispose(true);
            }
            catch (Exception ex)
            {
                // 销毁异常仅记录日志不向调用方传播，避免掩盖调用方的原始异常（如创建失败）
                DbAccessDiagnosticLog.Error(GetType().Name, "销毁数据库连接时发生异常：{Exception}。", ex);
            }
        }

        /// <summary>
        /// 销毁前置子类终态，默认无操作，池化连接重写为置 Disposed 状态。
        /// </summary>
        protected virtual void MarkDisposed()
        {
        }

        /// <summary>
        /// 触发生命周期结束事件。
        /// </summary>
        protected virtual void OnLifecycleEnded()
        {
            LifecycleEnded?.Invoke(this, ConnectionId);
        }

        /// <summary>
        /// 获取数据库架构。
        /// </summary>
        public override DataTable GetSchema()
        {
            ThrowIfDisposed();
            return innerConnection.GetSchema();
        }

        /// <summary>
        /// 获取数据库架构。
        /// </summary>
        public override DataTable GetSchema(string collectionName)
        {
            ThrowIfDisposed();
            return innerConnection.GetSchema(collectionName);
        }

        /// <summary>
        /// 获取数据库架构。
        /// </summary>
        public override DataTable GetSchema(string collectionName, string[] restrictionValues)
        {
            ThrowIfDisposed();
            return innerConnection.GetSchema(collectionName, restrictionValues);
        }

        /// <summary>
        /// 创建数据库命令。
        /// </summary>
        protected override DbCommand CreateDbCommand()
        {
            ThrowIfDisposed();
            return innerConnection.CreateCommand();
        }

        /// <summary>
        /// 开始数据库事务。
        /// </summary>
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
        {
            ThrowIfDisposed();
            return innerConnection.BeginTransaction(isolationLevel);
        }

        /// <summary>
        /// 切换数据库。
        /// </summary>
        public override void ChangeDatabase(string databaseName)
        {
            ThrowIfDisposed();
            innerConnection.ChangeDatabase(databaseName);
        }

        /// <summary>
        /// 将连接 enlist 到 System.Transactions 事务，传 null 解除 enlist。
        /// </summary>
        public override void EnlistTransaction(System.Transactions.Transaction transaction)
        {
            ThrowIfDisposed();
            innerConnection.EnlistTransaction(transaction);
        }
    }
}
