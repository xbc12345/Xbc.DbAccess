using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Xbc.DbAccess.UnitTests.Extensions
{
    /// <summary>
    /// 命名注册便捷方法的单元测试：按名解析映射、未注册名抛出异常、重名注册在首次解析时抛出异常。
    /// </summary>
    public class DbAccessServiceCollectionTests
    {
        private sealed class StubFactory : IDbAccessFactory
        {
            public int CreateCount;

            public DbAccessProviderFactory ProviderFactory => throw new NotImplementedException();

            public IDbConnectionManager ConnectionManager => throw new NotImplementedException();

            public Task<DbServerInfo> GetServerInfoAsync() => throw new NotImplementedException();

            public IDbAccess Create()
            {
                CreateCount++;
                return null;
            }

            public void Dispose()
            {
            }
        }

        [Fact]
        public void GetDbAccess_ResolvesFactoryByName()
        {
            var services = new ServiceCollection();
            var first = new StubFactory();
            var second = new StubFactory();
            services.AddDbAccess("first", first);
            services.AddDbAccess("second", second);

            using (var provider = services.BuildServiceProvider())
            {
                provider.GetDbAccess("first");
                Assert.Equal(1, first.CreateCount);
                Assert.Equal(0, second.CreateCount);

                provider.GetDbAccess("second");
                Assert.Equal(1, second.CreateCount);
            }
        }

        [Fact]
        public void GetDbAccess_UnknownName_Throws()
        {
            var services = new ServiceCollection();
            services.AddDbAccess("known", new StubFactory());

            using (var provider = services.BuildServiceProvider())
            {
                Assert.Throws<InvalidOperationException>(() => provider.GetDbAccess("missing"));
            }
        }

        [Fact]
        public void AddDbAccess_DuplicateName_ThrowsOnRegistryResolution()
        {
            var services = new ServiceCollection();
            services.AddDbAccess("dup", new StubFactory());
            services.AddDbAccess("dup", new StubFactory());

            using (var provider = services.BuildServiceProvider())
            {
                // 重名在注册表首次解析收集登记项时抛出
                Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IDbAccessFactoryRegistry>());
            }
        }

        [Fact]
        public void GetDbAccess_NullOrWhitespaceName_Throws()
        {
            var services = new ServiceCollection();
            services.AddDbAccess("known", new StubFactory());

            using (var provider = services.BuildServiceProvider())
            {
                Assert.Throws<ArgumentNullException>(() => provider.GetDbAccess(null));
                Assert.Throws<ArgumentException>(() => provider.GetDbAccess(" "));
            }
        }
    }
}
