using System.Data.Common;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xbc.DbAccess.Diagnostics;
using Xbc.DbAccess.Sqlite;

namespace Xbc.DbAccess.UnitTests
{
    /// <summary>
    /// 工厂创建时配置校验与 DI 注册防呆的单元测试（真实 SQLite 提供程序，内存库不产生文件）。
    /// </summary>
    public class DbAccessFactoryConstructionTests
    {
        #region 连接字符串校验

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void 构造工厂_连接字符串未设置_立即抛出参数异常(string? connectionString)
        {
            var options = new DbConnectionOptions { ConnectionString = connectionString };

            Assert.ThrowsAny<ArgumentException>(() => new SqliteAccessFactory(options));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void 经连接字符串重载创建工厂_连接字符串空白_立即抛出参数异常(string? connectionString)
        {
            Assert.ThrowsAny<ArgumentException>(() => SqliteAccessFactory.CreateSqliteFactory(connectionString));
        }

        #endregion

        #region 选项为 null 的容错

        [Fact]
        public void 构造工厂_池选项为null_按未配置池处理走默认管理器()
        {
            var options = new DbConnectionOptions { ConnectionString = "Data Source=:memory:" };
            options.PoolOptions = null;

            using var factory = new SqliteAccessFactory(options);

            Assert.IsType<DefaultDbConnectionManager>(factory.ConnectionManager);
        }

        #endregion

        #region 泄漏阈值校验（DI 诊断选项，首次解析时应用并校验）

        [Fact]
        public void AddDbAccessDiagnostics_可能泄漏阈值为负_首次解析抛出ArgumentOutOfRangeException()
        {
            var services = new ServiceCollection()
                .AddDbAccess(SqliteAccessFactory.CreateSqliteFactory("Data Source=:memory:"))
                .AddDbAccessDiagnostics(o => o.PossibleLeakHoldTimeThreshold = TimeSpan.FromMinutes(-5));
            using var provider = services.BuildServiceProvider();

            var ex = Assert.Throws<ArgumentOutOfRangeException>(() => provider.GetRequiredService<IDbAccessFactory>());
            Assert.Contains("PossibleLeakHoldTimeThreshold", ex.Message);
        }

        [Fact]
        public void AddDbAccessDiagnostics_慢查询阈值为零_首次解析抛出ArgumentOutOfRangeException()
        {
            var services = new ServiceCollection()
                .AddDbAccess(SqliteAccessFactory.CreateSqliteFactory("Data Source=:memory:"))
                .AddDbAccessDiagnostics(o => o.SlowQueryThreshold = TimeSpan.Zero);
            using var provider = services.BuildServiceProvider();

            Assert.Throws<ArgumentOutOfRangeException>(() => provider.GetRequiredService<IDbAccessFactory>());
        }

        [Fact]
        public void AddDbAccessDiagnostics_严重泄漏阈值为零_首次解析抛出ArgumentOutOfRangeException()
        {
            var services = new ServiceCollection()
                .AddDbAccess(SqliteAccessFactory.CreateSqliteFactory("Data Source=:memory:"))
                .AddDbAccessDiagnostics(o => o.CriticalLeakHoldTimeThreshold = TimeSpan.Zero);
            using var provider = services.BuildServiceProvider();

            Assert.Throws<ArgumentOutOfRangeException>(() => provider.GetRequiredService<IDbAccessFactory>());
        }

        [Fact]
        public void AddDbAccessDiagnostics_严重阈值小于可能阈值_首次解析抛出ArgumentOutOfRangeException()
        {
            var services = new ServiceCollection()
                .AddDbAccess(SqliteAccessFactory.CreateSqliteFactory("Data Source=:memory:"))
                .AddDbAccessDiagnostics(o =>
                {
                    o.PossibleLeakHoldTimeThreshold = TimeSpan.FromMinutes(10);
                    o.CriticalLeakHoldTimeThreshold = TimeSpan.FromMinutes(5);
                });
            using var provider = services.BuildServiceProvider();

            Assert.Throws<ArgumentOutOfRangeException>(() => provider.GetRequiredService<IDbAccessFactory>());
        }

        [Fact]
        public void AddDbAccess_未注册诊断选项_构造成功按默认阈值运行()
        {
            using var factory = SqliteAccessFactory.CreateSqliteFactory("Data Source=:memory:");

            Assert.NotNull(factory.ConnectionManager);
            Assert.Empty(DbAccessDiagnostics.GetLeakedConnections());
        }

        [Fact]
        public void 构造工厂_启用追踪_注册生效泄漏快照可用()
        {
            var options = new DbConnectionOptions
            {
                ConnectionString = "Data Source=:memory:",
                EnableStatistics = true,
                EnableConnectionTracking = true,
            };

            using var factory = new SqliteAccessFactory(options);
            var leaks = DbAccessDiagnostics.GetLeakedConnections();

            Assert.Empty(leaks);
        }

        #endregion

        #region DI 注册防呆

        [Fact]
        public void AddDbAccess_重复注册默认工厂_抛出InvalidOperationException()
        {
            var services = new ServiceCollection();
            services.AddDbAccess(SqliteAccessFactory.CreateSqliteFactory("Data Source=:memory:"));
            var second = SqliteAccessFactory.CreateSqliteFactory("Data Source=:memory:");

            Assert.Throws<InvalidOperationException>(() => services.AddDbAccess(second));
        }

        [Fact]
        public void AddDbAccess_命名注册与默认注册并存_互不冲突()
        {
            var services = new ServiceCollection();
            services.AddDbAccess(SqliteAccessFactory.CreateSqliteFactory("Data Source=:memory:"));
            services.AddDbAccess("order", SqliteAccessFactory.CreateSqliteFactory("Data Source=:memory:"));

            using var sp = services.BuildServiceProvider();
            var defaultFactory = sp.GetRequiredService<IDbAccessFactory>();
            var namedFactory = sp.GetRequiredService<IDbAccessFactoryRegistry>().GetFactory("order");

            Assert.NotSame(defaultFactory, namedFactory);
        }

        [Fact]
        public void AddDbAccess_命名注册同名工厂_首次解析时抛出InvalidOperationException()
        {
            var services = new ServiceCollection();
            services.AddDbAccess("order", SqliteAccessFactory.CreateSqliteFactory("Data Source=:memory:"));
            services.AddDbAccess("order", SqliteAccessFactory.CreateSqliteFactory("Data Source=:memory:"));

            using var sp = services.BuildServiceProvider();

            Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<IDbAccessFactoryRegistry>());
        }

        [Fact]
        public void GetFactory_未注册名称_抛出InvalidOperationException()
        {
            var services = new ServiceCollection();
            services.AddDbAccess("OrderDb", SqliteAccessFactory.CreateSqliteFactory("Data Source=:memory:"));

            using var sp = services.BuildServiceProvider();
            var registry = sp.GetRequiredService<IDbAccessFactoryRegistry>();

            var exception = Assert.Throws<InvalidOperationException>(() => registry.GetFactory("Orderdb"));

            Assert.Contains("Orderdb", exception.Message);
        }

        #endregion

        #region 容器释放传导

        [Fact]
        public void AddDbAccess_容器释放_默认工厂随容器释放()
        {
            var services = new ServiceCollection();
            var factory = SqliteAccessFactory.CreateSqliteFactory("Data Source=:memory:");
            services.AddDbAccess(factory);

            var sp = services.BuildServiceProvider();
            sp.GetRequiredService<IDbAccessFactory>();
            sp.Dispose();

            Assert.True(((DbAccessFactoryBase)factory).IsDisposed);
        }

        [Fact]
        public void AddDbAccess_容器释放_命名工厂随容器释放()
        {
            var services = new ServiceCollection();
            var namedFactory = SqliteAccessFactory.CreateSqliteFactory("Data Source=:memory:");
            services.AddDbAccess("order", namedFactory);

            var sp = services.BuildServiceProvider();
            sp.GetRequiredService<IDbAccessFactoryRegistry>().GetFactory("order");
            sp.Dispose();

            Assert.True(((DbAccessFactoryBase)namedFactory).IsDisposed);
        }

        #endregion
    }
}
