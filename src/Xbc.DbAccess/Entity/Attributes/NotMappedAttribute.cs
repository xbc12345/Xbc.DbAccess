namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 非映射特性，标记属性不参与列映射与导航关系。符合主键/列命名约定的属性也可标记此特性显式忽略（如计算属性）。
    /// <para>注意：不能与 <see cref="ColumnAttribute"/>、<see cref="PrimaryKeyAttribute"/> 或 <see cref="NavigationAttribute"/> 同时标记，
    /// 否则在构建元数据时抛出 <see cref="InvalidOperationException"/>。</para>
    /// </summary>
    [AttributeUsage(AttributeTargets.Property, Inherited = false, AllowMultiple = false)]
    public sealed class NotMappedAttribute : Attribute
    {
    }
}
