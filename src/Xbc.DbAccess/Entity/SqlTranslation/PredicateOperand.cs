using System.Data.Common;
using Xbc.DbAccess.Common;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 谓词操作数（比较两侧列侧表达式的翻译产物）：SQL 文本为列的方言引用、SQL 函数包裹的列
    ///（字符串变换/长度/日期部分/Math/COALESCE）或聚合片段（SUM([Amount])、COUNT(*)）。
    /// <para>承载操作数 SQL 文本与源列元数据，列对列直拼与值侧参数化的共享载体
    ///（WHERE 为实体列及函数包裹形态、HAVING 为分组键列与分组聚合）。</para>
    /// <para>参数名基名不作为独立载荷：有源列形态由 <see cref="CreateParameter"/> 从列名推导，
    /// 无源列形态（COUNT 类聚合）的基名随聚合片段诞生并经 <see cref="ForAggregate"/> 显式携带，操作数层不推断。</para>
    /// <para>计数域形态（长度/日期部分数值/Math 包裹）经 <see cref="ForRawColumn"/> 构造：比较值是属性域派生的计数
    ///（长度、年份等）而非属性域值，参数化原样绑定不经列转换链（转换器面向属性域值，计数经转换链会被错误变换）。</para>
    /// </summary>
    internal sealed class PredicateOperand
    {
        /// <summary>无源列形态（COUNT 类聚合）的参数名基名，随聚合片段构造时显式携带；有源列形态为 null（参数名取列名）。</summary>
        private readonly string aggregateBaseName;

        /// <summary>计数域形态：值原样绑定（不经列转换链，DbType 交提供程序推断）。</summary>
        private readonly bool bindRaw;

        /// <summary>操作数 SQL 文本（列的方言引用、SQL 函数包裹的列或聚合片段，如 [Age]、LOWER([Name])、SUM([Amount])）。</summary>
        public string Sql { get; }

        /// <summary>源列元数据（值转换复用列配置）；COUNT 类聚合为 null（参数名基名随片段携带）。</summary>
        public ColumnMetadata Column { get; }

        private PredicateOperand(string sql, ColumnMetadata column, string aggregateBaseName, bool bindRaw = false)
        {
            Sql = sql;
            Column = column;
            this.aggregateBaseName = aggregateBaseName;
            this.bindRaw = bindRaw;
        }

        /// <summary>
        /// 构造列操作数（SQL 文本与源列配对的约定单点）：直连列与属性域函数包裹形态（字符串变换/COALESCE/日期截断）共用，
        /// 参数名基名取列名，值侧经列转换链与存储值同域；聚合产物经 <see cref="ForAggregate"/> 构造。
        /// </summary>
        /// <param name="column">源列元数据。</param>
        /// <param name="sql">操作数 SQL 文本（列的方言引用或函数包裹片段）。</param>
        /// <returns>列操作数。</returns>
        public static PredicateOperand ForColumn(ColumnMetadata column, string sql)
        {
            return new PredicateOperand(sql, column, null);
        }

        /// <summary>
        /// 构造计数域列操作数（长度/日期部分数值/Math 包裹）：SQL 文本与源列配对同 <see cref="ForColumn"/>，
        /// 差异在值侧参数化：比较值为属性域派生的计数而非属性域值，原样绑定不经列转换链（DbType 交提供程序推断）。
        /// </summary>
        /// <param name="column">源列元数据。</param>
        /// <param name="sql">操作数 SQL 文本（函数包裹片段）。</param>
        /// <returns>计数域列操作数。</returns>
        public static PredicateOperand ForRawColumn(ColumnMetadata column, string sql)
        {
            return new PredicateOperand(sql, column, null, bindRaw: true);
        }

        /// <summary>
        /// 构造聚合操作数（HAVING 语境）：有源列片段（Sum/Average/Max/Min）参数名取列名，基名传 null；
        /// 无源列片段（COUNT 类聚合）的基名（Count）随片段诞生并显式携带。
        /// </summary>
        /// <param name="sql">聚合片段 SQL 文本。</param>
        /// <param name="column">聚合源列元数据；COUNT 类为 null。</param>
        /// <param name="aggregateBaseName">无源列片段的参数名基名；有源列片段传 null。</param>
        /// <returns>聚合操作数。</returns>
        public static PredicateOperand ForAggregate(string sql, ColumnMetadata column, string aggregateBaseName)
        {
            return new PredicateOperand(sql, column, aggregateBaseName);
        }

        /// <summary>
        /// 将值按本操作数参数化：有源列时委托 ColumnMetadata 的分配器重载（参数名取列名，值经列转换链转换并按列 DbType 绑定），
        /// 计数域形态值经 <see cref="ColumnMetadata.CreateParameterForDbValue(IDbParameterBuilder, ParameterNameAllocator, object)"/> 
        /// 原样绑定（不经转换链，DbType 按值与列声明类型判定），无源列（COUNT 类聚合）时值原样交提供程序推断、参数名取随片段携带的基名。
        /// </summary>
        /// <param name="parameterBuilder">参数构建器。</param>
        /// <param name="parameterNameAllocator">参数名分配器。</param>
        /// <param name="value">属性域值（计数域形态为计数值）。</param>
        /// <returns>构建完成的参数（调用方负责加入参数清单并引用其 ParameterName）。</returns>
        public DbParameter CreateParameter(
            IDbParameterBuilder parameterBuilder,
            ParameterNameAllocator parameterNameAllocator,
            object value)
        {
            if (Column != null)
            {
                if (bindRaw)
                    return Column.CreateParameterForDbValue(parameterBuilder, parameterNameAllocator, value);

                return Column.CreateParameterForProperty(parameterBuilder, parameterNameAllocator, value);
            }

            return parameterBuilder.CreateParameter(parameterNameAllocator.Allocate(aggregateBaseName), value);
        }
    }
}
