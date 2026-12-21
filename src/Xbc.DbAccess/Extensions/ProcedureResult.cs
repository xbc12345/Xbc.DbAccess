using System.Data;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 存储过程执行结果。
    /// </summary>
    public class ProcedureResult
    {
        /// <summary>
        /// 受影响的行数。
        /// </summary>
        public int RowsAffected { get; private set; }

        /// <summary>
        /// 查询结果数据集。
        /// </summary>
        public DataSet DataSet { get; private set; }

        /// <summary>
        /// 输出参数集合，含输出、输入输出与返回值方向。
        /// </summary>
        public NamedDbParameterCollection OutputParameters { get; private set; }

        internal static ProcedureResult NonQueryResult(int rowsAffected, NamedDbParameterCollection outputParameters)
        {
            return new ProcedureResult
            {
                RowsAffected = rowsAffected,
                OutputParameters = outputParameters
            };
        }

        internal static ProcedureResult QueryResult(DataSet dataSet, NamedDbParameterCollection outputParameters)
        {
            return new ProcedureResult
            {
                DataSet = dataSet,
                OutputParameters = outputParameters
            };
        }
    }
}
