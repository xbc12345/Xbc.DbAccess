using System.Data;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 主键映射特性，标记属性为主键列，可配置列名、自增列与数据库类型。
    /// <para>属性名为 "Id" 或 "{类名}Id"（不区分大小写）的属性自动识别为主键，无需标记此特性；
    /// 如需配置自增列或数据库类型则须显式标记。</para>
    /// <para>注意：不能与 <see cref="ColumnAttribute"/>、<see cref="NavigationAttribute"/> 或 <see cref="NotMappedAttribute"/> 同时标记，
    /// 否则在构建元数据时抛出 <see cref="InvalidOperationException"/>。</para>
    /// </summary>
    [AttributeUsage(AttributeTargets.Property, Inherited = false, AllowMultiple = false)]
    public sealed class PrimaryKeyAttribute : Attribute
    {
        /// <summary>
        /// 主键列名，未指定时默认使用属性名。
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// 是否为自增列，仅支持 int/long/uint/ulong（数据库自增的 32/64 位整数），默认值为 false。
        /// </summary>
        public bool IsIdentity { get; set; }

        /// <summary>
        /// 主键列的数据库类型，仅接受 <see cref="System.Data.DbType"/> 枚举成员，默认值为 null（表示未指定，按属性类型推断）。
        /// 非法赋值在构建元数据时抛 <see cref="InvalidOperationException"/>。
        /// <para>string/Guid 主键可借此指定参数类型（如 <see cref="DbType.AnsiString"/> 避免 varchar 隐式转换），写路径与谓词参数按此绑定，查询映射不受影响。</para>
        /// </summary>
        public object DbType { get; set; }

        /// <summary>
        /// 初始化主键映射特性。
        /// </summary>
        public PrimaryKeyAttribute()
        {
        }

        /// <summary>
        /// 使用指定的列名初始化主键映射特性。
        /// </summary>
        /// <param name="name">列名。</param>
        public PrimaryKeyAttribute(string name)
        {
            Guard.ThrowIfNullOrWhiteSpace(name, nameof(name));
            Name = name;
        }
    }
}
