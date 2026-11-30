namespace Xbc.DbAccess
{
    /// <summary>
    /// SQL 方言接口，定义数据库特定的 SQL 语法。
    /// </summary>
    public interface ISqlDialect
    {
        /// <summary>
        /// 单条 SQL 语句允许的最大参数数量（SQL Server 2100、MySQL 65535、PostgreSQL 32767、SQLite 999、Oracle 1000），
        /// 批量写入与 IN 条件的批次大小按此上限计算。
        /// </summary>
        int MaxParameterCount { get; }

        /// <summary>
        /// 无 FROM 子句的纯量 SELECT（如 <c>SELECT 1</c>）需要追加的 FROM 子句。
        /// Oracle 23c 前要求 SELECT 显式指定表来源，返回 " FROM DUAL"；无此限制的方言返回 null。
        /// </summary>
        string ScalarSelectFromClause { get; }

        /// <summary>
        /// 会话状态重置命令：连接归还连接池时执行（单条命令，多语句以分号批合并为单往返），将会话恢复到"干净"状态后再入池复用，
        /// 对标 SQL Server 内置连接池的 <c>sp_reset_connection</c>。
        /// <para>SQL Server 返回 <c>sp_reset_connection</c>（临时表、SET 选项、残留事务等一次性复位）；
        /// PostgreSQL 返回 <c>DISCARD ALL</c>；MySQL 返回 ROLLBACK + 字符集/会话变量复位的分号批（协议级 COM_RESET_CONNECTION 无 SQL 形态）；
        /// 无会话残留风险或无等价机制的方言（Oracle/SQLite）返回 null。</para>
        /// <para>命令执行失败时，连接按失效处理销毁重建。</para>
        /// </summary>
        string SessionStateResetCommand { get; }

        /// <summary>
        /// 引用标识符（表名、列名等）。
        /// </summary>
        /// <param name="identifier">要引用的标识符。</param>
        /// <returns></returns>
        string QuoteIdentifier(string identifier);

        /// <summary>
        /// 引用完整表名。架构为空或方言不支持架构（<see cref="SupportsSchema"/> 为 false）时仅引用表名，否则为"架构.表名"格式。
        /// </summary>
        /// <param name="schema">架构名，可为 null 或空。</param>
        /// <param name="tableName">表名。</param>
        /// <returns></returns>
        string QuoteTableName(string schema, string tableName);

        /// <summary>
        /// 是否支持架构（Schema）。
        /// </summary>
        bool SupportsSchema { get; }

        /// <summary>
        /// 保存点 SQL 生成协议（嵌套子事务的降级协议）：纯 SQL 片段生成的同层子协议，挂载于主方言。
        /// 各方言恒返回实例；是否支持保存点由 <see cref="ISavepointSqlDialect"/> 声明。
        /// </summary>
        ISavepointSqlDialect Savepoint { get; }

        /// <summary>
        /// 自增取回协议方言（INSERT 语句自增 ID 的取回方式探测与取回 SQL 生成）：
        /// 纯 SQL 片段生成的同层子协议，与 <see cref="Savepoint"/> 同方式挂载（独立无状态单例）。
        /// 各方言恒返回实例。
        /// </summary>
        IInsertIdentityDialect InsertIdentity { get; }

        /// <summary>
        /// 是否支持 SQL 标准的 OFFSET/FETCH 分页语法，按引擎版本判定（如 SQL Server 2012+/Oracle 12c+）。
        /// <para>版本未知时返回 false，降级为 ROW_NUMBER 兼容语法；LIMIT/OFFSET 方言（MySQL/PostgreSQL/SQLite）返回 false 并重写分页构建。</para>
        /// </summary>
        /// <param name="serverInfo">数据库服务器版本信息，可能为 null 或版本未解析。</param>
        /// <returns>支持返回 true。</returns>
        bool SupportsOffsetFetch(DbServerInfo serverInfo);

        /// <summary>
        /// 单条多值 INSERT 语句（<c>INSERT INTO T (...) VALUES (...), (...)</c>）允许的最大行数。
        /// <para>SQL Server 为 1000 行；Oracle 23c 前不支持多值 VALUES，返回 1 退化为单行插入；无行数限制返回 <see cref="int.MaxValue"/>。</para>
        /// </summary>
        int MaxRowsPerInsertValues { get; }

        /// <summary>
        /// 批量插入是否优先使用"事务内逐条插入 + 命令复用"而非多值 INSERT。
        /// <para>进程内嵌入式引擎（如 SQLite）多值 INSERT 的语句准备开销高于逐条复用执行，返回 true；
        /// 网络型数据库多值 INSERT 可摊薄往返，返回 false。</para>
        /// <para>仅影响执行策略与批次划分，不影响 SQL 生成与结果。</para>
        /// </summary>
        bool PreferRowByRowBatchInsert { get; }

        /// <summary>
        /// 生成数值列的 AVG 聚合函数调用文本，默认 <c>AVG({quotedColumn})</c>。
        /// <para>SQL Server 的 AVG 继承参数整数类型（AVG(int) 返回 int），重写为 <c>AVG(CAST(... AS DECIMAL(38,6)))</c> 以保持各方言结果语义一致。</para>
        /// </summary>
        /// <param name="quotedColumn">已引用的列名（经 <see cref="QuoteIdentifier"/> 处理）。</param>
        /// <returns>AVG 聚合函数调用文本。</returns>
        string GetAverageFunction(string quotedColumn);

        /// <summary>
        /// 数据库是否把零长度字符串当作 NULL 处理。Oracle 中 <c>''</c> 即 <c>NULL</c>（无法存储空串），返回 true；其余方言返回 false。
        /// </summary>
        bool TreatsEmptyStringAsNull { get; }

        /// <summary>
        /// LIKE 模式的通配符字符集，如 <c>"%_"</c>；SQL Server 为 <c>"%_["</c>（方括号字符类也是通配符）。
        /// <para>翻译器对匹配值中的转义符 '!' 与此字符集逐一转义，其余字符按字面匹配。</para>
        /// <para>只声明真实通配符：Oracle 等方言的转义符后仅允许通配符或转义符自身（ORA-01424），多余的转义反而执行失败。</para>
        /// </summary>
        string LikeWildcardCharacters { get; }

        /// <summary>
        /// 生成日期列的日期部分提取函数调用文本（如 <c>YEAR(col)</c>、<c>EXTRACT(YEAR FROM col)</c>、SQLite 的 <c>strftime</c>）。
        /// <see cref="Xbc.DbAccess.DatePart.Date"/> 为截断到零时刻（<c>CAST(col AS DATE)</c> 等）。
        /// </summary>
        /// <param name="quotedColumn">已引用的列名（经 <see cref="QuoteIdentifier"/> 处理）。</param>
        /// <param name="part">日期部分种类。</param>
        /// <returns>日期部分提取函数调用文本。</returns>
        string GetDatePartFunction(string quotedColumn, DatePart part);

        /// <summary>
        /// 生成数值列 Math 函数的方言调用文本（<c>ABS/FLOOR/CEILING/SQRT/SIGN/POWER</c>），对应
        /// <see cref="Math"/> 的 Abs/Floor/Ceiling/Sqrt/Sign/Pow 静态调用（各方言同语义，仅拼写差异）。
        /// <para>单参函数为 <c>name(col)</c>，Pow 为 <c>name(col, exponentParameter)</c>，指数参数占位名由翻译器生成传入（参数化、永不内联）。</para>
        /// </summary>
        /// <param name="function">Math 函数种类。</param>
        /// <param name="quotedColumn">已引用的列名（经 <see cref="QuoteIdentifier"/> 处理）。</param>
        /// <param name="exponentParameter">Pow 的指数参数占位名（含前缀）；其余函数传 null。</param>
        /// <returns>Math 函数调用文本。</returns>
        string GetMathFunction(MathFunction function, string quotedColumn, string exponentParameter);

        /// <summary>
        /// 生成字符串列长度提取函数（对应 C# <c>string.Length</c>），默认 <c>LENGTH({quotedColumn})</c>。
        /// <para>SQL Server 无 LENGTH 函数，重写为 <c>LEN</c>（已知边缘差异：LEN 会去除尾随空格，C# Length 不去）。</para>
        /// </summary>
        /// <param name="quotedColumn">已引用的列名（经 <see cref="QuoteIdentifier"/> 处理）。</param>
        /// <returns>长度函数调用文本。</returns>
        string GetStringLengthFunction(string quotedColumn);
    }
}
