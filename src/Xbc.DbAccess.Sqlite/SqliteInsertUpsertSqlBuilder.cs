using System.Text;

namespace Xbc.DbAccess.Sqlite
{
    /// <summary>
    /// SQLite INSERT/Upsert 语句组装方言（无状态单例，经 <see cref="SqliteSqlBuilder.InsertUpsert"/> 挂载）。
    /// </summary>
    internal sealed class SqliteInsertUpsertSqlBuilder : InsertUpsertSqlBuilderBase
    {
        /// <summary>
        /// SQLite INSERT/Upsert 语句组装方言实例。
        /// </summary>
        public static readonly SqliteInsertUpsertSqlBuilder Instance = new SqliteInsertUpsertSqlBuilder();

        /// <summary>
        ///
        /// </summary>
        private SqliteInsertUpsertSqlBuilder()
        {
        }

        /// <summary>
        /// 构建自增 ID 输出子句：RETURNING，以结果集方式返回（由调用方以 ExecuteScalar 读取），位于语句尾部。
        /// <para>引擎版本门槛由 <see cref="SqliteInsertIdentityDialect.GetInsertIdentityMode"/> 判定，仅 SQLite 3.35.0+ 会走到此路径。</para>
        /// </summary>
        /// <param name="identity">自增 ID 取回上下文。</param>
        /// <returns>RETURNING 子句。</returns>
        protected override string BuildInsertOutputClauseAfterValues(InsertIdentityContext identity)
        {
            return $"RETURNING {identity.IdentityColumn}";
        }

        /// <summary>
        /// 构建 Upsert 语句：ON CONFLICT 主键冲突时更新，不存在则插入（要求 SQLite 3.24.0+）。
        /// <para>严格主键冲突：其他唯一索引冲突不触发更新，直接抛出约束异常。</para>
        /// </summary>
        /// <param name="tableName">表名。</param>
        /// <param name="insertColumns">插入列名列表（已引用，含主键；自增列为默认值时排除、带显式值时包含）。</param>
        /// <param name="insertValues">插入值列表（参数占位符，与 insertColumns 平行）。</param>
        /// <param name="conflictKey">冲突键列名（已引用，主键列名）。</param>
        /// <param name="updateColumns">更新列名列表（已引用，由入口统一推导传入）。</param>
        /// <param name="identity">自增列参与方式上下文，null 表示无自增列参与；显式写入形态本方言直接按列清单写入（SQLite 允许显式插入自增列值）。</param>
        /// <returns></returns>
        protected override string BuildUpsertSqlCore(string tableName, List<string> insertColumns, List<string> insertValues, string conflictKey, List<string> updateColumns, InsertIdentityContext identity = null)
        {
            // 更新赋值清单：列 = excluded.列，string.Join 单行拼接（与 EntitySet 的 SET 风格一致）
            var updateAssignments = new List<string>(updateColumns.Count);
            foreach (var column in updateColumns)
            {
                updateAssignments.Add($"{column} = excluded.{column}");
            }

            var sqlBuilder = new StringBuilder();
            sqlBuilder.AppendLine($"INSERT INTO {tableName}");
            sqlBuilder.AppendLine($"    ({string.Join(", ", insertColumns)})");
            sqlBuilder.AppendLine("VALUES");
            sqlBuilder.AppendLine($"    ({string.Join(", ", insertValues)})");
            sqlBuilder.AppendLine($"ON CONFLICT({conflictKey}) DO UPDATE SET {string.Join(", ", updateAssignments)}");

            // RETURNING 以结果集取回自增 ID（调用方仅对支持结果集取回的引擎版本构造取回上下文，SQLite 3.35.0+；显式写入形态不取回）
            if (identity != null && !identity.IsExplicit)
                sqlBuilder.AppendLine($"RETURNING {identity.IdentityColumn}");

            return sqlBuilder.ToString();
        }
    }
}
