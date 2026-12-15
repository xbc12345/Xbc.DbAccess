using System.Text;

namespace Xbc.DbAccess.Oracle
{
    /// <summary>
    /// Oracle INSERT/Upsert 语句组装方言（无状态单例，经 <see cref="OracleSqlBuilder.InsertUpsert"/> 挂载）。
    /// </summary>
    internal sealed class OracleInsertUpsertSqlBuilder : InsertUpsertSqlBuilderBase
    {
        /// <summary>
        /// Oracle INSERT/Upsert 语句组装方言实例。
        /// </summary>
        public static readonly OracleInsertUpsertSqlBuilder Instance = new OracleInsertUpsertSqlBuilder();

        private OracleInsertUpsertSqlBuilder()
        {
        }

        /// <summary>
        /// 构建自增 ID 输出子句：RETURNING INTO，<c>RETURNING "Id" INTO :out_Id</c>，
        /// 自增 ID 由提供程序在执行后写回输出参数，不产生结果集（不能以 ExecuteScalar 读取）。
        /// </summary>
        /// <param name="identityColumn">自增列名。</param>
        /// <param name="identityParameterName">自增 ID 输出参数名（含前缀）。</param>
        protected override string BuildInsertOutputClauseAfterValues(string identityColumn, string identityParameterName)
        {
            return $"RETURNING {identityColumn} INTO {identityParameterName}";
        }

        /// <summary>
        /// 构建 Upsert 语句：MERGE 主键匹配时更新，不匹配时插入（要求 Oracle 9i+）。
        /// <para>已知限制：MERGE 不支持 RETURNING INTO，自增 ID 无法随 Upsert 取回，自增列名被忽略（由调用方按方言判定不取回）。</para>
        /// <para>Oracle 语法约束：表/源别名不能用 AS（直接跟别名）；USING 子查询需 FROM DUAL；ON 条件需加括号。</para>
        /// </summary>
        /// <param name="tableName">表名。</param>
        /// <param name="insertColumns">插入列名列表（含主键；自增列为默认值时排除、带显式值时包含）。</param>
        /// <param name="insertValues">插入值列表（参数占位符，与 insertColumns 平行）。</param>
        /// <param name="conflictKey">冲突键列名（主键列名）。</param>
        /// <param name="updateColumns">更新列名列表（由入口统一推导传入）。</param>
        /// <param name="identityColumn">自增列名，null 表示无自增列参与取回。</param>
        protected override string BuildUpsertSqlCore(string tableName, List<string> insertColumns, List<string> insertValues, string conflictKey, List<string> updateColumns, string identityColumn = null)
        {
            // 更新赋值清单：目标列 = 源表列，string.Join 单行拼接（与 EntitySet 的 SET 风格一致）
            var updateAssignments = new List<string>(updateColumns.Count);
            foreach (var column in updateColumns)
            {
                updateAssignments.Add($"t.{column} = src.{column}");
            }

            // 源表列清单：插入列用对应参数占位符；冲突键被排除（自增主键）时以 NULL 填充，ON 永不匹配、恒走插入路径
            var sourceColumns = new List<string>(insertColumns.Count + 1);
            for (int i = 0; i < insertColumns.Count; i++)
            {
                sourceColumns.Add($"{insertValues[i]} AS {insertColumns[i]}");
            }

            if (!insertColumns.Contains(conflictKey))
                sourceColumns.Add($"NULL AS {conflictKey}");

            // INSERT 子句的值清单引用源表列
            var sourceValueColumns = new List<string>(insertColumns.Count);
            foreach (var column in insertColumns)
            {
                sourceValueColumns.Add($"src.{column}");
            }

            var sqlBuilder = new StringBuilder();
            sqlBuilder.AppendLine($"MERGE INTO {tableName} t");
            sqlBuilder.AppendLine($"USING (SELECT {string.Join(", ", sourceColumns)} FROM DUAL) src");
            sqlBuilder.AppendLine($"ON (t.{conflictKey} = src.{conflictKey})");
            sqlBuilder.AppendLine("WHEN MATCHED THEN");
            sqlBuilder.AppendLine($"    UPDATE SET {string.Join(", ", updateAssignments)}");

            sqlBuilder.AppendLine("WHEN NOT MATCHED THEN");
            // MERGE 的 INSERT 子句不带 INTO（区别于普通 INSERT INTO）
            sqlBuilder.AppendLine($"    INSERT ({string.Join(", ", insertColumns)})");
            sqlBuilder.AppendLine($"    VALUES ({string.Join(", ", sourceValueColumns)})");
            return sqlBuilder.ToString();
        }
    }
}
