using System.Data;
using Oracle.ManagedDataAccess.Client;
using Xunit;
using Xbc.DbAccess.Oracle;

namespace Xbc.DbAccess.UnitTests
{
    /// <summary>
    /// Oracle 参数构建器与提供程序配置的单元测试：参数名带冒号前缀（SQL 文本与 RETURNING INTO 拼接依赖带冒号形态）、
    /// 挂载到命令时剥前导冒号（BindByName 的存储过程调用下带冒号名报 ORA-01008）、
    /// 变长字符串输出默认 Size 32767（ODP.NET 不接受 -1）、二进制维持 4000。
    /// </summary>
    public class OracleParameterBuilderTests
    {
        private readonly IDbParameterBuilder builder = OracleAccessProviderFactory.Instance.ParameterBuilder;

        [Fact]
        public void CreateParameter_AddsColonPrefix()
        {
            var parameter = builder.CreateParameter("P", DBNull.Value, DbType.Int32);

            Assert.Equal(":P", parameter.ParameterName);
        }

        [Fact]
        public void ConfigureCommand_StripsLeadingColonFromParameterNames()
        {
            using (var command = new OracleCommand())
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = ":p_msg";
                command.Parameters.Add(parameter);

                OracleAccessProviderFactory.Instance.ConfigureCommand(command);

                Assert.Equal("p_msg", parameter.ParameterName);
            }
        }

        [Theory]
        [InlineData(DbType.String, 32767)]
        [InlineData(DbType.AnsiString, 32767)]
        [InlineData(DbType.Binary, 4000)]
        public void CreateParameter_OutputWithoutSize_UsesDialectDefault(DbType dbType, int expectedSize)
        {
            var parameter = builder.CreateParameter("P", DBNull.Value, dbType, ParameterDirection.Output);

            Assert.Equal(expectedSize, parameter.Size);
        }

        [Fact]
        public void ConfigureCommand_EnablesBindByName()
        {
            using (var command = new OracleCommand())
            {
                OracleAccessProviderFactory.Instance.ConfigureCommand(command);

                Assert.True(command.BindByName);
            }
        }
    }
}
