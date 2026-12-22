namespace Xbc.DbAccess
{
    /// <summary>
    /// SQL 方言抽象基类，默认实现为 SQL 标准形态，方言差异由派生类重写。
    /// </summary>
    internal abstract class SqlDialectBase : ISqlDialect
    {
        /// <inheritdoc />
        public abstract int MaxParameterCount { get; }

        /// <inheritdoc />
        public virtual string ScalarSelectFromClause => null;

        /// <inheritdoc />
        public virtual string SessionStateResetCommand => null;

        /// <inheritdoc />
        public virtual string QuoteIdentifier(string identifier)
        {
            return $"\"{identifier.Replace("\"", "\"\"")}\"";
        }

        /// <inheritdoc />
        public virtual string QuoteTableName(string schema, string tableName)
        {
            return string.IsNullOrEmpty(schema) || !SupportsSchema
                ? QuoteIdentifier(tableName)
                : $"{QuoteIdentifier(schema)}.{QuoteIdentifier(tableName)}";
        }

        /// <inheritdoc />
        public virtual bool SupportsSchema => true;

        /// <inheritdoc />
        public abstract ISavepointSqlDialect Savepoint { get; }

        /// <inheritdoc />
        public abstract IInsertIdentityDialect InsertIdentity { get; }

        /// <inheritdoc />
        public virtual bool SupportsOffsetFetch(DbServerInfo serverInfo) => false;

        /// <inheritdoc />
        public abstract int MaxRowsPerInsertValues { get; }

        /// <inheritdoc />
        public virtual bool PreferRowByRowBatchInsert => false;

        /// <inheritdoc />
        public virtual string GetAverageFunction(string quotedColumn)
        {
            return $"AVG({quotedColumn})";
        }

        /// <inheritdoc />
        public virtual bool TreatsEmptyStringAsNull => false;

        /// <inheritdoc />
        public virtual string LikeWildcardCharacters => "%_";

        /// <inheritdoc />
        public abstract string GetDatePartFunction(string quotedColumn, DatePart part);

        /// <inheritdoc />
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
        public virtual string GetStringLengthFunction(string quotedColumn)
        {
            return $"LENGTH({quotedColumn})";
        }
    }
}
