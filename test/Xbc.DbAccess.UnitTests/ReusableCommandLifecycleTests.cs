using System.Data.Common;
using Xbc.DbAccess.Sqlite;
using Xunit;

namespace Xbc.DbAccess.UnitTests
{
    /// <summary>
    /// 可复用命令租约生命周期的单元测试：无执行上下文释放、跨上下文释放时的连接释放职责判定（SQLite 内存外临时库）。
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
        public async Task Dispose_无执行上下文_归还连接不抛异常()
        {
            // 独立借出连接并交给租约（模拟首次执行时无作用域/事务的解析结果），
            // 全程未调用任何公共执行入口，dbAccess 的 AsyncLocal 上下文为 null
            var connection = await factory.ConnectionManager.GetOrCreateAsync();
            var lease = dbAccess.CreateReusableCommand();
            // 与执行核心一致，首次执行时记录连接释放职责（独立借出，无作用域/事务上下文）
            lease.Configure(connection, "SELECT 1", null, null, manageConnection: true);

            lease.Dispose();

            Assert.Equal(0, factory.ConnectionManager.GetStatistics().ActiveConnections);
        }

        [Fact]
        public async Task Dispose_作用域内释放独立获取的连接_连接不滞留()
        {
            // 先在无上下文时独立借出连接并交给租约，再开启作用域后释放：
            // 归属应按首次执行时刻判定为独立获取，由租约归还，不被误判为作用域所有
            var connection = await factory.ConnectionManager.GetOrCreateAsync();
            var lease = dbAccess.CreateReusableCommand();
            // 与执行核心一致，首次执行时记录连接释放职责（独立借出，无作用域/事务上下文）
            lease.Configure(connection, "SELECT 1", null, null, manageConnection: true);

            using (await dbAccess.BeginConnectionScopeAsync())
            {
                lease.Dispose();

                // 仅剩作用域自己的连接在借出状态，租约连接滞留则为 2
                Assert.Equal(1, factory.ConnectionManager.GetStatistics().ActiveConnections);
            }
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
