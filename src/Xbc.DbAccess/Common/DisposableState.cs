namespace Xbc.DbAccess
{
    /// <summary>
    /// 可释放状态管理，提供线程安全的释放状态跟踪。
    /// <para>单状态翻转即完成防重入与守卫，首次置位者执行释放逻辑，其余调用与释放窗口内的并发访问一律拦截。</para>
    /// </summary>
    public sealed class DisposableState
    {
        private const int Undisposed = 0;// 未释放
        private const int Disposed = 1;// 已开始释放

        private int disposeState;

        /// <summary>
        /// 是否已释放。
        /// </summary>
        public bool IsDisposed => Volatile.Read(ref disposeState) == Disposed;

        /// <summary>
        /// 检查资源是否已释放，若是则抛出 <see cref="ObjectDisposedException"/> 异常。
        /// </summary>
        /// <param name="objectName">对象名称（通常是调用方的类型名）。</param>
        public void ThrowIfDisposed(string objectName)
        {
            // volatile 读具备获取语义即可（发布语义由置位的原子写保证），无需锁前缀指令
            if (Volatile.Read(ref disposeState) != Undisposed)
                throw new ObjectDisposedException(objectName);
        }

        /// <summary>
        /// 尝试开始释放资源，返回 true 表示当前线程获得了释放权，其余并发调用返回 false。
        /// </summary>
        public bool TryDispose()
        {
            return Interlocked.Exchange(ref disposeState, Disposed) == Undisposed;
        }
    }
}
