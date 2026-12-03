using System.Data;

namespace Xbc.DbAccess
{
    /// <summary>
    /// 存储过程执行结果，随执行端点不同填充行数或数据集，输出参数始终收集。
    /// </summary>
    public class ProcedureResult
    {
        /// <summary>受影响的行数（非查询存储过程端点填充）。</summary>
        public int RowsAffected { get; set; }

        /// <summary>查询结果数据集（查询存储过程端点填充）。</summary>
        public DataSet DataSet { get; set; }

        /// <summary>输出参数集合，含输出（Output）、输入输出（InputOutput）与返回值（ReturnValue）方向的参数。</summary>
        public DbParameterCollection OutputParameters { get; set; }
    }
}
