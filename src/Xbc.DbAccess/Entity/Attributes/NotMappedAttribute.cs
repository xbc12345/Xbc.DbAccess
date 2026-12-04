namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 标记属性不参与数据库列映射与导航关系。
    /// <para>优先于命名约定：符合主键/列命名规则的属性也可显式忽略，适用于计算属性、只读展示属性等。</para>
    /// <para>注意：不能与 <see cref="ColumnAttribute"/>、<see cref="PrimaryKeyAttribute"/> 或 <see cref="NavigationAttribute"/> 同时标记，
    /// 否则在构建元数据时抛出 <see cref="InvalidOperationException"/>。</para>
    /// </summary>
    [AttributeUsage(AttributeTargets.Property, Inherited = false, AllowMultiple = false)]
    public sealed class NotMappedAttribute : Attribute
    {
    }
}
