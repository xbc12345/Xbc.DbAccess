using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 非池化连接，由 <see cref="DefaultDbConnectionManager"/> 管理，Dispose 即物理销毁连接资源并触发生命周期结束事件，不做归还复用。
    /// </summary>
    internal sealed class DefaultDbConnection : DbConnectionWrapper
    {
        private readonly DisposableState disposableState = new DisposableState();

        /// <summary>
        /// 当前对象是否已释放。
        /// </summary>
        public override bool IsDisposed => disposableState.IsDisposed;

        /// <summary>
        /// 初始化非池化连接。
        /// </summary>
        public DefaultDbConnection(DbConnection innerConnection) : base(innerConnection)
        {
        }

        /// <summary>
        /// 释放内部连接资源，并触发生命周期结束事件。
        /// </summary>
        protected override void Dispose(bool disposing)
        {
            if (!disposableState.TryDispose())
                return;

            if (disposing)
            {
                DisposeInternal();
                OnLifecycleEnded();
            }
        }
    }
}
