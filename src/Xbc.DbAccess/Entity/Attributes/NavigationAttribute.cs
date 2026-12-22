namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 导航特性，标记实体间的关联属性（1:N 集合与 1:1 引用）。
    /// <para>1:N 集合的属性类型为 <see cref="List{T}"/> 或可接受其赋值的泛型接口（如 <see cref="IList{T}"/>、<see cref="ICollection{T}"/>），本方持有多个对方实体（如 <c>Customer.Orders</c>）；
    /// 1:1 引用的属性类型为单个实体类，本方持有一个对方实体引用。</para>
    /// <para>不支持多对多，需要时可通过中间实体与两个 1:N 导航属性表达。</para>
    /// <para>注意：不能与 <see cref="PrimaryKeyAttribute"/>、<see cref="ColumnAttribute"/> 或 <see cref="NotMappedAttribute"/> 同时标记，
    /// 否则在构建元数据时抛出 <see cref="InvalidOperationException"/>。</para>
    /// </summary>
    [AttributeUsage(AttributeTargets.Property, Inherited = false, AllowMultiple = false)]
    public sealed class NavigationAttribute : Attribute
    {
        /// <summary>
        /// 本方实体中的键属性名，为空时按约定推断，显式指定时可为任意列。
        /// <para>1:N 集合为本方主键（如 Customer.Id），1:1 引用为 "{导航属性名}Id" 外键。</para>
        /// <para>1:1 指定为本方主键时按共享主键模式处理，双方共用同一主键值，本方主键已有值时写路径回填对方主键。</para>
        /// </summary>
        public string ThisKey { get; set; }

        /// <summary>
        /// 对方实体中的键属性名，为空时按约定推断，显式指定时可为任意列。
        /// <para>1:N 集合为 "{本方类型名}Id" 外键，1:1 引用为对方主键。</para>
        /// </summary>
        public string OtherKey { get; set; }
    }
}
