namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 数据库列值为 NULL 时，如何给实体属性赋值的处理方式。
    /// </summary>
    public enum DbNullHandling
    {
        /// <summary>
        /// 默认行为，根据属性类型自动选择处理方式。
        /// <para>非可空值类型：不检查 NULL 直接读取，行为同 <see cref="ProviderException"/>；</para>
        /// <para>可空类型与引用类型：行为同 <see cref="SkipAssignment"/>。</para>
        /// </summary>
        Default = 0,

        /// <summary>
        /// 数据库列值为 NULL 时抛出 <see cref="InvalidCastException"/>，无论属性类型是否为可空类型。
        /// </summary>
        ThrowException = 1,

        /// <summary>
        /// 数据库列值为 NULL 时跳过赋值，保持属性的初始值；属性无初始化器时初始值即 default(T)（数值 0、引用 null）。
        /// <para>初始值为实体构造时属性初始化器等预设的任意值（如 <c>= 5</c>、<c>new List&lt;T&gt;()</c>）。</para>
        /// </summary>
        SkipAssignment = 2,

        /// <summary>
        /// 不检查数据库列值是否为 NULL （不调用 IsDBNull），NULL 的处置由列值的读取方式决定。
        /// <para>仅适用于带 NOT NULL 约束的非可空值类型列（此类列的默认行为与此相同，无需显式声明）；
        /// 可空类型与引用类型声明时退化为 <see cref="SkipAssignment"/> 行为（NULL 是其合法值）。</para>
        /// <para>数据库列值为 NULL 时的处置：类型化 getter 直读（GetInt32/GetString 等强类型读取方法）由提供程序抛原生异常；
        /// 经 GetValue 读取则提供程序恒不抛，带转换器的列由转换器实现决定 DBNull 的处置（映射哨兵值或抛业务异常），
        /// 枚举/<see cref="DateTimeOffset"/>/<see cref="TimeSpan"/> 等经框架转换层读取，NULL 时抛框架的 <see cref="InvalidCastException"/>。</para>
        /// </summary>
        ProviderException = 3,
    }
}
