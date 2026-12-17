using Moq;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Reflection;
using Xbc.DbAccess.Diagnostics;
using Xunit;

namespace Xbc.DbAccess.UnitTests.Connections
{
    /// <summary>
    /// PoolingDbConnectionManager 补充覆盖测试：池预创建、统计计数器、空闲清理、
    /// 释放窗口期事件与竞态防御等此前未覆盖的行为分支。
    /// </summary>
    public class PoolingDbConnectionManagerCoverageTests
    {
        #region 辅助方法

        /// <summary>
        /// 通过反射调用私有清理方法，避免依赖 10 分钟的定时器间隔。
        /// </summary>
        private static void InvokeCleanupIdleConnections(PoolingDbConnectionManager manager)
        {
            var method = typeof(PoolingDbConnectionManager).GetMethod(
                "CleanupIdleConnections", BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.NotNull(method);
            method.Invoke(manager, null);
        }

        /// <summary>
        /// 通过反射调用私有回补方法（预热与定时清理末尾共用），并等待后台回补任务结束。
        /// </summary>
        private static async Task InvokeWarmupAsync(PoolingDbConnectionManager manager)
        {
            var method = typeof(PoolingDbConnectionManager).GetMethod(
                "RefillPoolToMinPoolSize", BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.NotNull(method);
            method.Invoke(manager, null);

            await WaitForRefillAsync(manager);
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
        /// 获取池化连接的内部 stub 连接，用于配置行为（延迟、异常等）。
        /// </summary>
        private static StubDbConnection InnerOf(PoolingDbConnection connection)
        {
            return (StubDbConnection)connection.UnderlyingConnection;
        }

        #endregion

        #region 池预创建测试

        [Fact]
        public async Task Warmup_WithMinPoolSize_PrecreatesIdleConnectionsAndTracks()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(minPoolSize: 3, maxPoolSize: 5), factory.Object, tracker.Object);

            // 预创建已移出构造函数：构造完成时池尚无连接
            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(0, statistics.IdleConnections);
            Assert.Equal(0, statistics.TotalCreated);
            tracker.Verify(
                t => t.StartTracking(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<double>()), Times.Never);

            // 触发预热：回补在后台执行，库存补齐后 MinPoolSize 个连接全部就位并开始追踪
            await InvokeWarmupAsync(manager);

            statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(0, statistics.TotalCreated);
            Assert.Equal(3, statistics.IdleConnections);
            Assert.Equal(0, statistics.ActiveConnections);
            Assert.Equal(3, statistics.MinPoolSize);
            Assert.Equal(5, statistics.MaxPoolSize);
            Assert.Equal(3, statistics.AliveConnections);
            tracker.Verify(
                t => t.StartTracking(It.IsAny<Guid>(), It.IsAny<Guid>(), 0d), Times.Exactly(3));
        }

        [Fact]
        public async Task GetOrCreateAsync_FirstBorrow_TriggersLazyWarmup()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(minPoolSize: 3, maxPoolSize: 5), factory.Object, tracker.Object);

            var first = (PoolingDbConnection)await manager.GetOrCreateAsync();

            // 首借不等待预热：池无库存现场创建，同时触发后台回补（回补创建不计入请求结局统计）
            Assert.False(first.IsDisposed);
            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(1, statistics.TotalCreated);
            Assert.Equal(0, statistics.TotalHits);
            Assert.Equal(1, statistics.ActiveConnections);

            // 等待回补结束：库存补齐至 MinPoolSize（回补创建不计入 TotalCreated）
            await WaitForRefillAsync(manager);
            statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(1, statistics.TotalCreated);
            Assert.Equal(3, statistics.IdleConnections);
            Assert.Equal(1, statistics.ActiveConnections);
        }

        [Fact]
        public async Task Warmup_WhenCreateConnectionThrows_DisposesAndSkipsWithoutStatistics()
        {
            var factory = new Mock<DbProviderFactory>();
            factory.Setup(static f => f.CreateConnection())
                .Throws(new InvalidOperationException("创建连接失败"));
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(minPoolSize: 2), factory.Object, tracker.Object);

            await InvokeWarmupAsync(manager);

            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(0, statistics.TotalCreateFailed);
            Assert.Equal(0, statistics.TotalCreated);
            Assert.Equal(0, statistics.IdleConnections);
        }

        [Fact]
        public async Task Warmup_WhenStartTrackingThrows_ActualDisposesConnection()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();
            tracker.Setup(static t => t.StartTracking(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<double>()))
                .Throws(new InvalidOperationException("追踪失败"));

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(minPoolSize: 1), factory.Object, tracker.Object);

            await InvokeWarmupAsync(manager);

            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();

            // 预创建环节失败不计入请求结局统计，追踪失败时连接尚未入队，兜底销毁后不留残余；生命周期结束事件按空闲销毁统计
            Assert.Equal(0, statistics.TotalCreated);
            Assert.Equal(0, statistics.TotalCreateFailed);
            Assert.Equal(0, statistics.IdleConnections);
            Assert.Equal(1, statistics.TotalReleased);
            tracker.Verify(
                t => t.StartTracking(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<double>()), Times.Once);
        }

        [Fact]
        public async Task Warmup_WhenLicensesExhausted_DiscardsPrecreatedInventory()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(minPoolSize: 1, maxPoolSize: 1),
                factory.Object, tracker.Object);

            factory.Setup(static f => f.CreateConnection())
                .Returns(static () => new StubDbConnection { OpenDelay = TimeSpan.FromMilliseconds(1000) });

            // 首借触发后台预热（后台建 1 条）并现场建连，消耗唯一名额；并发借用者排队等名额
            var firstTask = Task.Run(() => manager.GetOrCreateAsync());
            await Task.Delay(200);
            var concurrentTask = manager.GetOrCreateAsync();

            var first = (PoolingDbConnection)await firstTask.WaitAsync(TimeSpan.FromSeconds(10));

            // 预热连接建连完成入库时名额已被首借持有（CurrentCount==0），库存入库会突破存活上限，应放弃入库直接销毁
            await WaitForRefillAsync(manager);

            manager.Release(first);// 归还唤醒排队的并发借用者

            var concurrent = (PoolingDbConnection)await concurrentTask.WaitAsync(TimeSpan.FromSeconds(10));

            // 放弃的库存不留统计与追踪痕迹（退订生命周期事件后销毁），仅首借的现场创建计入创建与回收
            manager.Release(concurrent);

            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(1, statistics.TotalCreated);
            Assert.Equal(0, statistics.TotalCreateFailed);
            Assert.Equal(0, statistics.TotalReleased);
            Assert.Same(first, concurrent);
            Assert.Equal(2, statistics.TotalRecycled);
            Assert.Equal(1, statistics.TotalHits);
            Assert.Equal(0, statistics.ActiveConnections);
            Assert.Equal(1, statistics.IdleConnections);
        }

        #endregion

        #region 获取连接测试

        [Fact]
        public async Task GetOrCreateAsync_WhenOpenFails_RecordsCreateFailedAndRereleasesLicense()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();
            var options = ConnectionTestHelper.CreatePoolOptions(maxPoolSize: 1);

            using var manager = new PoolingDbConnectionManager(options, factory.Object, tracker.Object);

            factory.Setup(static f => f.CreateConnection())
                .Returns(() => new StubDbConnection { OpenException = new InvalidOperationException("打开失败") });

            _ = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.GetOrCreateAsync());

            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(1, statistics.TotalRequests);
            Assert.Equal(1, statistics.TotalCreateFailed);
            Assert.Equal(0, statistics.TotalCreated);

            // 创建失败已归还名额：恢复工厂后可继续创建，池未被失败请求占满
            factory.Setup(static f => f.CreateConnection()).Returns(() => new StubDbConnection());
            _ = await manager.GetOrCreateAsync();

            statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(2, statistics.TotalRequests);
            Assert.Equal(1, statistics.TotalCreated);
        }

        [Fact]
        public async Task GetOrCreateAsync_AfterRelease_HitsIdleConnection()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(), factory.Object, tracker.Object);

            var first = (PoolingDbConnection)await manager.GetOrCreateAsync();
            manager.Release(first);

            var second = (PoolingDbConnection)await manager.GetOrCreateAsync();

            Assert.Same(first, second);
            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(2, statistics.TotalRequests);
            Assert.Equal(1, statistics.TotalHits);
            Assert.Equal(1, statistics.TotalRecycled);
            Assert.Equal(1, statistics.TotalCreated);
            tracker.Verify(
                t => t.MarkReacquired(first.ConnectionId, It.IsAny<double>()), Times.Once);
        }

        [Fact]
        public async Task GetOrCreateAsync_SkipsDisposedIdleConnection()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(), factory.Object, tracker.Object);

            var first = (PoolingDbConnection)await manager.GetOrCreateAsync();
            manager.Release(first);

            // 模拟归还后连接被竞态销毁：空闲队列中滞留已释放的连接
            first.ActualDispose();

            var second = (PoolingDbConnection)await manager.GetOrCreateAsync();

            Assert.NotSame(first, second);
            Assert.True(first.IsDisposed);
            Assert.False(second.IsDisposed);

            // 已释放连接按空闲销毁计数，不命中空闲队列
            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(2, statistics.TotalRequests);
            Assert.Equal(2, statistics.TotalCreated);
            Assert.Equal(0, statistics.TotalHits);
            Assert.Equal(1, statistics.TotalRecycled);
            Assert.Equal(1, statistics.TotalReleased);
        }

        [Fact]
        public async Task GetOrCreateAsync_WhenPoolExhausted_RecordsQueuedAndExhausted()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();
            var options = ConnectionTestHelper.CreatePoolOptions(maxPoolSize: 1);
            options.PoolOptions.ConnectionWaitTimeout = TimeSpan.FromMilliseconds(100);

            using var manager = new PoolingDbConnectionManager(options, factory.Object, tracker.Object);

            _ = await manager.GetOrCreateAsync();
            _ = await Assert.ThrowsAsync<PoolingDbConnectionExhaustedException>(() => manager.GetOrCreateAsync());

            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(2, statistics.TotalRequests);
            Assert.Equal(1, statistics.TotalQueued);
            Assert.Equal(1, statistics.TotalExhausted);
            Assert.Equal(1, statistics.TotalCreated);
        }

        [Fact]
        public async Task GetOrCreateAsync_QueuedRequest_IsServedByRecycledConnection()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();
            var options = ConnectionTestHelper.CreatePoolOptions(maxPoolSize: 1);

            using var manager = new PoolingDbConnectionManager(options, factory.Object, tracker.Object);

            var first = await manager.GetOrCreateAsync();

            // 第二个请求进入排队等待，由归还的连接唤醒
            var waiter = manager.GetOrCreateAsync();
            await Task.Delay(200);
            manager.Release(first);

            var served = await waiter;

            Assert.NotNull(served);
            Assert.Same(first, served);
            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(2, statistics.TotalRequests);
            Assert.Equal(1, statistics.TotalQueued);
            Assert.Equal(1, statistics.TotalHits);
            Assert.Equal(1, statistics.TotalRecycled);
        }

        [Fact]
        public async Task GetOrCreateAsync_QueuedRequest_WhenCancelled_RecordsCancelled()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();
            var options = ConnectionTestHelper.CreatePoolOptions(maxPoolSize: 1);

            using var manager = new PoolingDbConnectionManager(options, factory.Object, tracker.Object);

            var first = await manager.GetOrCreateAsync();
            using var cts = new CancellationTokenSource();

            var waiter = manager.GetOrCreateAsync(cts.Token);
            await Task.Delay(200);
            cts.Cancel();

            _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter);
            manager.Release(first);

            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(2, statistics.TotalRequests);
            Assert.Equal(1, statistics.TotalQueued);
            Assert.Equal(1, statistics.TotalCancelled);
            Assert.Equal(1, statistics.TotalCancelledWhileQueued);// 排队等待阶段取消，未接触连接
            Assert.Equal(0, statistics.TotalHits);
        }

        #endregion

        #region 释放连接测试

        [Fact]
        public void Release_WhenConnectionIsNotPooling_IgnoresConnection()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(), factory.Object, tracker.Object);

            using var foreignConnection = new StubDbConnection();
            foreignConnection.Open();

            manager.Release(foreignConnection);

            // 非池化连接不受管理器管理：不应被关闭或销毁
            Assert.Equal(0, foreignConnection.CloseCallCount);
            Assert.Equal(0, foreignConnection.DisposeCallCount);
        }

        #endregion

        #region 定时清理空闲连接测试

        [Fact]
        public async Task CleanupIdleConnections_DisposesAgedIdleConnection()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(maxIdleTime: TimeSpan.FromMilliseconds(1)),
                factory.Object, tracker.Object);

            var connection = (PoolingDbConnection)await manager.GetOrCreateAsync();
            manager.Release(connection);
            await Task.Delay(100);// 超过 MaxIdleTime

            InvokeCleanupIdleConnections(manager);

            Assert.True(connection.IsDisposed);
            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(0, statistics.IdleConnections);
            Assert.Equal(1, statistics.TotalRecycled);
            Assert.Equal(1, statistics.TotalReleased);
        }

        [Fact]
        public async Task 清理判定_借出持有时长不计入空闲时长()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(
                    maxIdleTime: TimeSpan.FromSeconds(1),
                    maxLifetime: TimeSpan.Zero),// 不启用寿命上限，隔离空闲判定
                factory.Object, tracker.Object);

            var connection = (PoolingDbConnection)await manager.GetOrCreateAsync();

            // 借出持有时长超过 MaxIdleTime，模拟长事务或长读取的归还场景；
            // 空闲时长自归还起算，借出期间的持有时长不计入，连接获得完整的空闲保留期
            await Task.Delay(1500);
            manager.Release(connection);

            InvokeCleanupIdleConnections(manager);

            Assert.False(connection.IsDisposed);
            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(0, statistics.TotalReleased);
            Assert.Equal(1, statistics.IdleConnections);

            // 保留的连接可正常复用
            var second = (PoolingDbConnection)await manager.GetOrCreateAsync();

            Assert.Same(connection, second);
            Assert.Equal(1, statistics.TotalRecycled);
        }

        [Fact]
        public async Task CleanupIdleConnections_KeepsFreshConnectionsAndBreaksAtBoundary()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(), factory.Object, tracker.Object);

            var first = (PoolingDbConnection)await manager.GetOrCreateAsync();
            var second = (PoolingDbConnection)await manager.GetOrCreateAsync();
            manager.Release(first);
            manager.Release(second);

            InvokeCleanupIdleConnections(manager);

            // 连接空闲时长未超过 MaxIdleTime：全部保留
            Assert.False(first.IsDisposed);
            Assert.False(second.IsDisposed);
            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(2, statistics.IdleConnections);
            Assert.Equal(0, statistics.TotalReleased);
        }

        [Fact]
        public async Task CleanupIdleConnections_RespectsMinPoolSizeFloor()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(
                    minPoolSize: 2, maxIdleTime: TimeSpan.FromMilliseconds(1)),
                factory.Object, tracker.Object);

            // 预热 2 条库存；借出 1 条（idle=1）后回补 1 条凑满，归还后空闲数 3 超过下限
            await InvokeWarmupAsync(manager);
            var borrowed = (PoolingDbConnection)await manager.GetOrCreateAsync();
            await InvokeWarmupAsync(manager);
            await WaitForRefillAsync(manager);
            manager.Release(borrowed);
            await Task.Delay(100);

            InvokeCleanupIdleConnections(manager);

            // 3 个超时空闲连接仅清理到 MinPoolSize 下限：队首 1 个销毁，其余 2 个保留
            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(2, statistics.IdleConnections);
            Assert.Equal(1, statistics.TotalReleased);
        }

        [Fact]
        public async Task CleanupIdleConnections_SkipsDisposedIdleConnection()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(), factory.Object, tracker.Object);

            var connection = (PoolingDbConnection)await manager.GetOrCreateAsync();
            manager.Release(connection);
            connection.ActualDispose();

            InvokeCleanupIdleConnections(manager);

            // 已释放连接直接出队跳过：不再计入销毁，也不会重新入队
            Assert.True(connection.IsDisposed);
            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(0, statistics.IdleConnections);
            Assert.Equal(1, statistics.TotalReleased);
        }

        [Fact]
        public async Task CleanupIdleConnections_WhenManagerDisposed_ReturnsImmediately()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(), factory.Object, tracker.Object);

            var connection = (PoolingDbConnection)await manager.GetOrCreateAsync();
            manager.Release(connection);

            manager.Dispose();

            // 已释放管理器上手动触发清理：入口守卫直接返回，不抛异常
            Exception exception = Record.Exception(() => InvokeCleanupIdleConnections(manager));
            Assert.Null(exception);
            Assert.True(connection.IsDisposed);
        }

        [Fact]
        public async Task CleanupIdleConnections_WhenConnectionDisposeThrows_SwallowsException()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(maxIdleTime: TimeSpan.FromMilliseconds(1)),
                factory.Object, tracker.Object);

            var connection = (PoolingDbConnection)await manager.GetOrCreateAsync();
            InnerOf(connection).DisposeException = new InvalidOperationException("销毁失败");
            manager.Release(connection);
            await Task.Delay(100);

            Exception exception = Record.Exception(() => InvokeCleanupIdleConnections(manager));

            // 清理循环吞掉连接销毁异常，仅记录日志
            Assert.Null(exception);
            Assert.True(connection.IsDisposed);
        }

        #endregion

        #region 释放窗口期事件测试

        [Fact]
        public async Task Dispose_WhileDisposing_RecycledEventDisposesConnection()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(maxPoolSize: 5), factory.Object, tracker.Object);

            var first = (PoolingDbConnection)await manager.GetOrCreateAsync();
            var second = (PoolingDbConnection)await manager.GetOrCreateAsync();
            InnerOf(first).DisposeDelay = TimeSpan.FromMilliseconds(300);// 拓宽释放窗口

            var disposeTask = Task.Run(() => manager.Dispose());
            ConnectionTestHelper.WaitForDisposing(manager);

            // 释放窗口期内归还连接：直接销毁而非回收入池
            manager.Release(second);
            await disposeTask;

            Assert.True(second.IsDisposed);
            // 释放窗口期归还走直接销毁路径（生命周期终结至少结束追踪一次；与 Dispose 清理循环的相对时序
            // 决定兜底是否再触发一次，两种先后均合法，故用 AtLeastOnce 断言销毁终结语义）
            tracker.Verify(t => t.EndTracking(second.ConnectionId), Times.AtLeastOnce);
        }

        [Fact]
        public async Task LifecycleEnded_WhileDisposing_EndsTrackingWithoutRelease()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(maxPoolSize: 5), factory.Object, tracker.Object);

            var connection = (PoolingDbConnection)await manager.GetOrCreateAsync();

            // 直接置位已释放状态（不启动 Dispose 循环，避免与循环清理的退订时序竞态，保证断言确定性）
            var disposeStateField = typeof(DisposableBase).GetField("disposeState", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(disposeStateField);
            var disposeState = (DisposableState)disposeStateField.GetValue(manager);
            Assert.True(disposeState.TryDispose());

            // 释放窗口期内连接生命周期结束：不归还名额（信号量销毁竞态），但处理器必须结束追踪，
            // 否则清理回调正处理的连接（已出队、不在任何集合中）的追踪记录永久滞留
            var method = typeof(PoolingDbConnectionManager).GetMethod(
                "Connection_LifecycleEnded", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(method);
            method.Invoke(manager, new object?[] { connection, connection.ConnectionId });

            tracker.Verify(t => t.EndTracking(connection.ConnectionId), Times.Exactly(1));
        }

        #endregion

        #region 借用者取消统计测试

        [Fact]
        public async Task GetOrCreateAsync_WhenActivationCancelledMidFlight_AbortsAndRecordsDestroyedByCancellation()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(), factory.Object, tracker.Object);

            var first = (PoolingDbConnection)await manager.GetOrCreateAsync();
            manager.Release(first);

            // 激活打开阶段被借用者取消（延迟打开期间令牌取消）：中止获取并销毁中断的连接，
            // 结局记为取消、连接销毁单列统计，不再继续尝试空闲队列与新建
            InnerOf(first).SetState(ConnectionState.Closed);
            InnerOf(first).OpenException = new OperationCanceledException("借用者取消");
            InnerOf(first).OpenDelay = TimeSpan.FromSeconds(2);

            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

            _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.GetOrCreateAsync(cts.Token));

            Assert.True(first.IsDisposed);// 激活中断的连接被销毁
            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(2, statistics.TotalRequests);
            Assert.Equal(1, statistics.TotalCancelled);
            Assert.Equal(1, statistics.TotalDestroyedByCancellation);
            Assert.Equal(1, statistics.TotalCreated);// 未新建补位
            Assert.Equal(0, statistics.TotalHits);
        }

        [Fact]
        public async Task GetOrCreateAsync_WhenCreateCancelledByBorrower_RecordsDestroyedByCancellation()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(), factory.Object, tracker.Object);

            factory.Setup(static f => f.CreateConnection())
                .Returns(() => new StubDbConnection { OpenException = new OperationCanceledException("借用者取消") });

            using var cts = new CancellationTokenSource();
            cts.Cancel();

            _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.GetOrCreateAsync(cts.Token));

            // 创建阶段借用者取消：结局单列为取消（与创建失败互斥），连接销毁单独计入取消销毁统计
            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(1, statistics.TotalRequests);
            Assert.Equal(1, statistics.TotalCancelled);
            Assert.Equal(0, statistics.TotalCreateFailed);
            Assert.Equal(1, statistics.TotalDestroyedByCancellation);
            Assert.Equal(0, statistics.TotalCreated);
        }

        [Fact]
        public async Task GetOrCreateAsync_WhenTokenPreCancelled_PreservesIdleStock()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(), factory.Object, tracker.Object);

            var idle = (PoolingDbConnection)await manager.GetOrCreateAsync();
            manager.Release(idle);

            // 空闲连接与新建连接的打开都抛取消异常，模拟取消令牌命中慢速激活的场景
            InnerOf(idle).SetState(ConnectionState.Closed);
            InnerOf(idle).OpenException = new OperationCanceledException("借用者取消");
            factory.Setup(static f => f.CreateConnection())
                .Returns(() => new StubDbConnection { OpenException = new OperationCanceledException("借用者取消") });

            using var cts = new CancellationTokenSource();
            cts.Cancel();

            // 令牌先于请求取消：不得出队消耗空闲库存（旧实现会逐条销毁慢速激活的陈旧连接），请求以标准取消收场
            _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.GetOrCreateAsync(cts.Token));

            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(2, statistics.TotalRequests);
            Assert.Equal(1, statistics.TotalCancelled);
            Assert.Equal(1, statistics.TotalDestroyedByCancellation);// 仅创建尝试的半成品连接
            Assert.Equal(0, statistics.TotalHits);
            Assert.False(idle.IsDisposed);// 空闲库存未被销毁

            // 库存完好：清除打开异常后，新请求命中原空闲连接
            InnerOf(idle).OpenException = null;
            factory.Setup(static f => f.CreateConnection()).Returns(() => new StubDbConnection());
            var second = (PoolingDbConnection)await manager.GetOrCreateAsync();
            Assert.Same(idle, second);

            statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(1, statistics.TotalHits);
            Assert.Equal(1, statistics.TotalCreated);// 未新建，复用原连接
        }

        #endregion

        #region 会话状态重置测试

        [Fact]
        public async Task Release_RunsSessionResetCommandsBeforeEnqueue()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();
            var dialect = new Mock<ISqlDialect>();
            dialect.Setup(static d => d.ScalarSelectFromClause).Returns((string)null);
            dialect.Setup(static d => d.SessionStateResetCommand)
                .Returns("ROLLBACK; SET SESSION sql_mode = DEFAULT");

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(), factory.Object, tracker.Object, dialect.Object);

            var connection = (PoolingDbConnection)await manager.GetOrCreateAsync();
            manager.Release(connection);

            // 回池时执行方言重置命令，随后连接入池
            Assert.False(connection.IsDisposed);
            Assert.Equal(new[] { "ROLLBACK; SET SESSION sql_mode = DEFAULT" }, InnerOf(connection).CommandStub.NonQueryLog);
            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(1, statistics.TotalRecycled);
            Assert.Equal(1, statistics.IdleConnections);

            // 重置后的连接可正常复用
            var second = (PoolingDbConnection)await manager.GetOrCreateAsync();

            Assert.Same(connection, second);
            statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(1, statistics.TotalHits);
        }

        [Fact]
        public async Task Release_WhenSessionResetCommandFails_DestroysConnectionInsteadOfEnqueue()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();
            var dialect = new Mock<ISqlDialect>();
            dialect.Setup(static d => d.ScalarSelectFromClause).Returns((string)null);
            dialect.Setup(static d => d.SessionStateResetCommand).Returns("BAD_RESET");

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(), factory.Object, tracker.Object, dialect.Object);

            var connection = (PoolingDbConnection)await manager.GetOrCreateAsync();
            InnerOf(connection).CommandStub.ExecuteNonQueryException = new InvalidOperationException("重置失败");

            manager.Release(connection);

            // 重置失败视同连接失效：不入池直接销毁，名额已归还
            Assert.True(connection.IsDisposed);
            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(0, statistics.TotalRecycled);
            Assert.Equal(0, statistics.IdleConnections);
            Assert.Equal(1, statistics.TotalReleased);

            // 下一个借用者现场重建，不命中已销毁的连接
            var second = (PoolingDbConnection)await manager.GetOrCreateAsync();

            Assert.NotSame(connection, second);
            statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(2, statistics.TotalCreated);
            Assert.Equal(0, statistics.TotalHits);
        }

        [Fact]
        public async Task Release_WhenSessionResetDisabled_SkipsResetCommands()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();
            var dialect = new Mock<ISqlDialect>();
            dialect.Setup(static d => d.ScalarSelectFromClause).Returns((string)null);
            dialect.Setup(static d => d.SessionStateResetCommand).Returns("ROLLBACK");

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(enableSessionStateReset: false), factory.Object, tracker.Object, dialect.Object);

            var connection = (PoolingDbConnection)await manager.GetOrCreateAsync();
            manager.Release(connection);

            // 开关关闭：不执行重置命令，连接正常入池复用
            Assert.Empty(InnerOf(connection).CommandStub.NonQueryLog);
            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(1, statistics.TotalRecycled);

            var second = (PoolingDbConnection)await manager.GetOrCreateAsync();

            Assert.Same(connection, second);
            statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(1, statistics.TotalHits);
        }

        #endregion

        #region 连接最大寿命测试

        [Fact]
        public async Task Release_WhenConnectionLifetimeExpired_DestroysInsteadOfEnqueue()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(maxLifetime: TimeSpan.FromMilliseconds(50)),
                factory.Object, tracker.Object);

            var connection = (PoolingDbConnection)await manager.GetOrCreateAsync();
            await Task.Delay(100);// 超过 MaxLifetime
            manager.Release(connection);

            // 归还时超龄：不入空闲队列直接销毁，名额归还为可创建余量
            Assert.True(connection.IsDisposed);
            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(0, statistics.IdleConnections);
            Assert.Equal(0, statistics.TotalRecycled);
            Assert.Equal(1, statistics.TotalReleased);
            Assert.Equal(1, statistics.TotalCreated);

            // 下一个借用者现场重建，不命中已销毁的连接
            var second = (PoolingDbConnection)await manager.GetOrCreateAsync();

            Assert.NotSame(connection, second);
            Assert.False(second.IsDisposed);
            statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(2, statistics.TotalCreated);
            Assert.Equal(2, statistics.TotalRequests);
            Assert.Equal(0, statistics.TotalHits);
        }

        [Fact]
        public async Task GetOrCreateAsync_WhenWarmedConnectionLifetimeExpired_DisposesAndRecreates()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(minPoolSize: 1, maxLifetime: TimeSpan.FromMilliseconds(50)),
                factory.Object, tracker.Object);

            await InvokeWarmupAsync(manager);
            await Task.Delay(100);// 预创建库存超龄

            var connection = (PoolingDbConnection)await manager.GetOrCreateAsync();

            // 借用时发现库存超龄：激活前销毁，现场重建，不命中空闲队列；预创建库存不计入请求结局统计
            Assert.False(connection.IsDisposed);
            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(1, statistics.TotalCreated);
            Assert.Equal(0, statistics.TotalHits);
            Assert.Equal(1, statistics.TotalReleased);
            Assert.Equal(0, statistics.IdleConnections);
            Assert.Equal(1, statistics.ActiveConnections);
        }

        [Fact]
        public async Task CleanupIdleConnections_WhenLifetimeExpired_DisposesRegardlessOfMinPoolSizeFloor()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(minPoolSize: 2, maxLifetime: TimeSpan.FromMilliseconds(50)),
                factory.Object, tracker.Object);

            var connection = (PoolingDbConnection)await manager.GetOrCreateAsync();
            await WaitForRefillAsync(manager);// 等待首借触发的回补库存就位
            await Task.Delay(100);// 超过 MaxLifetime（MaxIdleTime 未超时），借出连接与库存全部超龄
            manager.Release(connection);// 归还时超龄直接销毁，不入池

            InvokeCleanupIdleConnections(manager);
            await WaitForRefillAsync(manager);// 清理末尾触发的回补完成后断言

            // 超龄清理不受 MinPoolSize 下限保护：借出连接归还时超龄销毁、库存清理时超龄销毁
            Assert.True(connection.IsDisposed);
            var statistics = (PoolingDbConnectionStatistics)manager.GetStatistics();
            Assert.Equal(3, statistics.TotalReleased);// 归还销毁 1 + 清理销毁 2
            Assert.Equal(0, statistics.TotalRecycled);
            Assert.Equal(1, statistics.TotalCreated);// 仅首借现场创建计入，回补库存不计
            Assert.Equal(2, statistics.IdleConnections);// 清理末尾回补的库存
        }

        #endregion

        #region 空闲清理与管理器释放的竞态测试

        /// <summary>
        /// 将池化连接的创建时间戳改为指定秒龄，使连接按最大寿命判定过期（readonly 字段经反射改写）。
        /// </summary>
        private static void MakeExpiredByLifetime(PoolingDbConnection connection, double ageSeconds)
        {
            var field = typeof(PoolingDbConnection).GetField(
                "createdAtTimestamp", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(field);

            field.SetValue(connection, StopwatchClock.ElapsedTicks - (long)(ageSeconds * StopwatchClock.Frequency));
        }

        /// <summary>
        /// 管理器释放与清理回调并发时，回调恢复后保留入队的连接由回调末尾补排空销毁，不滞留在已释放的池中。
        /// </summary>
        [Fact]
        public async Task Dispose_ConcurrentWithCleanup_DrainsIdleConnectionsAtCallbackTail()
        {
            var factory = ConnectionTestHelper.CreateStubFactory();
            var tracker = new Mock<IDbConnectionTracker>();

            using var manager = new PoolingDbConnectionManager(
                ConnectionTestHelper.CreatePoolOptions(
                    minPoolSize: 0,
                    maxPoolSize: 10,
                    maxLifetime: TimeSpan.FromSeconds(10),
                    cleanupInterval: TimeSpan.FromMilliseconds(50)),
                factory.Object, tracker.Object);

            var a = (PoolingDbConnection)await manager.GetOrCreateAsync();
            var b = (PoolingDbConnection)await manager.GetOrCreateAsync();
            var c = (PoolingDbConnection)await manager.GetOrCreateAsync();
            a.Close();
            b.Close();
            c.Close();

            // A 改为寿命过期并拉长其销毁耗时，清理回调卡在 A 的 ActualDispose 里；B、C 保持健康由回调保留入队
            MakeExpiredByLifetime(a, 100);
            InnerOf(a).DisposeDelay = TimeSpan.FromSeconds(2);

            // 等待定时器回调启动并进入 A 的销毁耗时（ActualDispose 先 Exchange 置终态），建立确定性交错前提
            var stopwatch = Stopwatch.StartNew();
            while (!a.IsDisposed && stopwatch.ElapsedMilliseconds < 5000)
                Thread.Sleep(5);

            Assert.True(a.IsDisposed, "清理回调未接管 A，竞态测试前提不成立。");

            // 回调卡在 A 的销毁耗时时并发释放管理器；回调恢复后保留 B、C 入队，末尾补排空负责销毁，
            // 主线程 Dispose 的单次排空发生在补排空之后，仅做空转收尾
            manager.Dispose();

            Assert.True(a.IsDisposed);
            Assert.True(b.IsDisposed);
            Assert.True(c.IsDisposed);
        }

        #endregion
    }
}
