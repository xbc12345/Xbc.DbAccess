using Xbc.DbAccess.UnitTests.Infrastructure;
using Xunit;

namespace Xbc.DbAccess.UnitTests
{
    /// <summary>
    /// ExecuteDataSet 的能力契约测试：SQLite 单测栈经 Microsoft.Data.Sqlite，不提供 DbDataAdapter，
    /// DataSet 系入口统一抛 NotSupportedException（框架不做手工装载模仿 adapter.Fill 语义）。
    /// <para>adapter.Fill 的行为覆盖由 SqlServer 真库集成测试承担（System.Data.SqlClient 提供 DbDataAdapter）。</para>
    /// </summary>
    public class DbAccessExecuteDataSetTests : SqliteTestBase
    {
        [Fact]
        public async Task ExecuteDataSet_无DbDataAdapter_抛出NotSupportedException()
        {
            // Act & Assert
            var exception = await Assert.ThrowsAsync<NotSupportedException>(() =>
                DbAccess.ExecuteDataSetAsync("SELECT * FROM TestUsers"));

            Assert.Contains("DbDataAdapter", exception.Message);
        }

        [Fact]
        public async Task ExecuteDataSet_带参数_能力检查先于参数处理_抛出NotSupportedException()
        {
            var param = CreateParameter("@id", 1);

            // Act & Assert
            await Assert.ThrowsAsync<NotSupportedException>(() =>
                DbAccess.ExecuteDataSetAsync("SELECT * FROM TestUsers WHERE Id = @id", param));
        }

        [Fact]
        public async Task ExecuteDataSet_多语句SQL_无DbDataAdapter_抛出NotSupportedException()
        {
            // Act & Assert（多结果集场景依赖 adapter.Fill 语义，无适配器方言直接不支持）
            await Assert.ThrowsAsync<NotSupportedException>(() => DbAccess.ExecuteDataSetAsync(
                "SELECT * FROM TestUsers WHERE Id = 1; SELECT * FROM TestOrders WHERE UserId = 1;"));
        }

        [Fact]
        public async Task ExecuteDataSetAsync_无DbDataAdapter_抛出NotSupportedException()
        {
            // Act & Assert
            await Assert.ThrowsAsync<NotSupportedException>(() =>
                DbAccess.ExecuteDataSetAsync("SELECT * FROM TestUsers"));
        }

        [Fact]
        public async Task ExecuteDataSet_取消令牌_能力检查先于执行_抛出NotSupportedException()
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            // Act & Assert：能力检查位于连接借出与执行之前，已取消的令牌不影响异常形态
            await Assert.ThrowsAsync<NotSupportedException>(() =>
                DbAccess.ExecuteDataSetAsync("SELECT * FROM TestUsers", null, cts.Token));
        }

        [Fact]
        public async Task ExecuteDataSet_SQL为空_参数校验先于能力检查_抛出ArgumentNullException()
        {
            // Act & Assert
            await Assert.ThrowsAsync<ArgumentNullException>(() => DbAccess.ExecuteDataSetAsync(null!));
        }
    }
}
