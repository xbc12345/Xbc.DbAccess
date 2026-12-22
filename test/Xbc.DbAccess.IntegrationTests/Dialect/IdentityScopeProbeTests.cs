using System.Data;
using System.Data.Common;
using Xbc.DbAccess.IntegrationTests.Infrastructure;
using Xbc.DbAccess.SqlServer;
using Xunit;

namespace Xbc.DbAccess.IntegrationTests
{
    /// <summary>
    /// 框架管道下的自增取回作用域回归（SQL Server）：EntitySet 的 SELECT IDENTITY 备用路径
    /// 以两条独立命令执行 INSERT 与取回，INSERT 恒为参数化（经 sp_executesql 子作用域）；
    /// 取回 SQL 为会话级 @@IDENTITY（跨命令可取），若误用作用域级 SCOPE_IDENTITY 则跨命令必返 NULL（loud 失败）。
    /// <para>背景见 SqlServerInsertIdentityDialect 备用路径说明与第四轮评审 P2；
    /// 驱动层提交路径与作用域矩阵见 RawIdentityProbeTests。</para>
    /// </summary>
    public class IdentityScopeProbeTests
    {
        private const string TableName = "ItIdentityScopeProbe";

        /// <summary>
        /// 创建独立的纯 SQL 探针实例（不经 RealDbTestBase：探针为纯 SQL 场景，无需实体与 DDL 生成器）。
        /// </summary>
        private static IDbAccess CreateDbAccess()
        {
            var factory = new SqlServerAccessFactory(new DbConnectionOptions
            {
                ConnectionString = RealDbProbe.MsSqlConnectionString,
                PoolOptions = { Enabled = false }
            });
            return factory.Create();
        }

        private static async Task CreateTableAsync(IDbAccess db)
        {
            await db.ExecuteNonQueryAsync($"IF OBJECT_ID(N'[dbo].[{TableName}]', N'U') IS NOT NULL DROP TABLE [dbo].[{TableName}];");
            await db.ExecuteNonQueryAsync($"CREATE TABLE [dbo].[{TableName}] ([Id] INT IDENTITY(1,1) NOT NULL PRIMARY KEY, [Name] NVARCHAR(50) NULL);");
        }

        private static async Task DropTableAsync(IDbAccess db)
        {
            try
            {
                await db.ExecuteNonQueryAsync($"IF OBJECT_ID(N'[dbo].[{TableName}]', N'U') IS NOT NULL DROP TABLE [dbo].[{TableName}];");
            }
            catch
            {
                // 清理失败不影响测试结果（残留表会在下次运行时被 DROP IF EXISTS 清除）
            }
        }

        /// <summary>
        /// 构建带参数的 INSERT（与 EntitySet 写入路径形态一致，列值均走参数，命令经 sp_executesql 提交）。
        /// </summary>
        private static DbParameter[] CreateInsertParameters(string name)
        {
            return new[] { new Microsoft.Data.SqlClient.SqlParameter("@Name", name) };
        }

        [SkippableFact]
        public async Task 同事务跨两条独立命令_参数化插入_ScopeIdentity返回Null()
        {
            Skip.If(!RealDbProbe.SqlServerAvailable, "本地无可用 SQL Server，跳过；可用环境变量 XBC_IT_MSSQL 指定连接串。");

            using var db = CreateDbAccess();
            await CreateTableAsync(db);
            try
            {
                object id;
                await using (var tran = await db.BeginTransactionAsync())
                {
                    await db.ExecuteNonQueryAsync($"INSERT INTO [{TableName}] ([Name]) VALUES (@Name);", CreateInsertParameters("A"));

                    // 取回命令与 INSERT 为两条独立命令，INSERT 经 sp_executesql 子作用域执行，事务不改变作用域归属
                    id = await db.ExecuteScalarAsync("SELECT CAST(SCOPE_IDENTITY() AS INT);");
                    tran.Commit();
                }

                Assert.True(id == null || id is DBNull, $"预期 NULL（sp_executesql 子作用域隔离，备用路径在此形态下不可用），实际返回 {id}");
            }
            finally
            {
                await DropTableAsync(db);
            }
        }

        [SkippableFact]
        public async Task 同一命令文本两条语句_ScopeIdentity可取到()
        {
            Skip.If(!RealDbProbe.SqlServerAvailable, "本地无可用 SQL Server，跳过；可用环境变量 XBC_IT_MSSQL 指定连接串。");

            using var db = CreateDbAccess();
            await CreateTableAsync(db);
            try
            {
                var id = await db.ExecuteScalarAsync($"INSERT INTO [{TableName}] ([Name]) VALUES (N'B'); SELECT CAST(SCOPE_IDENTITY() AS INT);");

                Assert.False(id == null || id is DBNull, $"同批次取回应返回自增 ID，实际返回 {id}");
            }
            finally
            {
                await DropTableAsync(db);
            }
        }

        [SkippableFact]
        public async Task 同事务跨两条独立命令_Identity可取到_会话级对照()
        {
            Skip.If(!RealDbProbe.SqlServerAvailable, "本地无可用 SQL Server，跳过；可用环境变量 XBC_IT_MSSQL 指定连接串。");

            using var db = CreateDbAccess();
            await CreateTableAsync(db);
            try
            {
                object id;
                await using (var tran = await db.BeginTransactionAsync())
                {
                    await db.ExecuteNonQueryAsync($"INSERT INTO [{TableName}] ([Name]) VALUES (@Name);", CreateInsertParameters("C"));

                    // @@IDENTITY 为会话级：sp_executesql 子作用域内的插入也可取到（备用路径的取回函数；已知取舍：会被触发器等旁路插入污染）
                    id = await db.ExecuteScalarAsync("SELECT CAST(@@IDENTITY AS INT);");
                    tran.Commit();
                }

                Assert.False(id == null || id is DBNull, $"会话级 @@IDENTITY 跨命令可取到，实际返回 {id}");
            }
            finally
            {
                await DropTableAsync(db);
            }
        }
    }
}
