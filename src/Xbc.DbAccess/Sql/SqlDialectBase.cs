namespace Xbc.DbAccess
{
    /// <summary>
    /// SQL 方言抽象基类，收口五方言对 <see cref="ISqlDialect"/> 的公共实现（接口因多目标 net462 无法提供默认方法实现）。
    /// <para>一致的成员直接继承，多数一致的按默认实现继承、差异方言重写（如 <see cref="QuoteIdentifier"/> 的定界符），
    /// 互不相同的声明为抽象成员（如 <see cref="GetDatePartFunction"/>）。新增接口钩子时优先在本类提供默认实现。
    /// 公共契约仍由接口定义，外部直接实现接口不受影响。</para>
    /// </summary>
    internal abstract class SqlDialectBase : ISqlDialect
    {
        /// <inheritdoc />
        public abstract int MaxParameterCount { get; }

        /// <inheritdoc />
        /// <remarks>默认返回 null（无 FROM 子句限制）；要求所有 SELECT 显式指定表来源的方言（Oracle 23c 之前）重写返回 " FROM DUAL"。</remarks>
        public virtual string ScalarSelectFromClause => null;

        /// <inheritdoc />
        /// <remarks>
        /// <para>默认返回 null，内置方言当前均未提供重置命令，会话残留由应用自行管理。</para>
        /// <para>有可执行复位命令的方言可重写返回（如 PostgreSQL 的 DISCARD ALL）；
        /// SQL Server 的 sp_reset_connection 仅能由驱动在 TDS 层自动执行，无 T-SQL 可调用的等价命令；
        /// 无会话级可变状态的方言（SQLite）无需重写。</para>
        /// </remarks>
        public virtual string SessionStateResetCommand => null;

        /// <inheritdoc />
        /// <remarks>默认为双引号定界（SQLite/PostgreSQL/Oracle）：<c>"{identifier}"</c>，内部双引号双写转义；反引号（MySQL）或方括号（SQL Server）方言重写。</remarks>
        public virtual string QuoteIdentifier(string identifier)
        {
            return $"\"{identifier.Replace("\"", "\"\"")}\"";
        }

        /// <inheritdoc />
        /// <remarks>默认按接口契约处理；不支持架构的方言（如 SQLite）无需重写。</remarks>
        public virtual string QuoteTableName(string schema, string tableName)
        {
            return string.IsNullOrEmpty(schema) || !SupportsSchema
                ? QuoteIdentifier(tableName)
                : $"{QuoteIdentifier(schema)}.{QuoteIdentifier(tableName)}";
        }

        /// <inheritdoc />
        /// <remarks>默认返回 true（多数关系数据库支持架构）；不支持架构的方言（如 SQLite）重写返回 false。</remarks>
        public virtual bool SupportsSchema => true;

        /// <inheritdoc />
        /// <remarks>保存点方言为各自的无状态单例；不支持保存点的引擎由嵌套事务管理器按子协议能力降级（子事务退化为父事务内直执行）。</remarks>
        public abstract ISavepointSqlDialect Savepoint { get; }

        /// <inheritdoc />
        /// <remarks>自增取回方言为各自的无状态单例（与保存点方言相同：独立类承载协议，方言以属性挂载）。</remarks>
        public abstract IInsertIdentityDialect InsertIdentity { get; }

        /// <inheritdoc />
        /// <remarks>默认返回 false（LIMIT/OFFSET 家族：MySQL/PostgreSQL/SQLite）；需版本判定的 OFFSET/FETCH 方言（SQL Server 2012+/Oracle 12c+）重写。</remarks>
        public virtual bool SupportsOffsetFetch(DbServerInfo serverInfo) => false;

        /// <inheritdoc />
        public abstract int MaxRowsPerInsertValues { get; }

        /// <inheritdoc />
        /// <remarks>默认返回 false（网络型数据库）；进程内嵌入式引擎（如 SQLite）重写返回 true。</remarks>
        public virtual bool PreferRowByRowBatchInsert => false;

        /// <inheritdoc />
        /// <remarks>默认 <c>AVG({quotedColumn})</c>；SQL Server 的 AVG 继承参数整数类型，重写为 CAST 包裹形式。</remarks>
        public virtual string GetAverageFunction(string quotedColumn)
        {
            return $"AVG({quotedColumn})";
        }

        /// <inheritdoc />
        /// <remarks>默认返回 false（空串与 NULL 是不同的值）；零长度字符串即 NULL 的方言（Oracle）重写返回 true。</remarks>
        public virtual bool TreatsEmptyStringAsNull => false;

        /// <inheritdoc />
        /// <remarks>默认 <c>"%_"</c>；SQL Server 重写为 <c>"%_["</c>（方括号字符类通配符）。</remarks>
        public virtual string LikeWildcardCharacters => "%_";

        /// <inheritdoc />
        public abstract string GetDatePartFunction(string quotedColumn, DatePart part);

        /// <inheritdoc />
        /// <remarks>默认 <c>ABS/FLOOR/CEILING/SQRT/SIGN/POWER</c> 拼写，单参函数为 <c>name(col)</c>、Pow 为 <c>name(col, exponentParameter)</c>；
        /// Oracle 的向上取整无 CEILING 拼写，重写为 CEIL。</remarks>
        public virtual string GetMathFunction(MathFunction function, string quotedColumn, string exponentParameter = null)
        {
            string name;
            switch (function)
            {
                case MathFunction.Abs:
                    name = "ABS";
                    break;
                case MathFunction.Floor:
                    name = "FLOOR";
                    break;
                case MathFunction.Ceiling:
                    name = "CEILING";
                    break;
                case MathFunction.Sqrt:
                    name = "SQRT";
                    break;
                case MathFunction.Sign:
                    name = "SIGN";
                    break;
                case MathFunction.Pow:
                    name = "POWER";
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(function));
            }

            return function == MathFunction.Pow
                ? $"{name}({quotedColumn}, {exponentParameter})"
                : $"{name}({quotedColumn})";
        }

        /// <inheritdoc />
        /// <remarks>默认 <c>LENGTH({quotedColumn})</c>；SQL Server 重写为 LEN（去除尾随空格的边缘差异见接口说明）。</remarks>
        public virtual string GetStringLengthFunction(string quotedColumn)
        {
            return $"LENGTH({quotedColumn})";
        }
    }
}
