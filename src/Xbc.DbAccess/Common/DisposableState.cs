namespace Xbc.DbAccess
{
    /// <summary>
    /// 可释放对象的状态标记，经原子交换保证释放仅执行一次，首个成功者获得释放权，释放后的并发访问被拦截。
    /// </summary>
    internal sealed class DisposableState
    {
        private const int Undisposed = 0;// 未释放
        private const int Disposed = 1;// 已开始释放

        private int disposeState;

        /// <summary>
        /// 当前对象是否已释放。
        /// </summary>
        public bool IsDisposed => Volatile.Read(ref disposeState) == Disposed;

        /// <summary>
        /// 当前对象已释放时抛出 <see cref="ObjectDisposedException"/>。
        /// </summary>
        /// <param name="objectName">对象名称（通常是调用方的类型名）。</param>
        public void ThrowIfDisposed(string objectName)
        {
            // volatile 读具备获取语义即可（发布语义由置位的原子写保证），无需锁前缀指令
            if (Volatile.Read(ref disposeState) != Undisposed)
                throw new ObjectDisposedException(objectName);
        }

        /// <summary>
        /// 尝试释放资源，返回 true 表示当前线程获得了释放权，其余并发调用返回 false。
        /// </summary>
        public bool TryDispose()
        {
            return Interlocked.Exchange(ref disposeState, Disposed) == Undisposed;
        }
    }
}
