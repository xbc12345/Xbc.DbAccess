namespace Xbc.DbAccess
{
    /// <summary>
    /// 互斥锁，用于保护含 await 的临界区，以信号量实现跨 await 的互斥，支持取消和超时。
    /// <para>lock 体内不允许 await，且 lock 的 Monitor 锁绑定线程，await 跨越点可能切换线程。</para>
    /// </summary>
    internal sealed class AsyncLock : DisposableBase
    {
        private readonly SemaphoreSlim semaphore;

        /// <summary>初始化互斥锁。</summary>
        public AsyncLock()
        {
            semaphore = new SemaphoreSlim(1, 1);
        }

        /// <summary>获取锁。</summary>
        public IDisposable Lock()
        {
            ThrowIfDisposed();

            semaphore.Wait();
            return new AsyncLockReleaser(semaphore);
        }

        /// <summary>获取锁，支持取消。</summary>
        public IDisposable Lock(CancellationToken cancellationToken)
        {
            ThrowIfDisposed();

            semaphore.Wait(cancellationToken);
            return new AsyncLockReleaser(semaphore);
        }

        /// <summary>获取锁，支持超时（毫秒）。</summary>
        public IDisposable Lock(int millisecondsTimeout)
        {
            ThrowIfDisposed();

            if (semaphore.Wait(millisecondsTimeout))
                return new AsyncLockReleaser(semaphore);

            throw new TimeoutException("等待锁超时。");
        }

        /// <summary>获取锁，支持超时（毫秒）和取消。</summary>
        public IDisposable Lock(int millisecondsTimeout, CancellationToken cancellationToken)
        {
            ThrowIfDisposed();

            if (semaphore.Wait(millisecondsTimeout, cancellationToken))
                return new AsyncLockReleaser(semaphore);

            throw new TimeoutException("等待锁超时。");
        }

        /// <summary>获取锁。</summary>
        public Task<IDisposable> LockAsync()
        {
            ThrowIfDisposed();

            var task = semaphore.WaitAsync();

            // 等待已完成（未取消、未出错）时直接返回，无需挂接延续任务
            if (task.Status == TaskStatus.RanToCompletion)
                return Task.FromResult((IDisposable)new AsyncLockReleaser(semaphore));

            return task.ContinueWith((task, state) =>
                {
                    // 取消或出错时在此抛出，不创建释放器
                    if (task.IsCanceled)
                        throw new OperationCanceledException();

                    if (task.IsFaulted)
                        throw task.Exception.InnerException ?? task.Exception;

                    return (IDisposable)new AsyncLockReleaser((SemaphoreSlim)state);
                },
                semaphore,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        /// <summary>获取锁，支持取消。</summary>
        public Task<IDisposable> LockAsync(CancellationToken cancellationToken)
        {
            ThrowIfDisposed();

            var task = semaphore.WaitAsync(cancellationToken);

            // 等待已完成（未取消、未出错）时直接返回，无需挂接延续任务
            if (task.Status == TaskStatus.RanToCompletion)
                return Task.FromResult((IDisposable)new AsyncLockReleaser(semaphore));

            return task.ContinueWith((task, state) =>
                {
                    // 取消或出错时在此抛出，不创建释放器；取消时携带调用者的令牌
                    if (task.IsCanceled)
                        throw new OperationCanceledException(cancellationToken);

                    if (task.IsFaulted)
                        throw task.Exception.InnerException ?? task.Exception;

                    return (IDisposable)new AsyncLockReleaser((SemaphoreSlim)state);
                },
                semaphore,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        /// <summary>获取锁，支持超时（毫秒）。</summary>
        public async Task<IDisposable> LockAsync(int millisecondsTimeout)
        {
            ThrowIfDisposed();

            if (await semaphore.WaitAsync(millisecondsTimeout).ConfigureAwait(false))
                return new AsyncLockReleaser(semaphore);

            throw new TimeoutException($"等待锁超时。");
        }

        /// <summary>获取锁，支持超时（毫秒）和取消。</summary>
        public async Task<IDisposable> LockAsync(int millisecondsTimeout, CancellationToken cancellationToken)
        {
            ThrowIfDisposed();

            if (await semaphore.WaitAsync(millisecondsTimeout, cancellationToken).ConfigureAwait(false))
                return new AsyncLockReleaser(semaphore);

            throw new TimeoutException($"等待锁超时。");
        }

        /// <summary>释放信号量资源。</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
                semaphore.Dispose();
        }

        /// <summary>
        /// 互斥锁释放器，释放时归还信号量。
        /// </summary>
        private sealed class AsyncLockReleaser : IDisposable
        {
            private readonly SemaphoreSlim semaphore;
            private int disposeState;

            /// <summary>初始化互斥锁释放器。</summary>
            public AsyncLockReleaser(SemaphoreSlim semaphore)
            {
                this.semaphore = semaphore;
            }

            /// <summary>释放互斥锁（归还信号量）。</summary>
            public void Dispose()
            {
                // Interlocked 保证只释放一次
                if (Interlocked.CompareExchange(ref disposeState, 1, 0) == 1)
                    return;

                try
                {
                    semaphore.Release();
                }
                catch (ObjectDisposedException)
                {
                    // 锁随宿主释放而销毁时，在途调用者可能已持有释放器，归还动作晚于锁销毁到达，
                    // 吞掉 ObjectDisposedException 避免异常从 using 释放路径逃逸掩盖调用方的原始异常
                }
            }
        }
    }
}
