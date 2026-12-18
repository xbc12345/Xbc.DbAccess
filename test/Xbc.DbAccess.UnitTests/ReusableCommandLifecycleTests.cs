using System.Data.Common;
using Xbc.DbAccess.Sqlite;
using Xunit;

namespace Xbc.DbAccess.UnitTests
{
    /// <summary>
    /// 可复用命令租约生命周期的单元测试：连接与事务跟随上下文的行为（上下文连接变化时重建命令、
    /// 连接借还由执行核心承担，SQLite 内存外临时库）。
    /// </summary>
    public class ReusableCommandLifecycleTests : IDisposable
    {
        private readonly SqliteAccessFactory factory;
        private readonly DbAccess dbAccess;
        private readonly string dbFilePath;
        private bool disposed;

        public ReusableCommandLifecycleTests()
        {
            dbFilePath = Path.Combine(Path.GetTempPath(), $"XbcTest_{Guid.NewGuid()}.db");
            factory = new SqliteAccessFactory(new DbConnectionOptions
            {
                ConnectionString = $"Data Source={dbFilePath}",
                EnableStatistics = true,
                PoolOptions = { Enabled = false }
            });
            dbAccess = (DbAccess)factory.Create();
        }

        [Fact]
        public async Task ExecuteCore_事务内租约复用_连接恒定命令复用()
        {
            // 事务内连接恒定：租约复用同一命令对象（不因执行次数增长连接与命令）
            var lease = dbAccess.CreateReusableCommand();
            using (var transaction = await dbAccess.BeginTransactionAsync())
            {
                await dbAccess.ExecuteNonQueryAsync(lease, "CREATE TABLE IF NOT EXISTS t_lease_tx (id INTEGER)");

                var commandAfterFirst = lease.CommandForTest;
                await dbAccess.ExecuteNonQueryAsync(lease, "INSERT INTO t_lease_tx (id) VALUES (1)");

                Assert.Equal(0, factory.ConnectionManager.GetStatistics().ActiveConnections - 1);// 仅事务连接借出
                Assert.Same(commandAfterFirst, lease.CommandForTest);// 命令对象复用
            }

            Assert.Equal(0, factory.ConnectionManager.GetStatistics().ActiveConnections);
        }

        [Fact]
        public async Task ExecuteCore_跨上下文复用租约_跟随新上下文重建命令正确执行()
        {
            // 事务内首次执行（命令绑定事务连接）→ 事务结束后无上下文执行：连接变化，租约重建命令并正确执行，
            // 不因旧命令绑定已归还连接而抛驱动错误
            var lease = dbAccess.CreateReusableCommand();
            using (var transaction = await dbAccess.BeginTransactionAsync())
            {
                await dbAccess.ExecuteNonQueryAsync(lease, "CREATE TABLE IF NOT EXISTS t_lease_ctx (id INTEGER)");
                transaction.Commit();// 提交建表，事务外复用租约执行才可见
            }

            await dbAccess.ExecuteNonQueryAsync(lease, "INSERT INTO t_lease_ctx (id) VALUES (1)");
            var count = (long)(await dbAccess.ExecuteScalarAsync(lease, "SELECT COUNT(*) FROM t_lease_ctx"))!;
            Assert.Equal(1L, count);
        }

        [Fact]
        public async Task ExecuteCore_作用域内租约复用_跑在作用域连接上()
        {
            // 无上下文首次执行（独立连接借还）→ 开作用域后复用租约：租约换到作用域连接上重建命令执行，
            // 作用域内借出连接数仍为 1（仅作用域连接，租约不额外借出）
            var lease = dbAccess.CreateReusableCommand();
            await dbAccess.ExecuteNonQueryAsync(lease, "SELECT 1");

            using (await dbAccess.BeginConnectionScopeAsync())
            {
                await dbAccess.ExecuteNonQueryAsync(lease, "SELECT 2");
                Assert.Equal(1, factory.ConnectionManager.GetStatistics().ActiveConnections);
            }

            Assert.Equal(0, factory.ConnectionManager.GetStatistics().ActiveConnections);
        }

        [Fact]
        public async Task Dispose_释放租约_连接归还由执行核心承担不受影响()
        {
            // 租约不再持有连接：无上下文执行时连接由执行核心借还，租约释放只清理命令
            var lease = dbAccess.CreateReusableCommand();
            await dbAccess.ExecuteNonQueryAsync(lease, "SELECT 1");
            Assert.Equal(0, factory.ConnectionManager.GetStatistics().ActiveConnections);// 连接已随执行归还

            lease.Dispose();
            Assert.Null(lease.CommandForTest);
        }

        [Fact]
        public async Task Execute_释放后复用租约_抛出ObjectDisposedException()
        {
            var lease = dbAccess.CreateReusableCommand();

            lease.Dispose();
            lease.Dispose();// 重复释放无操作

            Assert.True(lease.IsDisposed);
            await Assert.ThrowsAsync<ObjectDisposedException>(() => dbAccess.ExecuteNonQueryAsync(lease, "SELECT 1"));
            await Assert.ThrowsAsync<ObjectDisposedException>(() => dbAccess.ExecuteScalarAsync(lease, "SELECT 1"));
        }

        public void Dispose()
        {
            if (disposed)
                return;

            dbAccess.Dispose();
            (factory as IDisposable)?.Dispose();
            disposed = true;

            try
            {
                if (File.Exists(dbFilePath))
                    File.Delete(dbFilePath);
            }
            catch
            {
                // 忽略删除失败
            }
        }
    }
}
