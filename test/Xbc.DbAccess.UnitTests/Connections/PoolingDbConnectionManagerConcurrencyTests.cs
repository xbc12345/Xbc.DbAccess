using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Reflection;
using Moq;
using Xbc.DbAccess.Diagnostics;
using Xunit;

namespace Xbc.DbAccess.UnitTests.Connections
{
    /// <summary>
    /// PoolingDbConnectionManager 并发账目守恒测试：多线程借还压力下验证名额信号量守恒、
    /// 请求结局恒等式与连接集合收敛，防止并发路径引入名额超发或连接泄漏回归；
    /// 并覆盖预热/归还窗口期释放、预热入库状态与库存回补等生命周期并发行为。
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

        /// <summary>
        /// 通过反射调用私有回补方法（预热与定时清理末尾共用），触发后台回补。
        /// </summary>
        private static void InvokeWarmup(PoolingDbConnectionManager manager)
        {
            var method = typeof(PoolingDbConnectionManager).GetMethod(
                "RefillPoolToMinPoolSize", BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.NotNull(method);
            method.Invoke(manager, null);
        }

        /// <summary>
        /// 等待后台回补任务结束（refillStage 归零）。
        /// </summary>
        private static async Task WaitForRefillAsync(PoolingDbConnectionManager manager)
        {
            var field = typeof(PoolingDbConnectionManager).GetField(
                "refillStage", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(field);
            var stopwatch = Stopwatch.StartNew();
            while ((int)field.GetValue(manager)! != 0 && stopwatch.ElapsedMilliseconds < 10000)
                await Task.Delay(20);
            Assert.Equal(0, (int)field.GetValue(manager)!);
        }

        /// <summary>
        /// 通过反射调用私有清理方法，避免依赖分钟级定时器间隔。
        /// </summary>
        private static void InvokeCleanupIdleConnections(PoolingDbConnectionManager manager)
        {
            var method = typeof(PoolingDbConnectionManager).GetMethod(
                "CleanupIdleConnections", BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.NotNull(method);
            method.Invoke(manager, null);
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
            var semaphore = GetPrivateField<SemaphoreSlim>(manager, "semaphore");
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

            // ValidationSkipInterval 置 1ms 并等待空闲超过该间隔，使第二次借用命中空闲连接时走验证失败分支
            var options = ConnectionTestHelper.CreatePoolOptions(minPoolSize: 0, maxPoolSize: 1);
            options.PoolOptions.ValidationSkipInterval = TimeSpan.FromMilliseconds(1);

            using var manager = new PoolingDbConnectionManager(options, factory.Object, tracker.Object);

            // 首借创建并归还（连接保持 Open 入池）
            var first = (PoolingDbConnection)await manager.GetOrCreateAsync();
            manager.Release(first);

            // 注入健康检查失败：下一次借用激活失败，空闲连接被销毁，由当前请求转新建补位
            var stub = (StubDbConnection)first.UnderlyingConnection;
            stub.CommandStub.ScalarResult = 2;
            Thread.Sleep(50);// 空闲时长超过跳过间隔，确保第二次借用走慢速激活（健康检查）路径

            var second = (PoolingDbConnection)await manager.GetOrCreateAsync();

            // 旧连接已被销毁，拿到的是新建连接
            Assert.NotSame(first, second);
            Assert.Equal(ConnectionState.Open, second.State);
            Assert.True(first.IsDisposed);

            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();

            // 激活失败的空闲连接按空闲销毁计账（不占名额），名额仍由在借连接持有
            Assert.Equal(1, statistics.TotalReleased);
            Assert.Equal(2, statistics.TotalRequests);
            Assert.Equal(0, statistics.TotalHits);
            Assert.Equal(2, statistics.TotalCreated);
            Assert.Equal(0, statistics.TotalCreateFailed);
            Assert.Equal(0, statistics.TotalExhausted);
            Assert.Equal(0, statistics.TotalCancelled);

            // 名额账目：MaxPoolSize=1，激活失败销毁的是不占名额的空闲库存，名额仍在借，不允许双重归还
            var semaphore = GetPrivateField<SemaphoreSlim>(manager, "semaphore");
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
            var semaphore = GetPrivateField<SemaphoreSlim>(manager, "semaphore");
            Assert.Equal(0, semaphore.CurrentCount);
        }

        [Fact]
        public async Task Warmup_WhenManagerDisposedDuringOpen_DiscardsConnectionInsteadOfEnqueue()
        {
            // Open 延迟 1 秒，为「预热任务阻塞在打开连接期间管理器完成释放」的竞态窗口建立确定性前提；
            // 信号量 Dispose 不清零内部计数，CurrentCount 仍读到 MaxPoolSize>0，无复查时预热连接会滞留空闲队列
            var stubs = new List<StubDbConnection>();
            var factory = new Mock<DbProviderFactory>();
            factory.Setup(static f => f.CreateConnection()).Returns(() =>
            {
                var stub = new StubDbConnection { OpenDelay = TimeSpan.FromSeconds(1) };
                lock (stubs)
                    stubs.Add(stub);
                return stub;
            });

            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(minPoolSize: 2, maxPoolSize: 10), factory.Object, tracker.Object);

            // 后台触发预热（回补在后台任务执行），主线程等待预热任务进入 Open 后释放管理器
            InvokeWarmup(manager);

            var stopwatch = Stopwatch.StartNew();
            bool openStarted = false;
            while (!openStarted && stopwatch.ElapsedMilliseconds < 5000)
            {
                Thread.Sleep(5);
                lock (stubs)
                    openStarted = stubs.Any(s => s.OpenCallCount > 0);
            }
            Assert.Contains(stubs, s => s.OpenCallCount > 0);

            manager.Dispose();
            await WaitForRefillAsync(manager);// 等回补任务终结：在途建连完成后的入池前复查销毁已全部落定

            // 预热连接必须被丢弃而非滞留在已释放管理器的空闲队列
            var idleConnections = GetPrivateField<ConcurrentQueue<PoolingDbConnection>>(manager, "idleConnections");
            Assert.Empty(idleConnections);

            lock (stubs)
                Assert.All(stubs, s => Assert.True(s.DisposeCallCount > 0, "预热连接未被销毁，物理资源泄漏。"));
        }

        [Fact]
        public async Task Release_WhenManagerDisposedDuringSessionReset_DiscardsConnectionInsteadOfEnqueue()
        {
            // 会话重置延迟 500ms，归还线程在其间管理器完成释放；入队前复查 IsDisposed 后连接被销毁而非滞留
            var dialect = new Mock<ISqlDialect>();
            dialect.Setup(static d => d.SessionStateResetCommand).Returns("RESET_SESSION");

            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            var options = ConnectionTestHelper.CreatePoolOptions(minPoolSize: 0, maxPoolSize: 10);
            using var manager = new PoolingDbConnectionManager(options, factory.Object, tracker.Object, dialect.Object);

            var connection = (PoolingDbConnection)await manager.GetOrCreateAsync();
            var stub = (StubDbConnection)connection.UnderlyingConnection;
            stub.CommandStub.NonQueryDelay = TimeSpan.FromMilliseconds(500);

            // 后台线程归还（归还流程阻塞在会话重置），主线程等重置命令开始后释放管理器
            var releaseTask = Task.Run(() => manager.Release(connection));

            var stopwatch = Stopwatch.StartNew();
            while (stub.CommandStub.NonQueryLog.Count == 0 && stopwatch.ElapsedMilliseconds < 5000)
                Thread.Sleep(5);
            Assert.NotEmpty(stub.CommandStub.NonQueryLog);

            manager.Dispose();
            await releaseTask.WaitAsync(TimeSpan.FromSeconds(10));

            // 归还中的连接必须被销毁而非滞留在已释放管理器的空闲队列
            var idleConnections = GetPrivateField<ConcurrentQueue<PoolingDbConnection>>(manager, "idleConnections");
            Assert.Empty(idleConnections);
            Assert.True(connection.IsDisposed);
        }

        [Fact]
        public async Task Warmup_PrecreatedConnectionsEnterIdleAsRecycledState()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(minPoolSize: 2, maxPoolSize: 5), factory.Object, tracker.Object);

            InvokeWarmup(manager);
            await WaitForRefillAsync(manager);

            // 预热连接未经借用直接入库，入队前应置已回收状态与入池语义一致（此前为 Active）
            var idleConnections = GetPrivateField<ConcurrentQueue<PoolingDbConnection>>(manager, "idleConnections");
            Assert.Equal(2, idleConnections.Count);
            Assert.All(idleConnections, c => Assert.True(c.IsRecycled, "预热连接入库时未置已回收状态。"));
        }

        [Fact]
        public async Task CleanupIdleConnections_WhenInventoryBelowMinPoolSize_RefillsAsynchronously()
        {
            // Open 延迟 300ms：回补创建慢于清理返回，使「库存清空」断言有稳定的观测窗口
            var factory = new Mock<DbProviderFactory>();
            factory.Setup(static f => f.CreateConnection())
                .Returns(static () => new StubDbConnection { OpenDelay = TimeSpan.FromMilliseconds(300) });
            var tracker = new Mock<IDbConnectionTracker>();

            // MaxLifetime 压到 1 秒使预热库存整体超龄，清理不受 MinPoolSize 下限保护会清空库存
            var options = ConnectionTestHelper.CreatePoolOptions(
                minPoolSize: 3, maxPoolSize: 10, maxLifetime: TimeSpan.FromSeconds(1));
            using var manager = new PoolingDbConnectionManager(options, factory.Object, tracker.Object);

            InvokeWarmup(manager);
            await WaitForRefillAsync(manager);
            var idleConnections = GetPrivateField<ConcurrentQueue<PoolingDbConnection>>(manager, "idleConnections");
            Assert.Equal(3, idleConnections.Count);

            // 等待预热库存整体超龄后触发清理：超龄连接无条件淘汰，库存清零
            await Task.Delay(1200);
            InvokeCleanupIdleConnections(manager);
            Assert.Empty(idleConnections);

            // 清理末尾异步回补至 MinPoolSize 下限
            var refillWait = Stopwatch.StartNew();
            while (idleConnections.Count < 3 && refillWait.ElapsedMilliseconds < 10000)
                Thread.Sleep(20);

            Assert.Equal(3, idleConnections.Count);
            Assert.All(idleConnections, c => Assert.True(c.IsRecycled, "回补连接入库时未置已回收状态。"));
        }
    }
}
