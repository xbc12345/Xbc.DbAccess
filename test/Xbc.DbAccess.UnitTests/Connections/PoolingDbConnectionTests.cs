using Moq;
using System.Data;
using System.Data.Common;
using Xunit;

namespace Xbc.DbAccess.UnitTests.Connections
{
    /// <summary>
    /// PoolingDbConnection 的单元测试。
    /// </summary>
    public class PoolingDbConnectionTests : IDisposable
    {
        private readonly Mock<DbConnection> _mockInnerConnection;
        private readonly PoolingDbConnection _connection;

        public PoolingDbConnectionTests()
        {
            _mockInnerConnection = new Mock<DbConnection>();
            _ = _mockInnerConnection.Setup(static c => c.Database).Returns("TestDb");
            _connection = new PoolingDbConnection(_mockInnerConnection.Object);
        }

        public void Dispose()
        {
            // 确保连接被实际释放
            if (!_connection.IsDisposed)
            {
                _connection.ActualDispose();
            }

            GC.SuppressFinalize(this);
        }

        #region 构造函数测试

        [Fact]
        public void Constructor_NullInnerConnection_ThrowsArgumentNullException()
        {
            _ = Assert.Throws<ArgumentNullException>(() =>
                new PoolingDbConnection(null));
        }

        [Fact]
        public void Constructor_ValidParameters_CreatesConnection()
        {
            Assert.NotNull(_connection);
            Assert.NotEqual(Guid.Empty, _connection.ConnectionId);
            Assert.False(_connection.IsDisposed);
            Assert.False(_connection.IsRecycled);
        }

        #endregion

        #region IsRecycled 测试

        [Fact]
        public void IsRecycled_WhenCreated_ReturnsFalse()
        {
            Assert.False(_connection.IsRecycled);
        }

        [Fact]
        public void IsRecycled_AfterClose_ReturnsTrue()
        {
            _ = _mockInnerConnection.Setup(static c => c.Open());
            _connection.Open();

            _connection.Close();

            Assert.True(_connection.IsRecycled);
        }

        [Fact]
        public void IsRecycled_AfterDispose_ReturnsTrue()
        {
            _connection.Dispose();

            Assert.True(_connection.IsRecycled);
        }

        [Fact]
        public void IsRecycled_AfterActualDispose_ReturnsTrue()
        {
            _connection.ActualDispose();

            Assert.True(_connection.IsRecycled);
            Assert.True(_connection.IsDisposed);
        }

        #endregion

        #region IsDisposed 测试

        [Fact]
        public void IsDisposed_WhenCreated_ReturnsFalse()
        {
            Assert.False(_connection.IsDisposed);
        }

        [Fact]
        public void IsDisposed_AfterActualDispose_ReturnsTrue()
        {
            _connection.ActualDispose();

            Assert.True(_connection.IsDisposed);
        }

        [Fact]
        public void IsDisposed_AfterClose_ReturnsFalse()
        {
            _ = _mockInnerConnection.Setup(static c => c.Open());
            _connection.Open();

            _connection.Close();

            Assert.False(_connection.IsDisposed);
        }

        #endregion

        #region Open 测试

        [Fact]
        public void Open_WhenNotDisposed_OpensInnerConnection()
        {
            _ = _mockInnerConnection.Setup(static c => c.Open());

            _connection.Open();

            _mockInnerConnection.Verify(static c => c.Open(), Times.Once);
        }

        [Fact]
        public void Open_WhenDisposed_ThrowsObjectDisposedException()
        {
            _connection.ActualDispose();

            _ = Assert.Throws<ObjectDisposedException>(_connection.Open);
        }

        [Fact]
        public void Open_WhenRecycled_ThrowsPoolingDbConnectionRecycledException()
        {
            _ = _mockInnerConnection.Setup(static c => c.Open());
            _connection.Open();
            _connection.Close();

            _ = Assert.Throws<PoolingDbConnectionRecycledException>(_connection.Open);
        }

        #endregion

        #region OpenAsync 测试

        [Fact]
        public async Task OpenAsync_WhenNotDisposed_OpensInnerConnection()
        {
            _ = _mockInnerConnection.Setup(static c => c.OpenAsync(default)).Returns(Task.CompletedTask);

            await _connection.OpenAsync();

            _mockInnerConnection.Verify(static c => c.OpenAsync(default), Times.Once);
        }

        [Fact]
        public async Task OpenAsync_WhenDisposed_ThrowsObjectDisposedException()
        {
            _connection.ActualDispose();

            _ = await Assert.ThrowsAsync<ObjectDisposedException>(_connection.OpenAsync);
        }

        #endregion

        #region Close 测试

        [Fact]
        public void Close_WhenActive_TriggersRecycledEvent()
        {
            _ = _mockInnerConnection.Setup(c => c.Open());
            _connection.Open();

            bool eventRaised = false;
            _connection.Recycled += (sender, e) =>
            {
                eventRaised = true;
            };

            _connection.Close();

            Assert.True(eventRaised);
        }

        [Fact]
        public void Close_WhenNotActive_DoesNotThrow()
        {
            Exception exception = Record.Exception(_connection.Close);

            Assert.Null(exception);
        }

        #endregion

        #region Dispose 测试

        [Fact]
        public void Dispose_TriggersRecycledEvent()
        {
            bool eventRaised = false;
            _connection.Recycled += (sender, e) =>
            {
                eventRaised = true;
            };

            _connection.Dispose();

            Assert.True(eventRaised);
        }

        [Fact]
        public void Dispose_MultipleTimes_DoesNotThrow()
        {
            _connection.Dispose();

            Exception exception = Record.Exception(_connection.Dispose);

            Assert.Null(exception);
        }

        #endregion

        #region ActualDispose 测试

        [Fact]
        public void ActualDispose_DisposesInnerConnection()
        {
            _connection.ActualDispose();

            Assert.True(_connection.IsDisposed);
        }

        [Fact]
        public void ActualDispose_TriggersLifecycleEndedEvent()
        {
            bool eventRaised = false;
            _connection.LifecycleEnded += (sender, e) =>
            {
                eventRaised = true;
            };

            _connection.ActualDispose();

            Assert.True(eventRaised);
        }

        [Fact]
        public void ActualDispose_MultipleTimes_DoesNotThrow()
        {
            _connection.ActualDispose();

            Exception exception = Record.Exception(_connection.ActualDispose);

            Assert.Null(exception);
        }

        #endregion

        #region Recycled 事件测试

        [Fact]
        public void Recycled_WhenClosed_RaisesEventWithCorrectArgs()
        {
            _ = _mockInnerConnection.Setup(c => c.Open());
            _connection.Open();

            Guid connectionId = Guid.Empty;
            _connection.Recycled += (sender, e) =>
            {
                connectionId = e;
            };

            _connection.Close();

            Assert.Equal(_connection.ConnectionId, connectionId);
        }

        #endregion

        #region 挂起事务跟踪测试

        [Fact]
        public void PendingTransaction_PreventsRecycle_ConnectionDestroyed()
        {
            // 挂事务防护的行为契约：带未完成事务的连接归还时销毁而非入池（重借会让新借用者的命令跑进旧事务）；
            // BeginTransaction/BeginDbTransaction 链路涉及非虚方法，使用真实 SQLite 连接验证
            using var sqlite = new System.Data.SQLite.SQLiteConnection("Data Source=:memory:");
            sqlite.Open();
            using var connection = new PoolingDbConnection(sqlite);

            var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted);
            transaction.Dispose();// 先释放事务再归还（真实调用图顺序），事务释放不清除挂起跟踪
            connection.Close();

            Assert.True(connection.IsDisposed);
        }

        [Fact]
        public void ClearPendingTransaction_AllowsRecycle_OnlyForTrackedTransaction()
        {
            // 仅清除当前跟踪的事务才解除防护，乱序清除（非当前跟踪的事务）不生效

            using var sqlite = new System.Data.SQLite.SQLiteConnection("Data Source=:memory:");
            sqlite.Open();
            using var connection = new PoolingDbConnection(sqlite);
            var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted);
            connection.ClearPendingTransaction(new Mock<DbTransaction>().Object);
            transaction.Dispose();
            connection.Close();
            Assert.True(connection.IsDisposed);// 乱序清除未生效，防护仍拦截

            using var sqlite2 = new System.Data.SQLite.SQLiteConnection("Data Source=:memory:");
            sqlite2.Open();
            using var connection2 = new PoolingDbConnection(sqlite2);
            var transaction2 = connection2.BeginTransaction(IsolationLevel.ReadCommitted);
            connection2.ClearPendingTransaction(transaction2);
            transaction2.Dispose();
            connection2.Close();
            Assert.False(connection2.IsDisposed);// 已清除，正常走回收路径
        }

        #endregion

        #region LifecycleEnded 事件测试

        [Fact]
        public void LifecycleEnded_WhenActualDisposed_RaisesEvent()
        {
            bool eventRaised = false;
            Guid resourceId = Guid.Empty;

            _connection.LifecycleEnded += (sender, e) =>
            {
                eventRaised = true;
                resourceId = e;
            };

            _connection.ActualDispose();

            Assert.True(eventRaised);
            Assert.Equal(_connection.ConnectionId, resourceId);
        }

        #endregion

        #region IdleDuration 测试

        [Fact]
        public void IdleDuration_WhenCreated_IsNearZero()
        {
            Assert.True(_connection.IdleDuration < TimeSpan.FromSeconds(5));
        }

        [Fact]
        public void IdleDuration_AfterOpen_KeepsStockTimestamp()
        {
            // 空闲时长只在入库时刻（初始创建或归还入池）起算，打开/激活不刷新时钟；
            // 借出期间无消费者，此测试锁定"激活不重置"的语义，防止激活刷新被误加回
            _ = _mockInnerConnection.Setup(static c => c.Open());

            Thread.Sleep(50);
            _connection.Open();

            Assert.True(_connection.IdleDuration >= TimeSpan.FromMilliseconds(50));
        }

        #endregion
    }
}
