using System.Data.Common;
using Xbc.DbAccess.Sqlite;
using Xunit;

namespace Xbc.DbAccess.UnitTests
{
    /// <summary>
    /// 可复用命令租约的参数重绑测试（SQLite 真库）：SQL 不变时值重绑热路径不得把值错绑进旧参数名，
    /// 参数名与既有命令不一致须触发全量重建，缺失变量的绑定结果交由驱动判定
    /// （System.Data.SQLite 对缺失变量绑 NULL 不抛异常；Microsoft.Data.Sqlite 执行期抛参数不足，与 SqlClient 同类）。
    /// </summary>
    [Collection("DbValueConvertStaticState")]
    public class ReusableCommandParameterRebindTests : IDisposable
    {
        private const string InsertSql = "INSERT INTO RebindProbe (a, b) VALUES (@a, @b)";

        private readonly IDbAccessFactory factory;
        private readonly IDbAccess dbAccess;
        private readonly string dbFilePath;
        private bool disposed;

        public ReusableCommandParameterRebindTests()
        {
            dbFilePath = Path.Combine(Path.GetTempPath(), $"XbcTest_{Guid.NewGuid()}.db");
            factory = new SqliteAccessFactory(new DbConnectionOptions
            {
                ConnectionString = $"Data Source={dbFilePath}",
                PoolOptions = { Enabled = false }
            });
            dbAccess = factory.Create();
        }

        [Fact]
        public async Task 租约重绑_同SQL同数量不同参数名_不得静默错绑()
        {
            await dbAccess.ExecuteNonQueryAsync("CREATE TABLE IF NOT EXISTS RebindProbe (a INTEGER, b INTEGER)");

            var lease = ((DbAccess)dbAccess).CreateReusableCommand();
            try
            {
                // 作用域内连接恒定，命令对象复用（重绑热路径的前提）
                using (await ((DbAccess)dbAccess).BeginConnectionScopeAsync())
                {
                    var first = CreateParameters("a", 1, "b", 2);
                    await ((DbAccess)dbAccess).ExecuteNonQueryAsync(lease, InsertSql, first);

                    // 同 SQL、同数量、不同参数名（模拟异构列集恰好同列数），值重绑若按下标拷贝会把 9/8 写进 @a/@b
                    var second = CreateParameters("x", 9, "y", 8);
                    try
                    {
                        await ((DbAccess)dbAccess).ExecuteNonQueryAsync(lease, InsertSql, second);
                    }
                    catch (InvalidOperationException)
                    {
                        // Microsoft.Data.Sqlite 对缺失变量执行期抛参数不足（SqlClient 同类行为）：插入未发生，
                        // 不变量平凡成立；System.Data.SQLite 则静默绑 NULL 走下方行数断言，两种驱动判定均可
                    }
                }

                // 参数名不一致触发全量重建后，SQL 变量 @a/@b 在集合中缺失，绑定结果由驱动判定
                // （绑定 NULL 不命中或执行期抛参数不足），核心不变量是错绑的 9/8 不得写入旧参数名对应的列
                var countMisbound = await dbAccess.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM RebindProbe WHERE a = 9");
                Assert.Equal(0L, countMisbound);
            }
            finally
            {
                lease.Dispose();
            }
        }

        [Fact]
        public async Task 租约重绑_同SQL同名不同值_值重绑正确写入()
        {
            await dbAccess.ExecuteNonQueryAsync("CREATE TABLE IF NOT EXISTS RebindProbe (a INTEGER, b INTEGER)");

            var lease = ((DbAccess)dbAccess).CreateReusableCommand();
            try
            {
                // 作用域内连接恒定，命令对象复用（值重绑热路径生效前提）
                using (await ((DbAccess)dbAccess).BeginConnectionScopeAsync())
                {
                    var first = CreateParameters("a", 1, "b", 2);
                    await ((DbAccess)dbAccess).ExecuteNonQueryAsync(lease, InsertSql, first);

                    // 同名不同值命中值重绑热路径（列集一致的批量写入场景）
                    var second = CreateParameters("a", 3, "b", 4);
                    await ((DbAccess)dbAccess).ExecuteNonQueryAsync(lease, InsertSql, second);
                }

                var countFirst = await dbAccess.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM RebindProbe WHERE a = 1 AND b = 2");
                var countSecond = await dbAccess.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM RebindProbe WHERE a = 3 AND b = 4");
                Assert.Equal(1L, countFirst);
                Assert.Equal(1L, countSecond);
            }
            finally
            {
                lease.Dispose();
            }
        }

        private DbParameter[] CreateParameters(string firstName, object firstValue, string secondName, object secondValue)
        {
            var builder = dbAccess.ProviderFactory.ParameterBuilder;
            return new[]
            {
                builder.CreateParameter(firstName, firstValue),
                builder.CreateParameter(secondName, secondValue)
            };
        }

        public void Dispose()
        {
            if (disposed)
                return;

            dbAccess?.Dispose();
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
