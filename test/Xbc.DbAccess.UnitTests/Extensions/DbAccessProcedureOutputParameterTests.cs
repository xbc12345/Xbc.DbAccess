using System.Data;
using System.Data.Common;
using System.Linq;
using Xunit;

namespace Xbc.DbAccess.UnitTests
{
    /// <summary>
    /// 存储过程扩展的输出参数回读契约测试（带归属校验的模拟管道）：
    /// 执行完成（命令已释放、参数归属解除）后，输出/输入输出/返回值方向的参数值仍保留在参数实例中，
    /// 并经 <see cref="ProcedureResult.OutputParameters"/> 以调用方原实例按名收集可读。
    /// <para>钉住 DisposeCommand 仅解除集合归属、不复位参数值的隐式契约——若未来清理逻辑改为复位值，
    /// 存储过程输出参数将静默失效，本测试作为回归拦截。</para>
    /// </summary>
    [Collection("OwnershipFakePipeline")]
    public class DbAccessProcedureOutputParameterTests : IDisposable
    {
        // 工厂启用统计即注册进全局注册表，测试结束后须注销，避免污染仪表测试的串行阶段
        private readonly List<OwnershipFakeDbAccessFactory> createdFactories = new List<OwnershipFakeDbAccessFactory>();

        private IDbAccess CreateDbAccess()
        {
            var factory = new OwnershipFakeDbAccessFactory();
            createdFactories.Add(factory);
            return factory.Create();
        }

        /// <inheritdoc />
        public void Dispose()
        {
            foreach (var factory in createdFactories)
                (factory as IDisposable)?.Dispose();

            createdFactories.Clear();
        }

        [Fact]
        public async Task ExecuteNonQueryProcedure_输出类参数_命令释放后值保留_经结果集合按名读取()
        {
            using var dbAccess = CreateDbAccess();

            var parameters = dbAccess.NewParameters()
                .Add("Name", "abc")
                .AddOutput("Total", DbType.Int32)
                .Add("RowVersion", 1L, null, ParameterDirection.InputOutput)
                .AddReturnValue("Result", DbType.Int32);

            var totalParameter = parameters.ToArray().Single(parameter => parameter.ParameterName == "@Total");
            var rowVersionParameter = parameters.ToArray().Single(parameter => parameter.ParameterName == "@RowVersion");

            // 模拟驱动在执行完成后写回输出类参数值（真实驱动的 ExecuteNonQuery 语义）
            OwnershipFakeDbCommand.ExecuteNonQueryOutputWriter = collection =>
            {
                collection["@Total"].Value = 42;
                collection["@RowVersion"].Value = 2L;
                collection["@Result"].Value = 0;
            };
            try
            {
                var result = await dbAccess.ExecuteNonQueryProcedureAsync("usp_update", parameters);

                // 三类输出方向参数均被收集，纯输入方向参数不进入结果集合
                Assert.Equal(3, result.OutputParameters.Count);
                Assert.False(result.OutputParameters.Contains("Name"));

                // 输出值经结果集合按名读取（不带前缀的归一化查找）
                Assert.Equal(42, result.OutputParameters.GetValue<int>("Total"));
                Assert.Equal(2L, result.OutputParameters.GetValue<long>("RowVersion"));
                Assert.Equal(0, result.OutputParameters.GetValue<int>("Result"));

                // 结果集合收集的是调用方原参数实例（非克隆）
                Assert.Same(totalParameter, result.OutputParameters.Single(parameter => parameter.ParameterName == "@Total"));

                // 命令已释放且归属解除，但参数值保留在原实例上（调用方直接读参数同样可取值）
                Assert.Null(((OwnershipFakeDbParameter)totalParameter).BoundCollection);
                Assert.Equal(42, totalParameter.Value);
                Assert.Equal(2L, rowVersionParameter.Value);
            }
            finally
            {
                OwnershipFakeDbCommand.ExecuteNonQueryOutputWriter = null;
            }
        }

        [Fact]
        public async Task ExecuteNonQueryProcedure_匿名对象参数_按输入方向执行_输出参数集合为空()
        {
            using var dbAccess = CreateDbAccess();

            var result = await dbAccess.ExecuteNonQueryProcedureAsync("usp_query", new { Id = 5 });

            // 匿名对象参数一律生成输入方向参数（输出方向须经 DbParameter 载体表达），结果集合为空
            Assert.Empty(result.OutputParameters);
        }
    }
}
