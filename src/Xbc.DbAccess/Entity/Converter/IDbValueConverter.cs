namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 数据库值转换器接口，用于自定义数据库值与实体属性类型之间的双向转换。
    /// <para>通过 [Column(ConverterType)] 指定为列转换器时，实现必须为与属性类型匹配的闭式 IDbValueConverter&lt;T&gt; 且必须具有无参构造函数
    /// （T 为属性类型，可空属性兼容 T 为基础类型，两种形态同时实现时精确匹配优先），未满足时在构建实体元数据时抛出异常。</para>
    /// <para>实现会以单例形式被多线程共享调用（元数据构建期创建一次实例，读写路径固化同一实例），
    /// 实现须无状态或自行保证线程安全，带内部可变状态的实现（如内部缓存、计数器）会产生并发竞态。</para>
    /// </summary>
    /// <typeparam name="T">目标属性类型。</typeparam>
    public interface IDbValueConverter<T>
    {
        /// <summary>
        /// 将数据库值转换为属性值（读取时）。
        /// </summary>
        /// <param name="dbValue">数据库值。非可空值类型列声明 <see cref="DbNullHandling.Default"/>/
        /// <see cref="DbNullHandling.ProviderException"/>（不检查 NULL）时，NULL 会以 <see cref="DBNull.Value"/>
        /// 到达，实现需自行处理（返回默认值或抛出带上下文的异常）。</param>
        T ConvertFrom(object dbValue);

        /// <summary>
        /// 将属性值转换为数据库值（写入时）。
        /// </summary>
        /// <param name="value">属性值。null 由框架统一映射为 <see cref="DBNull"/>，不会到达本方法。</param>
        object ConvertTo(T value);
    }
}
