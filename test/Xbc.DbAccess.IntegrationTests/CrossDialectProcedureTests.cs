using System.Data;
using Xbc.DbAccess.IntegrationTests.Infrastructure;
using Xunit;

namespace Xbc.DbAccess.IntegrationTests
{
    /// <summary>
    /// 跨方言存储过程/输出参数契约测试（MySQL、PostgreSQL、Oracle）：变长输出参数默认长度不截断、
    /// 参数绑定方式与乱序安全性、结果集之后输出取值。SQLite 无存储过程概念不纳入，
    /// SQL Server 由 StoredProcedureTests 专属覆盖，方言不可用时自动跳过。
    /// <para>过程对象使用各类专属名称，每方法前重建保证幂等。</para>
    /// </summary>
    public class MySqlProcedureTests : RealDbTestBase
    {
        public MySqlProcedureTests() : base(RealDbDialect.MySql)
        {
        }

        protected override Type[] EntityTypes => Type.EmptyTypes;

        [SkippableFact]
        public async Task MaxStringOutput_WithoutSize_ReturnsFullValue()
        {
            await DbAccess.ExecuteNonQueryAsync("DROP PROCEDURE IF EXISTS `SpXbcItMaxOut`");
            await DbAccess.ExecuteNonQueryAsync("CREATE PROCEDURE `SpXbcItMaxOut`(IN p_in INT, OUT p_msg VARCHAR(8000)) BEGIN SET p_msg = REPEAT('a', 5000); END");

            // MySqlParameter 不以 Size 限长（输出长度由过程形参类型决定），库的默认 Size 对 MySQL 无影响
            var result = await DbAccess.ExecuteNonQueryProcedureAsync("SpXbcItMaxOut",
                DbAccess.NewParameters()
                    .Add("p_in", 1)
                    .AddOutput("p_msg", DbType.String)
                    .ToArray());

            Assert.Equal(5000, (result.OutputParameters.GetValue<string>("p_msg") ?? string.Empty).Length);
        }

        [SkippableFact]
        public async Task BindsParametersByName_AndFillsOutputSet_AfterResultSet()
        {
            await DbAccess.ExecuteNonQueryAsync("DROP PROCEDURE IF EXISTS `SpXbcItOrder`");
            await DbAccess.ExecuteNonQueryAsync("CREATE PROCEDURE `SpXbcItOrder`(IN p_b INT, IN p_a INT, OUT p_out INT) BEGIN SELECT p_a AS AValue, p_b AS BValue; SET p_out = p_a + 100; END");

            // 乱序添加：p_out 在签名末位但最先添加，p_b/p_a 逆序；输出值在结果集之后赋值
            var result = await DbAccess.ExecuteQueryProcedureAsync("SpXbcItOrder",
                DbAccess.NewParameters()
                    .AddOutput("p_out", DbType.Int32)
                    .Add("p_b", 2)
                    .Add("p_a", 1)
                    .ToArray());

            Assert.Equal(1, result.DataSet.Tables[0].Rows[0]["AValue"]);
            Assert.Equal(2, result.DataSet.Tables[0].Rows[0]["BValue"]);
            Assert.Equal(101, result.OutputParameters.GetValue<int>("p_out"));
        }
    }

    public class PgSqlProcedureTests : RealDbTestBase
    {
        public PgSqlProcedureTests() : base(RealDbDialect.PgSql)
        {
        }

        protected override Type[] EntityTypes => Type.EmptyTypes;

        [SkippableFact]
        public async Task MaxTextOutput_WithoutSize_ReturnsFullValue()
        {
            // Npgsql 的 CommandType.StoredProcedure 映射为 CALL，只能调用 PROCEDURE（函数须走 Text 命令）；
            // Npgsql 不以 Size 限长，输出长度由过程形参类型决定
            await DbAccess.ExecuteNonQueryAsync("DROP PROCEDURE IF EXISTS sp_xbc_it_pg_max_out(INTEGER, TEXT)");
            await DbAccess.ExecuteNonQueryAsync("CREATE OR REPLACE PROCEDURE sp_xbc_it_pg_max_out(p_in INTEGER, INOUT p_msg TEXT) LANGUAGE plpgsql AS $$ BEGIN p_msg := repeat('a', 5000); END $$");

            var result = await DbAccess.ExecuteNonQueryProcedureAsync("sp_xbc_it_pg_max_out",
                DbAccess.NewParameters()
                    .Add("p_in", 1)
                    .AddOutput("p_msg", DbType.String)
                    .ToArray());

            Assert.Equal(5000, (result.OutputParameters.GetValue<string>("p_msg") ?? string.Empty).Length);
        }

        [SkippableFact]
        public async Task InoutOutput_WithShuffledAddOrder_BindsByName()
        {
            await DbAccess.ExecuteNonQueryAsync("DROP PROCEDURE IF EXISTS sp_xbc_it_pg_order(INTEGER, INTEGER, INTEGER)");
            await DbAccess.ExecuteNonQueryAsync("CREATE OR REPLACE PROCEDURE sp_xbc_it_pg_order(p_b INTEGER, p_a INTEGER, INOUT p_out INTEGER) LANGUAGE plpgsql AS $$ BEGIN p_out := p_a + 100; END $$");

            // 乱序添加：p_out 在签名末位但最先添加，p_b/p_a 逆序（Npgsql 的 CALL 按命名记法绑定）
            var result = await DbAccess.ExecuteNonQueryProcedureAsync("sp_xbc_it_pg_order",
                DbAccess.NewParameters()
                    .AddOutput("p_out", DbType.Int32)
                    .Add("p_b", 2)
                    .Add("p_a", 1)
                    .ToArray());

            Assert.Equal(101, result.OutputParameters.GetValue<int>("p_out"));
        }
    }

    public class OracleProcedureTests : RealDbTestBase
    {
        public OracleProcedureTests() : base(RealDbDialect.Oracle)
        {
        }

        protected override Type[] EntityTypes => Type.EmptyTypes;

        [SkippableFact]
        public async Task MaxStringOutput_WithoutSize_ReturnsFullValue()
        {
            // 变长字符串输出参数默认 Size 为方言默认值 32767（ODP.NET 不接受 -1），未显式指定长度也不截断
            await DbAccess.ExecuteNonQueryAsync("BEGIN EXECUTE IMMEDIATE 'DROP PROCEDURE SP_XBC_IT_MAX_OUT'; EXCEPTION WHEN OTHERS THEN IF SQLCODE != -4043 THEN RAISE; END IF; END;");
            await DbAccess.ExecuteNonQueryAsync("CREATE OR REPLACE PROCEDURE SP_XBC_IT_MAX_OUT (p_msg OUT VARCHAR2) AS v VARCHAR2(32767); BEGIN v := RPAD('a', 5000, 'a'); p_msg := v; END;");

            var result = await DbAccess.ExecuteNonQueryProcedureAsync("SP_XBC_IT_MAX_OUT",
                DbAccess.NewParameters()
                    .AddOutput("p_msg", DbType.String)
                    .ToArray());

            Assert.Equal(5000, (result.OutputParameters.GetValue<string>("p_msg") ?? string.Empty).Length);
        }

        [SkippableFact]
        public async Task BindsParametersByName_WithOutputDeclaredBeforeInput()
        {
            await DbAccess.ExecuteNonQueryAsync("BEGIN EXECUTE IMMEDIATE 'DROP PROCEDURE SP_XBC_IT_ORDER'; EXCEPTION WHEN OTHERS THEN IF SQLCODE != -4043 THEN RAISE; END IF; END;");
            await DbAccess.ExecuteNonQueryAsync("CREATE OR REPLACE PROCEDURE SP_XBC_IT_ORDER (p_out OUT NUMBER, p_b IN NUMBER, p_a IN NUMBER) AS BEGIN p_out := p_a + 100; END;");

            // 输出参数声明在输入参数之前且逆序添加输入（BindByName=true 下按名绑定）
            var result = await DbAccess.ExecuteNonQueryProcedureAsync("SP_XBC_IT_ORDER",
                DbAccess.NewParameters()
                    .AddOutput("p_out", DbType.Int32)
                    .Add("p_b", 2)
                    .Add("p_a", 1)
                    .ToArray());

            Assert.Equal(101, result.OutputParameters.GetValue<int>("p_out"));
        }
    }
}
