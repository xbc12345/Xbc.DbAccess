using System.Data;
using System.Data.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 为 <see cref="IDbAccess"/> 提供执行存储过程的扩展方法，执行参数支持匿名对象、字典或 DbParameter 集合。
    /// </summary>
    public static class DbAccessExecuteProcedureExtensions
    {
        /// <summary>
        /// 执行非查询存储过程，返回 <see cref="ProcedureResult"/>（含受影响的行数和输出参数）。
        /// </summary>
        public static async Task<ProcedureResult> ExecuteNonQueryProcedureAsync(this IDbAccess dbAccess,
            string procedureName,
            object param = null,
            CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));
            Guard.ThrowIfNullOrWhiteSpace(procedureName, nameof(procedureName));

            var sql = string.Empty;
            var parameters = dbAccess.ConvertToDbParameters(param, ref sql, CommandType.StoredProcedure);
            int rowsAffected = await dbAccess.ExecuteNonQueryAsync(procedureName, CommandType.StoredProcedure, parameters, cancellationToken).ConfigureAwait(false);
            var outputParameters = CreateOutputParameters(dbAccess, parameters);

            return new ProcedureResult
            {
                RowsAffected = rowsAffected,
                OutputParameters = outputParameters
            };
        }

        /// <summary>
        /// 执行查询存储过程，返回 <see cref="ProcedureResult"/>（含数据集和输出参数）。
        /// </summary>
        public static async Task<ProcedureResult> ExecuteQueryProcedureAsync(this IDbAccess dbAccess,
            string procedureName,
            object param = null,
            CancellationToken cancellationToken = default)
        {
            Guard.ThrowIfNull(dbAccess, nameof(dbAccess));
            Guard.ThrowIfNullOrWhiteSpace(procedureName, nameof(procedureName));

            var sql = string.Empty;
            var parameters = dbAccess.ConvertToDbParameters(param, ref sql, CommandType.StoredProcedure);
            var dataSet = await dbAccess.ExecuteDataSetAsync(procedureName, CommandType.StoredProcedure, parameters, cancellationToken).ConfigureAwait(false);
            var outputParameters = CreateOutputParameters(dbAccess, parameters);

            return new ProcedureResult
            {
                DataSet = dataSet,
                OutputParameters = outputParameters
            };
        }

        /// <summary>
        /// 从参数数组中筛选出输出类参数（Output / InputOutput / ReturnValue）。
        /// </summary>
        private static DbParameterCollection CreateOutputParameters(IDbAccess dbAccess, DbParameter[] parameters)
        {
            var outputParameters = new DbParameterCollection(dbAccess.ProviderFactory.ParameterBuilder);
            if (parameters != null)
            {
                foreach (DbParameter parameter in parameters)
                {
                    if (parameter.Direction == ParameterDirection.Output
                        || parameter.Direction == ParameterDirection.InputOutput
                        || parameter.Direction == ParameterDirection.ReturnValue)
                    {
                        outputParameters.Add(parameter);
                    }
                }
            }

            return outputParameters;
        }
    }
}
