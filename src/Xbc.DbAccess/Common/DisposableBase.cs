namespace Xbc.DbAccess
{
    /// <summary>
    /// 可释放对象基类，提供线程安全的资源释放功能。
    /// </summary>
    public abstract class DisposableBase : IDisposable
    {
        private readonly DisposableState disposeState = new DisposableState();

        /// <summary>
        /// 是否已释放。
        /// </summary>
        public bool IsDisposed => disposeState.IsDisposed;

        /// <summary>
        /// 检查资源是否已释放，若是则抛出 <see cref="ObjectDisposedException"/> 异常。
        /// </summary>
        protected virtual void ThrowIfDisposed()
        {
            disposeState.ThrowIfDisposed(GetType().ToString());
        }

        /// <summary>
        /// 释放资源。
        /// </summary>
        /// <param name="disposing">是否释放托管资源。</param>
        protected abstract void Dispose(bool disposing);

        /// <summary>
        /// 释放资源，仅首次调用执行释放逻辑，重复调用为无操作。
        /// </summary>
        public void Dispose()
        {
            // 尝试开始释放，只有第一个线程能成功，其余并发调用直接返回
            if (!disposeState.TryDispose())
                return;

            try
            {
                Dispose(true);
            }
            finally
            {
                GC.SuppressFinalize(this);
            }
        }
    }
}
