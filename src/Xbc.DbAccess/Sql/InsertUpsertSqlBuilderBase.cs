using System.Text;
using Xbc.DbAccess.Common;

namespace Xbc.DbAccess
{
    /// <summary>
    /// INSERT/Upsert 语句组装基类（组装子协议，经 <see cref="ISqlBuilder.InsertUpsert"/> 挂载，独立无状态单例）：
    /// 基类负责参数校验与 INSERT 主体拼接，自增 ID 输出子句由派生类按位置重写：
    /// 列清单与 VALUES 之间的（SQL Server 的 OUTPUT）重写 <see cref="BuildInsertOutputClauseBeforeValues"/>，
    /// 语句尾部的（RETURNING/RETURNING INTO）重写 <see cref="BuildInsertOutputClauseAfterValues"/>。
    /// <para>组装链零方言依赖：列名与值均由调用方预引用/参数化后传入，本链只做拼接，引用语义由持有方言的调用方（如 <c>EntitySet</c>）承担。</para>
    /// </summary>
    internal abstract class InsertUpsertSqlBuilderBase : IInsertUpsertSqlBuilder
    {
        /// <summary>
        /// 构建插入语句。
        /// <para>基类负责参数校验与 INSERT 主体拼接，自增 ID 输出子句由派生类按位置重写。</para>
        /// <para>列清单与 VALUES 之间的（SQL Server 的 OUTPUT）重写 <see cref="BuildInsertOutputClauseBeforeValues"/>，
        /// 语句尾部的（RETURNING/RETURNING INTO）重写 <see cref="BuildInsertOutputClauseAfterValues"/>。</para>
        /// </summary>
        /// <param name="tableName">表名。</param>
        /// <param name="columns">列名列表。</param>
        /// <param name="values">值列表。</param>
        /// <param name="identity">自增列参与方式，null 表示无自增列参与；默认值时由数据库生成并取回（基类仅处理取回形态），显式值时进入列清单并生成 IDENTITY_INSERT 类包裹语句。</param>
        /// <returns></returns>
        /// <exception cref="NotSupportedException"><paramref name="identity"/> 为取回形态且派生类未重写任何输出子句钩子时抛出。</exception>
        public virtual string BuildInsertSql(string tableName, List<string> columns, List<string> values, InsertIdentityContext identity = null)
        {
            Guard.ThrowIfNullOrWhiteSpace(tableName, nameof(tableName));
            Guard.ThrowIfNullOrEmpty(columns, nameof(columns));
            Guard.ThrowIfNullOrEmpty(values, nameof(values));

            if (values.Count != columns.Count)
                throw new ArgumentException("参数 values 的长度与 columns 的长度不匹配。", nameof(values));

            // 先探询列清单与 VALUES 之间的位置钩子（仅 SQL Server 的 OUTPUT），未命中再走语句尾部钩子（RETURNING 家族）
            string outputClause = null;
            bool placeBeforeValues = false;

            // 显式写入形态无取回子句（值按列清单写入），仅取回形态探询输出子句钩子
            if (identity != null && !identity.IsExplicit)
            {
                outputClause = BuildInsertOutputClauseBeforeValues(identity);
                if (outputClause != null)
                    placeBeforeValues = true;
                else
                    outputClause = BuildInsertOutputClauseAfterValues(identity);
            }

            var sqlBuilder = new StringBuilder();
            sqlBuilder.AppendLine($"INSERT INTO {tableName}");
            sqlBuilder.AppendLine($"    ({string.Join(", ", columns)})");

            if (placeBeforeValues)
                sqlBuilder.AppendLine(outputClause);

            sqlBuilder.AppendLine("VALUES");
            sqlBuilder.AppendLine($"    ({string.Join(", ", values)})");

            if (outputClause != null && !placeBeforeValues)
                sqlBuilder.AppendLine(outputClause);

            return sqlBuilder.ToString();
        }

        /// <summary>
        /// 构建位于列清单与 VALUES 之间的自增 ID 输出子句（SQL Server 的 <c>OUTPUT INSERTED.列名</c>）。
        /// <para>默认返回 null 表示方言的输出子句不在此位置，基类转而调用 <see cref="BuildInsertOutputClauseAfterValues"/>。</para>
        /// </summary>
        /// <param name="identity">自增 ID 取回上下文。</param>
        /// <returns>输出子句 SQL（不含前后空白），不在此位置时返回 null。</returns>
        protected virtual string BuildInsertOutputClauseBeforeValues(InsertIdentityContext identity) => null;

        /// <summary>
        /// 构建位于语句尾部的自增 ID 输出子句（RETURNING/RETURNING INTO），由支持对应取回方式的方言重写
        /// （与 <see cref="IInsertIdentityDialect.GetInsertIdentityMode"/> 返回的方式一一对应）。
        /// <para>默认抛出 <see cref="NotSupportedException"/>。</para>
        /// </summary>
        /// <param name="identity">自增 ID 取回上下文。</param>
        /// <returns>输出子句 SQL（不含前后空白）。</returns>
        protected virtual string BuildInsertOutputClauseAfterValues(InsertIdentityContext identity)
        {
            throw new NotSupportedException(
                $"SQL 构建器 '{GetType()}' 未实现 INSERT 语句的自增 ID 输出子句（OUTPUT/RETURNING/RETURNING INTO），" +
                $"请重写 {nameof(BuildInsertOutputClauseBeforeValues)} 或 {nameof(BuildInsertOutputClauseAfterValues)}，" +
                $"或检查自增取回方言的 {nameof(IInsertIdentityDialect.GetInsertIdentityMode)} 配置。");
        }

        /// <summary>
        /// 构建 Upsert 语句（存在则更新，不存在则插入），校验后交由 <see cref="BuildUpsertSqlCore"/> 生成方言特定 SQL。
        /// </summary>
        /// <param name="tableName">表名。</param>
        /// <param name="insertColumns">插入列名列表（已引用，含主键；自增列默认值时排除，显式值时包含）。</param>
        /// <param name="insertValues">插入值列表（参数占位符，与 insertColumns 平行）。</param>
        /// <param name="conflictKey">冲突键列名（已引用，主键列名）。不在 insertColumns 中时，MERGE 类方言以 NULL 作为源列值以走插入路径。</param>
        /// <param name="identity">自增列参与方式，null 表示无自增列参与；取回形态仅对支持 OUTPUT/RETURNING 的方言构造，无法配合的方言（如 Oracle 的 MERGE）由调用方传 null，显式值时生成 IDENTITY_INSERT 类包裹语句。</param>
        /// <returns></returns>
        public string BuildUpsertSql(string tableName, List<string> insertColumns, List<string> insertValues, string conflictKey, InsertIdentityContext identity = null)
        {
            Guard.ThrowIfNullOrWhiteSpace(tableName, nameof(tableName));
            Guard.ThrowIfNullOrEmpty(insertColumns, nameof(insertColumns));
            Guard.ThrowIfNullOrEmpty(insertValues, nameof(insertValues));
            Guard.ThrowIfNullOrWhiteSpace(conflictKey, nameof(conflictKey));

            if (insertValues.Count != insertColumns.Count)
                throw new ArgumentException("参数 insertValues 的长度与 insertColumns 的长度不匹配。", nameof(insertValues));

            // 更新列 = 插入列减冲突键与显式写入的自增列：统一在入口推导一次，派生类 Core 钩子直接使用（不再各自重复推导）
            var updateColumns = GetUpsertUpdateColumns(insertColumns, conflictKey, identity);
            return BuildUpsertSqlCore(tableName, insertColumns, insertValues, conflictKey, updateColumns, identity);
        }

        /// <summary>
        /// 推导 Upsert 的更新列：插入列减冲突键与显式写入的自增列（SQL Server 的 MERGE 不允许更新标识列，即使 IDENTITY_INSERT 已开启）。
        /// </summary>
        /// <param name="insertColumns">插入列名列表（已引用）。</param>
        /// <param name="conflictKey">冲突键列名（已引用）。</param>
        /// <param name="identity">自增列参与方式，null 或取回形态时无自增列进入排除集。</param>
        /// <returns>更新列名列表（已引用）。</returns>
        /// <exception cref="ArgumentException">除冲突键与显式写入的自增列外没有可更新的列时抛出。</exception>
        private static List<string> GetUpsertUpdateColumns(List<string> insertColumns, string conflictKey, InsertIdentityContext identity)
        {
            // 显式写入的自增列参与插入但不参与更新：SQL Server 的 MERGE 更新标识列会报错（IDENTITY_INSERT 只放开插入）
            var identityColumn = identity != null && identity.IsExplicit ? identity.IdentityColumn : null;

            var updateColumns = new List<string>(insertColumns.Count);
            foreach (var column in insertColumns)
            {
                if (column != conflictKey && column != identityColumn)
                    updateColumns.Add(column);
            }

            if (updateColumns.Count == 0)
                throw new ArgumentException("除冲突键与显式写入的自增列外没有可更新的列，无法构建 Upsert 语句。", nameof(insertColumns));

            return updateColumns;
        }

        /// <summary>
        /// 构建 Upsert 语句的方言特定 SQL（ON CONFLICT/ON DUPLICATE KEY UPDATE/MERGE），由支持 Upsert 的方言重写。
        /// <para>默认抛出 <see cref="NotSupportedException"/>。</para>
        /// </summary>
        /// <param name="tableName">表名。</param>
        /// <param name="insertColumns">插入列名列表（已引用，含主键；自增列默认值时排除，显式值时包含）。</param>
        /// <param name="insertValues">插入值列表（参数占位符，与 insertColumns 平行）。</param>
        /// <param name="conflictKey">冲突键列名（已引用，主键列名）。不在 insertColumns 中时，以 NULL 作为源列值以走插入路径。</param>
        /// <param name="updateColumns">更新列名列表（已引用，由入口统一推导传入）。</param>
        /// <param name="identity">自增列参与方式，null 表示无自增列参与；取回形态仅对支持 OUTPUT/RETURNING 的方言构造，无法配合的方言（如 Oracle 的 MERGE）由调用方传 null，显式值时生成 IDENTITY_INSERT 类包裹语句。</param>
        /// <returns></returns>
        /// <exception cref="NotSupportedException">派生类未重写本钩子时抛出。</exception>
        protected virtual string BuildUpsertSqlCore(string tableName, List<string> insertColumns, List<string> insertValues, string conflictKey, List<string> updateColumns, InsertIdentityContext identity = null)
        {
            throw new NotSupportedException($"SQL 构建器 '{GetType()}' 未实现 Upsert 语句的构建，请重写 {nameof(BuildUpsertSqlCore)}。");
        }
    }
}
