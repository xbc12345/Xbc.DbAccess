using System.Data;
using System.Reflection;
using Xbc.DbAccess.Sqlite;
using Xbc.DbAccess.UnitTests.Infrastructure;
using Xunit;

namespace Xbc.DbAccess.UnitTests
{
    /// <summary>
    /// DbAccess 的单元测试（使用 SQLite 内存数据库）。
    /// </summary>
    public class DbAccessBaseTests : SqliteTestBase
    {
        #region 构造函数测试

        [Fact]
        public void Constructor_有效参数_创建成功()
        {
            // Assert
            Assert.NotNull(DbAccess);
            Assert.NotNull(DbAccess.ProviderFactory);
        }

        #endregion

        #region ProviderFactory 测试

        [Fact]
        public void ProviderFactory_获取提供程序工厂_返回有效工厂()
        {
            // Act
            var factory = DbAccess.ProviderFactory;

            // Assert
            Assert.NotNull(factory);
            Assert.IsType<SqliteAccessProviderFactory>(factory);
        }

        #endregion

        #region 连接作用域测试

        [Fact]
        public async Task BeginConnectionScope_正常调用_返回连接作用域()
        {
            // Act
            using var scope = await DbAccess.BeginConnectionScopeAsync();

            // Assert
            Assert.NotNull(scope);
        }

        [Fact]
        public async Task BeginConnectionScope_已释放_抛出ObjectDisposedException()
        {
            // Arrange
            DbAccess.Dispose();

            // Act & Assert
            await Assert.ThrowsAsync<ObjectDisposedException>(() => DbAccess.BeginConnectionScopeAsync());
        }

        [Fact]
        public async Task BeginConnectionScopeAsync_正常调用_返回连接作用域()
        {
            // Act
            using var scope = await DbAccess.BeginConnectionScopeAsync();

            // Assert
            Assert.NotNull(scope);
        }

        [Fact]
        public async Task BeginConnectionScopeAsync_已释放_抛出ObjectDisposedException()
        {
            // Arrange
            DbAccess.Dispose();

            // Act & Assert
            await Assert.ThrowsAsync<ObjectDisposedException>(() => DbAccess.BeginConnectionScopeAsync());
        }

        [Fact]
        public async Task BeginConnectionScope_嵌套调用_返回嵌套作用域()
        {
            // Arrange
            using var outerScope = await DbAccess.BeginConnectionScopeAsync();

            // Act - 当前实现支持嵌套作用域
            using var innerScope = await DbAccess.BeginConnectionScopeAsync();

            // Assert
            Assert.NotNull(innerScope);
        }

        #endregion

        #region 事务测试

        [Fact]
        public async Task BeginTransaction_正常调用_返回事务()
        {
            // Act
            using var transaction = await DbAccess.BeginTransactionAsync();

            // Assert
            Assert.NotNull(transaction);
        }

        [Fact]
        public async Task BeginTransaction_指定隔离级别_使用指定隔离级别()
        {
            // Act
            using var transaction = await DbAccess.BeginTransactionAsync(IsolationLevel.ReadCommitted);

            // Assert
            Assert.NotNull(transaction);
            Assert.IsAssignableFrom<IDbTransaction>(transaction);
        }

        [Fact]
        public async Task BeginTransaction_已释放_抛出ObjectDisposedException()
        {
            // Arrange
            DbAccess.Dispose();

            // Act & Assert
            await Assert.ThrowsAsync<ObjectDisposedException>(() => DbAccess.BeginTransactionAsync());
        }

        #endregion

        #region Dispose 测试

        [Fact]
        public void Dispose_正常调用_不抛异常()
        {
            // Act & Assert
            var exception = Record.Exception(() => DbAccess.Dispose());
            Assert.Null(exception);
        }

        [Fact]
        public void Dispose_重复调用_不抛异常()
        {
            // Arrange
            DbAccess.Dispose();

            // Act & Assert
            var exception = Record.Exception(() => DbAccess.Dispose());
            Assert.Null(exception);
        }

        [Fact]
        public async Task Dispose_释放后操作_抛出ObjectDisposedException()
        {
            // Arrange
            DbAccess.Dispose();

            // Act & Assert
            await Assert.ThrowsAsync<ObjectDisposedException>(() => DbAccess.ExecuteNonQueryAsync("SELECT 1"));
        }

        [Fact]
        public async Task Dispose_排空后新流创建上下文_抛出ObjectDisposedException()
        {
            // Arrange：独立实例，基类共享实例已在初始化时创建过上下文，不适合模拟新流首执行
            var db = (DbAccess)Factory.Create();

            // 流 1 创建上下文：AsyncLocal 记录在该流的 ExecutionContext 上，随流结束失去强引用
            await Task.Run(() => db.EnsureDbAccessContextForTest());

            // 主流排空：流 1 的上下文被统一释放
            db.Dispose();

            // Act：模拟排空完成后才有新异步流首次执行——
            // 与真实竞态（入口守卫通过后、上下文入袋前排空才结束）等价的状态：
            // IsDisposed 已置位且本流的 AsyncLocal 值为 null，上下文会新建并入袋
            var exception = await Record.ExceptionAsync(() => Task.Run(() => db.EnsureDbAccessContextForTest()));

            // Assert：入袋后的释放状态复查必须拦截逃逸上下文，实例释放后不允许静默执行
            Assert.IsType<ObjectDisposedException>(exception);
        }

        [Fact]
        public async Task Dispose_死引用惰性清扫_登记表不随异步流累积()
        {
            // Arrange：独立实例，模拟长生命周期实例上每个异步流一次执行的登记节奏。
            // 规模自适应触发（登记使规模达到上次清扫后基线两倍时清扫）：起步基线 64，127 次登记不触发（低于阈值 128），
            // 死引用滞留；第 128 次登记越过阈值触发清扫，已回收的死引用被移除
            var db = (DbAccess)Factory.Create();

            for (int i = 0; i < 127; i++)
                await Task.Run(() => db.EnsureDbAccessContextForTest());

            // 强制回收已结束流的上下文，使其登记项成为死引用
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            // Act：第 128 次登记触发惰性清扫，死引用被移除，仅当前流的存活上下文保留
            await Task.Run(() => db.EnsureDbAccessContextForTest());

            var registry = (System.Collections.IDictionary)typeof(DbAccess)
                .GetField("allContexts", BindingFlags.NonPublic | BindingFlags.Instance)
                .GetValue(db);

            // Assert：登记表收敛，不随请求量无限增长
            Assert.Single(registry);

            db.Dispose();
        }

        #endregion

        #region 连接选项测试

        [Fact]
        public void ConnectionOptions_获取连接选项_返回有效选项()
        {
            // Act
            var options = ConnectionOptions;

            // Assert
            Assert.NotNull(options);
            // 使用临时文件数据库而不是内存数据库
            Assert.Contains("Data Source=", options.ConnectionString);
        }

        #endregion
    }
}
