using System.Data.Common;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xbc.DbAccess.Diagnostics;
using Xbc.DbAccess.Sqlite;

namespace Xbc.DbAccess.UnitTests
{
    /// <summary>
    /// 工厂构造期配置校验与 DI 注册防呆的单元测试（真实 SQLite 提供程序，内存库不产生文件）。
    /// </summary>
    public class DbAccessFactoryConstructionTests
    {
        #region 连接字符串校验

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void 构造工厂_连接字符串未设置_立即抛出参数异常(string? connectionString)
        {
            var options = new DbConnectionOptions { ConnectionString = connectionString };

            Assert.ThrowsAny<ArgumentException>(() => new SqliteAccessFactory(options));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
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

        [Fact]
        public void 构造工厂_追踪选项为null_构造成功()
        {
            var options = new DbConnectionOptions { ConnectionString = "Data Source=:memory:" };
            options.ConnectionTrackingOptions = null;

            using var factory = new SqliteAccessFactory(options);

            Assert.NotNull(factory.ConnectionManager);
        }

        [Fact]
        public void 构造工厂_追踪选项为null且启用统计_构造成功不抛空引用()
        {
            var options = new DbConnectionOptions
            {
                ConnectionString = "Data Source=:memory:",
                EnableStatistics = true,
            };
            options.ConnectionTrackingOptions = null;

            using var factory = new SqliteAccessFactory(options);

            Assert.NotNull(factory.ConnectionManager);
        }

        #endregion

        #region 泄漏阈值校验

        [Fact]
        public void 构造工厂_可能泄漏阈值为负_抛出ArgumentOutOfRangeException()
        {
            var options = new DbConnectionOptions
            {
                ConnectionString = "Data Source=:memory:",
                EnableStatistics = true,
                ConnectionTrackingOptions = { Enabled = true },
                PossibleLeakHoldTimeThreshold = TimeSpan.FromMinutes(-5),
            };

            var ex = Assert.Throws<ArgumentOutOfRangeException>(() => new SqliteAccessFactory(options));
            Assert.Contains("PossibleLeakHoldTimeThreshold", ex.Message);
        }

        [Fact]
        public void 构造工厂_严重泄漏阈值为零_抛出ArgumentOutOfRangeException()
        {
            var options = new DbConnectionOptions
            {
                ConnectionString = "Data Source=:memory:",
                EnableStatistics = true,
                ConnectionTrackingOptions = { Enabled = true },
                CriticalLeakHoldTimeThreshold = TimeSpan.Zero,
            };

            Assert.Throws<ArgumentOutOfRangeException>(() => new SqliteAccessFactory(options));
        }

        [Fact]
        public void 构造工厂_严重阈值小于可能阈值_抛出ArgumentOutOfRangeException()
        {
            var options = new DbConnectionOptions
            {
                ConnectionString = "Data Source=:memory:",
                EnableStatistics = true,
                ConnectionTrackingOptions = { Enabled = true },
                PossibleLeakHoldTimeThreshold = TimeSpan.FromMinutes(10),
                CriticalLeakHoldTimeThreshold = TimeSpan.FromMinutes(5),
            };

            Assert.Throws<ArgumentOutOfRangeException>(() => new SqliteAccessFactory(options));
        }

        [Fact]
        public void 构造工厂_阈值非法但泄漏指标未启用_不阻断构造()
        {
            var options = new DbConnectionOptions
            {
                ConnectionString = "Data Source=:memory:",
                EnableStatistics = false,
                PossibleLeakHoldTimeThreshold = TimeSpan.FromMinutes(-5),
            };

            using var factory = new SqliteAccessFactory(options);

            Assert.NotNull(factory.ConnectionManager);
        }

        [Fact]
        public void 构造工厂_阈值合法且启用泄漏指标_注册生效()
        {
            var options = new DbConnectionOptions
            {
                ConnectionString = "Data Source=:memory:",
                EnableStatistics = true,
                ConnectionTrackingOptions = { Enabled = true },
            };

            using var factory = new SqliteAccessFactory(options);
            var leaks = DbAccessConnectionDiagnostics.GetLeakedConnections();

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
        public void GetFactory_未注册名称_异常信息附已注册名称列表()
        {
            // 名称区分大小写（Ordinal），多库场景名字拼写/大小写踩点时错误信息须能自纠
            var services = new ServiceCollection();
            services.AddDbAccess("OrderDb", SqliteAccessFactory.CreateSqliteFactory("Data Source=:memory:"));
            services.AddDbAccess("LogDb", SqliteAccessFactory.CreateSqliteFactory("Data Source=:memory:"));

            using var sp = services.BuildServiceProvider();
            var registry = sp.GetRequiredService<IDbAccessFactoryRegistry>();

            var exception = Assert.Throws<InvalidOperationException>(() => registry.GetFactory("Orderdb"));

            Assert.Contains("OrderDb", exception.Message);
            Assert.Contains("LogDb", exception.Message);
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
