using System.Data;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Xbc.DbAccess.Sqlite;
using Xunit;

namespace Xbc.DbAccess.UnitTests
{
    /// <summary>
    /// <see cref="DbAccessFactoryExtensions.CreateNativeConnection(IDbAccessFactory)"/> 的单元测试
    /// （使用 SQLite 方言装配的提供程序，连接串指向内存数据库且不打开，不产生任何文件与连接）。
    /// </summary>
    public class DbAccessFactoryExtensionsTests
    {
        [Fact]
        public void CreateNativeConnection_返回原生连接_连接字符串同源且未打开()
        {
            // Arrange
            using var factory = SqliteAccessFactory.CreateSqliteFactory("Data Source=:memory:");

            // Act
            using DbConnection connection = factory.CreateNativeConnection();

            // Assert（net8.0 目标的 SQLite 方言经 Microsoft.Data.Sqlite 提供连接）
            Assert.IsType<SqliteConnection>(connection);
            // 连接串同源以方言归一化后的配置为准（SqliteAccessFactory 对 MDS 分支关闭内置连接池，追加 Pooling=False）
            Assert.StartsWith("Data Source=:memory:", connection.ConnectionString);
            Assert.Contains("Pooling=False", connection.ConnectionString);
            Assert.Equal(ConnectionState.Closed, connection.State);
        }

        [Fact]
        public void CreateNativeConnection_工厂为null_抛出ArgumentNullException()
        {
            Assert.Throws<ArgumentNullException>(() => DbAccessFactoryExtensions.CreateNativeConnection(null));
        }
    }
}
