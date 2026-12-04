namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 导航属性特性，标记实体间的关联属性（1:N 集合与 1:1 引用，不支持多对多）。
    /// <para>1:N 集合的属性类型为 <see cref="List{T}"/> 或可接受其赋值的泛型接口（如 <see cref="IList{T}"/>、<see cref="ICollection{T}"/>），本方持有多个对方实体（如 <c>Customer.Orders</c>）；
    /// 1:1 引用的属性类型为单个实体类，本方持有一个对方实体引用（如 <c>Order.Customer</c>）。</para>
    /// <para>约定推断：主键端自动取实体主键；外键端按命名推断——1:N 集合为对方实体的 "{本方类型名}Id"（OtherKey），
    /// 1:1 引用为本方实体的 "{导航属性名}Id"（ThisKey）。约定不适用时手动指定，两键可分别指定。</para>
    /// <para>注意：不能与 <see cref="PrimaryKeyAttribute"/>、<see cref="ColumnAttribute"/> 或 <see cref="NotMappedAttribute"/> 同时标记，
    /// 否则在构建元数据时抛出 <see cref="InvalidOperationException"/>。</para>
    /// </summary>
    [AttributeUsage(AttributeTargets.Property, Inherited = false, AllowMultiple = false)]
    public sealed class NavigationAttribute : Attribute
    {
        /// <summary>
        /// 本方实体中的键属性名，为空时按约定推断。
        /// <para>1:N 集合时为本方主键（如 Customer.Id），1:1 引用时为本方外键（如 Order.CustomerId）。</para>
        /// </summary>
        public string ThisKey { get; set; }

        /// <summary>
        /// 对方实体中的键属性名，为空时按约定推断。
        /// <para>1:N 集合时为对方外键（如 Order.CustomerId），1:1 引用时为对方主键（如 Customer.Id）。</para>
        /// </summary>
        public string OtherKey { get; set; }
    }
}
