namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 数据库值转换器接口，用于自定义数据库值与实体属性类型之间的双向转换。
    /// <para>实现须为与属性类型匹配的闭式 IDbValueConverter&lt;T&gt; 并具有无参构造函数（可空属性兼容 T 为基础类型），未满足时在构建实体元数据时抛出异常。</para>
    /// <para>实现以单例形式被多线程共享调用，须无状态或自行保证线程安全。</para>
    /// </summary>
    /// <typeparam name="T">属性类型。</typeparam>
    public interface IDbValueConverter<T>
    {
        /// <summary>
        /// 将数据库值转换为属性值（读取时）。
        /// <para>列实际策略为 <see cref="DbNullHandling.ProviderException"/>（不检查 NULL）时，NULL 会以 <see cref="DBNull.Value"/> 到达，实现需自行处理。</para>
        /// </summary>
        /// <param name="dbValue">数据库值。</param>
        T ConvertFrom(object dbValue);

        /// <summary>
        /// 将属性值转换为数据库值（写入时）。
        /// <para>null 由框架统一映射为 <see cref="DBNull.Value"/>，不会到达本方法。</para>
        /// </summary>
        /// <param name="value">属性值。</param>
        object ConvertTo(T value);
    }
}
