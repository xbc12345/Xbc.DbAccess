using System.Data;
using System.Data.Common;
using Xunit;

namespace Xbc.DbAccess.UnitTests
{
    /// <summary>
    /// 实例级业务命令超时装配契约测试（带归属校验的模拟管道）：框架封装了命令创建，用户无法逐命令设置
    /// CommandTimeout，超时跟随 DbAccess 实例（按实例配置，如报表实例放长、交易实例收紧），在唯一命令装配点
    /// 应用到全部业务执行；未设置（null）时保留驱动默认值。
    /// </summary>
    [Collection("OwnershipFakePipeline")]
    public class DbAccessCommandTimeoutTests
    {
        [Fact]
        public async Task ExecuteNonQuery_实例设置超时_应用到装配命令()
        {
            using var factory = new OwnershipFakeDbAccessFactory();
            using var dbAccess = factory.Create();
            dbAccess.CommandTimeout = 120;

            await ExecuteAndAssertTimeout(dbAccess, 120);
        }

        [Fact]
        public async Task ExecuteNonQuery_实例未设置超时_保留驱动默认值()
        {
            using var factory = new OwnershipFakeDbAccessFactory();
            using var dbAccess = factory.Create();

            Assert.Null(dbAccess.CommandTimeout);

            await ExecuteAndAssertTimeout(dbAccess, 0);
        }

        /// <summary>
        /// 经装配钩子捕获命令实例引用并执行一次命令，断言装配出的命令超时值
        /// （超时应用发生在 ConfigureCommand 之后，故断言在执行完成后进行）。
        /// </summary>
        private static async Task ExecuteAndAssertTimeout(IDbAccess dbAccess, int expectedCommandTimeout)
        {
            DbCommand capturedCommand = null;
            OwnershipFakeProviderFactory.ConfigureCapture = command => capturedCommand = command;
            try
            {
                await dbAccess.ExecuteNonQueryAsync("INSERT INTO t (c0) VALUES (@p_0)",
                    new[] { dbAccess.ProviderFactory.ParameterBuilder.CreateParameter("p_0", 1) });

                // null 时未覆盖，保持模拟命令的子类默认值 0（真实驱动子类默认值各异，如 SqlClient 为 30）
                Assert.Equal(expectedCommandTimeout, capturedCommand.CommandTimeout);
            }
            finally
            {
                OwnershipFakeProviderFactory.ConfigureCapture = null;
            }
        }
    }
}
