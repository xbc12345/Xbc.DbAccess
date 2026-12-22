namespace Xbc.DbAccess
{
    /// <summary>
    /// SQL 方言接口，定义数据库特定的 SQL 语法。
    /// </summary>
    internal interface ISqlDialect
    {
        /// <summary>
        /// 单条 SQL 语句允许的最大参数数量，批量写入与 IN 条件的批次大小按此上限计算。
        /// </summary>
        int MaxParameterCount { get; }

        /// <summary>
        /// 无 FROM 子句的纯量 SELECT（如 <c>SELECT 1</c>）需要追加的 FROM 子句。
        /// </summary>
        string ScalarSelectFromClause { get; }

        /// <summary>
        /// 会话状态重置命令，连接归还连接池时执行；默认 null，执行失败时连接按失效销毁重建。
        /// </summary>
        string SessionStateResetCommand { get; }

        /// <summary>
        /// 按方言转义标识符。
        /// </summary>
        string QuoteIdentifier(string identifier);

        /// <summary>
        /// 按方言转义完整表名，无架构或不支持架构时仅引用表名。
        /// </summary>
        string QuoteTableName(string schema, string tableName);

        /// <summary>
        /// 是否支持架构。
        /// </summary>
        bool SupportsSchema { get; }

        /// <summary>
        /// 保存点方言（嵌套子事务）。
        /// </summary>
        ISavepointSqlDialect Savepoint { get; }

        /// <summary>
        /// INSERT 语句自增 ID 取回方言。
        /// </summary>
        IInsertIdentityDialect InsertIdentity { get; }

        /// <summary>
        /// 是否支持 SQL 标准的 OFFSET/FETCH 分页语法，按引擎版本判定；版本未知时返回 false。
        /// </summary>
        bool SupportsOffsetFetch(DbServerInfo serverInfo);

        /// <summary>
        /// 单条多值 INSERT 语句允许的最大行数，不支持多值 INSERT 的方言返回 1，无限制时返回 <see cref="int.MaxValue"/>。
        /// </summary>
        int MaxRowsPerInsertValues { get; }

        /// <summary>
        /// 批量插入是否优先使用事务内逐条插入与命令复用，而非多值 INSERT（通常嵌入式引擎返回 true，网络型数据库返回 false）；仅影响执行策略，不影响 SQL 生成与结果。
        /// </summary>
        bool PreferRowByRowBatchInsert { get; }

        /// <summary>
        /// 生成数值列的 AVG 聚合函数调用文本。
        /// </summary>
        string GetAverageFunction(string quotedColumn);

        /// <summary>
        /// 数据库是否把零长度字符串当作 NULL 处理。
        /// </summary>
        bool TreatsEmptyStringAsNull { get; }

        /// <summary>
        /// LIKE 模式的通配符字符集，翻译器逐字转义匹配值中的这些字符；只声明真实通配符，多余的转义在部分方言下执行失败。
        /// </summary>
        string LikeWildcardCharacters { get; }

        /// <summary>
        /// 生成日期列的日期部分提取函数调用文本，<see cref="DatePart.Date"/> 为截断到零时刻。
        /// </summary>
        string GetDatePartFunction(string quotedColumn, DatePart part);

        /// <summary>
        /// 生成数值列 Math 函数的方言调用文本，Pow 为双参调用且指数占位参数含前缀，其余函数的指数参数为 null。
        /// </summary>
        string GetMathFunction(MathFunction function, string quotedColumn, string exponentParameter);

        /// <summary>
        /// 生成字符串列的长度提取函数。
        /// </summary>
        string GetStringLengthFunction(string quotedColumn);
    }
}
