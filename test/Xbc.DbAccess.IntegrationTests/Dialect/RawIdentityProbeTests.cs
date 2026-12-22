using Xbc.DbAccess.IntegrationTests.Infrastructure;
using Xunit;

namespace Xbc.DbAccess.IntegrationTests
{
    /// <summary>
    /// 原生 SqlClient 提交路径与 SCOPE_IDENTITY 作用域回归（绕开框架管道）：
    /// 无参数命令经顶层 SQL 批提交，作用域跨命令保留；参数化命令经 sp_executesql 子作用域提交，每次调用独立，
    /// SCOPE_IDENTITY 仅见当前作用域，任一方向跨命令均取不到；事务与该行为无关。
    /// <para>EntitySet 的 SELECT IDENTITY 备用路径 INSERT 恒为参数化（列值均走参数），取回 SQL 故用会话级 @@IDENTITY（跨命令可取）；
    /// 作用域矩阵（SCOPE_IDENTITY 必返 NULL、@@IDENTITY 可取）由本组与 IdentityScopeProbeTests 钉死。</para>
    /// </summary>
    public class RawIdentityProbeTests
    {
        private const string TableName = "ItRawIdentityProbe";

        private static async Task<Microsoft.Data.SqlClient.SqlConnection> OpenAsync()
        {
            var connection = new Microsoft.Data.SqlClient.SqlConnection(RealDbProbe.MsSqlConnectionString);
            await connection.OpenAsync();
            return connection;
        }

        private static async Task CreateTableAsync(Microsoft.Data.SqlClient.SqlConnection connection)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"IF OBJECT_ID(N'[dbo].[{TableName}]', N'U') IS NOT NULL DROP TABLE [dbo].[{TableName}]; " +
                $"CREATE TABLE [dbo].[{TableName}] ([Id] INT IDENTITY(1,1) NOT NULL PRIMARY KEY, [Name] NVARCHAR(50) NULL);";
            await cmd.ExecuteNonQueryAsync();
        }

        private static async Task DropTableAsync(Microsoft.Data.SqlClient.SqlConnection connection)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"IF OBJECT_ID(N'[dbo].[{TableName}]', N'U') IS NOT NULL DROP TABLE [dbo].[{TableName}];";
            await cmd.ExecuteNonQueryAsync();
        }

        private static void AddNameParameter(Microsoft.Data.SqlClient.SqlCommand command, string value)
        {
            var p = command.CreateParameter();
            p.ParameterName = "@Name";
            p.Value = value;
            command.Parameters.Add(p);
        }

        [SkippableFact]
        public async Task 顶层批_两条独立命令_ScopeIdentity跨命令可取到()
        {
            Skip.If(!RealDbProbe.SqlServerAvailable, "本地无可用 SQL Server，跳过；可用环境变量 XBC_IT_MSSQL 指定连接串。");

            using var connection = await OpenAsync();
            await CreateTableAsync(connection);
            try
            {
                using (var insert = connection.CreateCommand())
                {
                    insert.CommandText = $"INSERT INTO [{TableName}] ([Name]) VALUES (N'A');";
                    await insert.ExecuteNonQueryAsync();
                }

                using var select = connection.CreateCommand();
                select.CommandText = "SELECT CAST(SCOPE_IDENTITY() AS INT);";
                var id = await select.ExecuteScalarAsync();

                Assert.False(id == null || id is DBNull, $"顶层批 INSERT 与 SELECT 跨命令同作用域，应取到自增 ID，实际返回 {id}");
            }
            finally
            {
                await DropTableAsync(connection);
            }
        }

        [SkippableFact]
        public async Task 顶层批_事务内跨命令_ScopeIdentity同样可取到_事务无关()
        {
            Skip.If(!RealDbProbe.SqlServerAvailable, "本地无可用 SQL Server，跳过；可用环境变量 XBC_IT_MSSQL 指定连接串。");

            using var connection = await OpenAsync();
            await CreateTableAsync(connection);
            try
            {
                var tran = (Microsoft.Data.SqlClient.SqlTransaction)await connection.BeginTransactionAsync();
                using (var insert = connection.CreateCommand())
                {
                    insert.Transaction = tran;
                    insert.CommandText = $"INSERT INTO [{TableName}] ([Name]) VALUES (N'B');";
                    await insert.ExecuteNonQueryAsync();
                }

                object id;
                using (var select = connection.CreateCommand())
                {
                    select.Transaction = tran;
                    select.CommandText = "SELECT CAST(SCOPE_IDENTITY() AS INT);";
                    id = await select.ExecuteScalarAsync();
                }

                tran.Commit();
                Assert.False(id == null || id is DBNull, $"事务不改变作用域归属，顶层批跨命令应取到自增 ID，实际返回 {id}");
            }
            finally
            {
                await DropTableAsync(connection);
            }
        }

        [SkippableFact]
        public async Task 参数化插入_跨命令取回_事务内返回Null()
        {
            Skip.If(!RealDbProbe.SqlServerAvailable, "本地无可用 SQL Server，跳过；可用环境变量 XBC_IT_MSSQL 指定连接串。");

            using var connection = await OpenAsync();
            await CreateTableAsync(connection);
            try
            {
                var tran = (Microsoft.Data.SqlClient.SqlTransaction)await connection.BeginTransactionAsync();
                using (var insert = connection.CreateCommand())
                {
                    insert.Transaction = tran;
                    insert.CommandText = $"INSERT INTO [{TableName}] ([Name]) VALUES (@Name);";
                    AddNameParameter(insert, "C");
                    await insert.ExecuteNonQueryAsync();
                }

                object id;
                using (var select = connection.CreateCommand())
                {
                    select.Transaction = tran;
                    select.CommandText = "SELECT CAST(SCOPE_IDENTITY() AS INT);";
                    id = await select.ExecuteScalarAsync();
                }

                tran.Commit();
                Assert.True(id == null || id is DBNull, $"参数化 INSERT 经 sp_executesql 子作用域执行，跨命令取回应为 NULL，实际返回 {id}");
            }
            finally
            {
                await DropTableAsync(connection);
            }
        }

        [SkippableFact]
        public async Task 参数化插入_跨命令取回_无事务返回Null()
        {
            Skip.If(!RealDbProbe.SqlServerAvailable, "本地无可用 SQL Server，跳过；可用环境变量 XBC_IT_MSSQL 指定连接串。");

            using var connection = await OpenAsync();
            await CreateTableAsync(connection);
            try
            {
                using (var insert = connection.CreateCommand())
                {
                    insert.CommandText = $"INSERT INTO [{TableName}] ([Name]) VALUES (@Name);";
                    AddNameParameter(insert, "D");
                    await insert.ExecuteNonQueryAsync();
                }

                using var select = connection.CreateCommand();
                select.CommandText = "SELECT CAST(SCOPE_IDENTITY() AS INT);";
                var id = await select.ExecuteScalarAsync();

                Assert.True(id == null || id is DBNull, $"参数化 INSERT 经 sp_executesql 子作用域执行，跨命令取回应为 NULL，实际返回 {id}");
            }
            finally
            {
                await DropTableAsync(connection);
            }
        }

        [SkippableFact]
        public async Task 参数化插入后顶层Select返回Null_复现框架备用路径形态()
        {
            Skip.If(!RealDbProbe.SqlServerAvailable, "本地无可用 SQL Server，跳过；可用环境变量 XBC_IT_MSSQL 指定连接串。");

            using var connection = await OpenAsync();
            await CreateTableAsync(connection);
            try
            {
                // INSERT 带参数（sp_executesql 子作用域），SELECT 无参数（顶层批次）——与 EntitySet.SelectLastInsertId 路径形态一致
                using (var insert = connection.CreateCommand())
                {
                    insert.CommandText = $"INSERT INTO [{TableName}] ([Name]) VALUES (@Name);";
                    AddNameParameter(insert, "E");
                    await insert.ExecuteNonQueryAsync();
                }

                using var select = connection.CreateCommand();
                select.CommandText = "SELECT CAST(SCOPE_IDENTITY() AS INT);";
                var id = await select.ExecuteScalarAsync();

                Assert.True(id == null || id is DBNull, $"sp_executesql 子作用域的插入不进顶层作用域，跨命令取回应为 NULL，实际返回 {id}");
            }
            finally
            {
                await DropTableAsync(connection);
            }
        }

        [SkippableFact]
        public async Task 顶层插入后参数化Select返回Null_子作用域仅见当前作用域()
        {
            Skip.If(!RealDbProbe.SqlServerAvailable, "本地无可用 SQL Server，跳过；可用环境变量 XBC_IT_MSSQL 指定连接串。");

            using var connection = await OpenAsync();
            await CreateTableAsync(connection);
            try
            {
                // INSERT 无参数（顶层批次），SELECT 带参数（sp_executesql 子作用域）
                using (var insert = connection.CreateCommand())
                {
                    insert.CommandText = $"INSERT INTO [{TableName}] ([Name]) VALUES (N'F');";
                    await insert.ExecuteNonQueryAsync();
                }

                using var select = connection.CreateCommand();
                select.CommandText = "SELECT CAST(SCOPE_IDENTITY() AS INT);";
                AddNameParameter(select, "G");
                var id = await select.ExecuteScalarAsync();

                Assert.True(id == null || id is DBNull, $"SCOPE_IDENTITY 仅见当前作用域，sp_executesql 子作用域取不到顶层插入，实际返回 {id}");
            }
            finally
            {
                await DropTableAsync(connection);
            }
        }
    }
}
