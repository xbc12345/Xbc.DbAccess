using System.Data;
using Xunit;
using Xbc.DbAccess.SqlServer;

namespace Xbc.DbAccess.UnitTests
{
    /// <summary>
    /// SQL Server 参数构建器的单元测试：变长输出参数默认 Size 为 -1（MAX 绑定，长输出不被默认长度截断）、
    /// 定长字符串类型固定 4000、显式 size 优先、非变长类型与输入方向不应用默认值。
    /// </summary>
    public class SqlParameterBuilderTests
    {
        private readonly IDbParameterBuilder builder = SqlServerAccessProviderFactory.Instance.ParameterBuilder;

        [Theory]
        [InlineData(DbType.String)]
        [InlineData(DbType.AnsiString)]
        [InlineData(DbType.Binary)]
        public void CreateParameter_OutputVariableLengthTypesWithoutSize_UsesMaxBinding(DbType dbType)
        {
            // 变长输出参数默认 -1 即 MAX 绑定，超长输出不被默认长度静默截断
            var parameter = builder.CreateParameter("P", DBNull.Value, dbType, ParameterDirection.Output);

            Assert.Equal(-1, parameter.Size);
        }

        [Theory]
        [InlineData(DbType.StringFixedLength)]
        [InlineData(DbType.AnsiStringFixedLength)]
        public void CreateParameter_OutputFixedLengthTypesWithoutSize_UsesDefaultSize4000(DbType dbType)
        {
            // 定长类型没有 MAX 语义，固定跨库安全的 4000
            var parameter = builder.CreateParameter("P", DBNull.Value, dbType, ParameterDirection.Output);

            Assert.Equal(4000, parameter.Size);
        }

        [Fact]
        public void CreateParameter_ExplicitSize_IsApplied()
        {
            var parameter = builder.CreateParameter("P", DBNull.Value, DbType.String, ParameterDirection.Output, 100);

            Assert.Equal(100, parameter.Size);
        }

        [Fact]
        public void CreateParameter_InputStringWithoutSize_KeepsProviderDefaultSize()
        {
            // 输入方向不应用输出默认值，长度由驱动从值推导（真实 SqlParameter 对 "Tom" 推导为 4）
            var parameter = builder.CreateParameter("P", "Tom", DbType.String, ParameterDirection.Input);

            Assert.NotEqual(-1, parameter.Size);
        }

        [Fact]
        public void CreateParameter_OutputNonStringTypeWithoutSize_KeepsProviderDefaultSize()
        {
            var parameter = builder.CreateParameter("P", DBNull.Value, DbType.Int32, ParameterDirection.Output);

            Assert.Equal(0, parameter.Size);
        }
    }
}
