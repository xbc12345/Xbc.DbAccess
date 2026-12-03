using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Reflection;
using Moq;
using Xbc.DbAccess.Diagnostics;
using Xunit;

namespace Xbc.DbAccess.UnitTests.Connections
{
    /// <summary>
    /// PoolingDbConnectionManager 并发账目守恒测试：多线程借还压力下验证名额信号量守恒、
    /// 请求结局恒等式与连接集合收敛，防止并发路径引入名额超发或连接泄漏回归。
    /// </summary>
    public class PoolingDbConnectionManagerConcurrencyTests
    {
        /// <summary>
        /// 读取管理器私有字段（名额信号量、连接集合），避免为测试扩大公共 API 面。
        /// </summary>
        private static T GetPrivateField<T>(PoolingDbConnectionManager manager, string fieldName)
        {
            var field = typeof(PoolingDbConnectionManager).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(field);
            return (T)field.GetValue(manager)!;
        }

        [Fact]
        public async Task GetOrCreateAsync_ConcurrentBorrowAndReturn_KeepsLicenseInvariant()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(minPoolSize: 0, maxPoolSize: 4), factory.Object, tracker.Object);

            const int workers = 8;
            const int rounds = 50;
            const int totalRequests = workers * rounds;

            // 多线程并发借还：名额竞争触发排队与归还唤醒，归还连接被后续请求复用
            var startBarrier = new Barrier(workers);
            var tasks = Enumerable.Range(0, workers).Select(_ => Task.Run(async () =>
            {
                startBarrier.SignalAndWait();
                for (int i = 0; i < rounds; i++)
                {
                    var connection = await manager.GetOrCreateAsync();
                    manager.Release(connection);
                }
            })).ToArray();

            await Task.WhenAll(tasks);

            // 名额守恒：全部归还后名额回到满额 MaxPoolSize，无超发也无泄漏
            var semaphore = GetPrivateField<SemaphoreSlim>(manager, "connectionSemaphore");
            Assert.Equal(4, semaphore.CurrentCount);

            // 无连接滞留活动集合
            var activeConnections = GetPrivateField<ConcurrentDictionary<Guid, PoolingDbConnection>>(manager, "activeConnections");
            Assert.Empty(activeConnections);

            // 空闲队列收敛：按需创建的连接全部归还入池（无预热库存，账目确定）
            var idleConnections = GetPrivateField<ConcurrentQueue<PoolingDbConnection>>(manager, "idleConnections");
            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(statistics.TotalCreated, idleConnections.Count);

            // 请求结局恒等式：每个请求恰好一种结局，无请求丢失或重复计账
            Assert.Equal(totalRequests, statistics.TotalRequests);
            Assert.Equal(statistics.TotalRequests,
                statistics.TotalHits + statistics.TotalCreated + statistics.TotalExhausted
                + statistics.TotalCreateFailed + statistics.TotalCancelled);
        }

        [Fact]
        public async Task GetOrCreateAsync_WhenIdleActivationFails_DestroysWithoutLicenseSideEffect()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            // ValidationSkipInterval 置 0 强制每次激活都执行健康检查，使第二次借用命中空闲连接时走验证失败分支
            var options = ConnectionTestHelper.CreatePoolOptions(minPoolSize: 0, maxPoolSize: 1);
            options.PoolOptions.ValidationSkipInterval = TimeSpan.Zero;

            using var manager = new PoolingDbConnectionManager(options, factory.Object, tracker.Object);

            // 首借创建并归还（连接保持 Open 入池）
            var first = (PoolingDbConnection)await manager.GetOrCreateAsync();
            manager.Release(first);

            // 注入健康检查失败：下一次借用激活失败，空闲连接被销毁换新
            var stub = (StubDbConnection)first.UnderlyingConnection;
            stub.CommandStub.ScalarResult = 2;

            var second = (PoolingDbConnection)await manager.GetOrCreateAsync();

            // 旧连接已被销毁，拿到的是新建连接
            Assert.NotSame(first, second);
            Assert.Equal(ConnectionState.Open, second.State);
            Assert.True(first.IsDisposed);

            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();

            // 激活失败的空闲连接按空闲销毁计账（不占名额、无许可证副作用），许可证仍由在借连接持有
            Assert.Equal(1, statistics.TotalReleased);
            Assert.Equal(2, statistics.TotalRequests);
            Assert.Equal(0, statistics.TotalHits);
            Assert.Equal(1, statistics.TotalCreated);
            Assert.Equal(0, statistics.TotalCreateFailed);
            Assert.Equal(0, statistics.TotalExhausted);
            Assert.Equal(0, statistics.TotalCancelled);

            // 名额账目：MaxPoolSize=1，激活失败销毁的是不占名额的空闲库存，许可证仍在借，不允许双重归还
            var semaphore = GetPrivateField<SemaphoreSlim>(manager, "connectionSemaphore");
            Assert.Equal(0, semaphore.CurrentCount);

            // 请求结局恒等式成立
            Assert.Equal(statistics.TotalRequests,
                statistics.TotalHits + statistics.TotalCreated + statistics.TotalExhausted
                + statistics.TotalCreateFailed + statistics.TotalCancelled);
        }

        [Fact]
        public async Task GetOrCreateAsync_WhenQueuedRequestServedByRecycledConnection_KeepsSingleOutcome()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(minPoolSize: 0, maxPoolSize: 1), factory.Object, tracker.Object);

            // 占满唯一名额，使并发请求进入排队等待
            var borrowed = await manager.GetOrCreateAsync();
            var queuedTask = manager.GetOrCreateAsync();

            // 等待排队请求挂起后归还，排队请求应被回收连接唤醒且命中空闲
            await Task.Delay(50);
            manager.Release(borrowed);
            var served = (PoolingDbConnection)await queuedTask.WaitAsync(TimeSpan.FromSeconds(5));

            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();

            // 排队请求被回收连接服务：排队 + 命中各计一次，结局唯一（命中）
            Assert.Equal(2, statistics.TotalRequests);
            Assert.Equal(1, statistics.TotalQueued);
            Assert.Equal(1, statistics.TotalHits);
            Assert.Equal(1, statistics.TotalRecycled);

            // 名额账目：唯一名额由服务后的连接持有
            var semaphore = GetPrivateField<SemaphoreSlim>(manager, "connectionSemaphore");
            Assert.Equal(0, semaphore.CurrentCount);
        }
    }
}
