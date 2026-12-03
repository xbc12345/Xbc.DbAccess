using Xunit;

namespace Xbc.DbAccess.UnitTests.Common
{
    public class DisposableStateTests
    {
        [Fact]
        public void Constructor_初始状态_应为未释放()
        {
            var state = new DisposableState();

            Assert.False(state.IsDisposed);
        }

        [Fact]
        public void TryDispose_首次调用_应返回true并置位已释放()
        {
            var state = new DisposableState();

            var result = state.TryDispose();

            Assert.True(result);
            Assert.True(state.IsDisposed);
        }

        [Fact]
        public void TryDispose_重复调用_应返回false()
        {
            var state = new DisposableState();
            state.TryDispose();

            var result = state.TryDispose();

            Assert.False(result);
        }

        [Fact]
        public void ThrowIfDisposed_未释放时_不应抛出异常()
        {
            var state = new DisposableState();

            var exception = Record.Exception(() => state.ThrowIfDisposed("TestObject"));

            Assert.Null(exception);
        }

        [Fact]
        public void ThrowIfDisposed_已释放时_应抛出ObjectDisposedException()
        {
            var state = new DisposableState();
            state.TryDispose();

            var exception = Assert.Throws<ObjectDisposedException>(() => state.ThrowIfDisposed("TestObject"));

            Assert.Equal("TestObject", exception.ObjectName);
        }

        [Fact]
        public void TryDispose_已释放后调用_应返回false()
        {
            var state = new DisposableState();
            state.TryDispose();

            var result = state.TryDispose();

            Assert.False(result);
        }

        [Fact]
        public async Task TryDispose_多线程并发调用_只有一个应返回true()
        {
            var state = new DisposableState();
            var successCount = 0;
            var tasks = new Task[10];

            for (int i = 0; i < 10; i++)
            {
                tasks[i] = Task.Run(() =>
                {
                    if (state.TryDispose())
                        Interlocked.Increment(ref successCount);
                });
            }

            await Task.WhenAll(tasks);

            Assert.Equal(1, successCount);
        }
    }
}
