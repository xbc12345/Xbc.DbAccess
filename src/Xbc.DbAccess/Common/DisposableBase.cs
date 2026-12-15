namespace Xbc.DbAccess
{
    /// <summary>
    /// 可释放对象基类，保证 Dispose 仅首次调用执行（并发安全），释放逻辑由子类实现。
    /// </summary>
    public abstract class DisposableBase : IDisposable
    {
        private readonly DisposableState disposeState = new DisposableState();

        /// <summary>
        /// 当前对象是否已释放。
        /// </summary>
        public bool IsDisposed => disposeState.IsDisposed;

        /// <summary>
        /// 当前对象已释放时抛出 <see cref="ObjectDisposedException"/>。
        /// </summary>
        protected virtual void ThrowIfDisposed()
        {
            disposeState.ThrowIfDisposed(GetType().ToString());
        }

        /// <summary>
        /// 子类实现释放逻辑，经 Dispose() 首次调用时执行。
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
