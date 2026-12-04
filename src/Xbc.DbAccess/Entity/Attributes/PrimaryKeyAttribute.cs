using System.Data;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 主键特性，标记属性为主键列，可配置列名、标识列与数据库类型。
    /// <para>约定推断：属性名为 "Id" 或 "{类名}Id"（不区分大小写）的属性自动识别为主键，无需标记此特性；
    /// 约定主键如需配置标识列或数据库类型时则需要显式标记。</para>
    /// <para>注意：不能与 <see cref="ColumnAttribute"/>、<see cref="NavigationAttribute"/> 或 <see cref="NotMappedAttribute"/> 同时标记，
    /// 否则在构建元数据时抛出 <see cref="InvalidOperationException"/>。</para>
    /// </summary>
    [AttributeUsage(AttributeTargets.Property, Inherited = false, AllowMultiple = false)]
    public sealed class PrimaryKeyAttribute : Attribute
    {
        /// <summary>
        /// 列名，未指定时默认使用属性名。
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// 是否为标识列（自增列），属性类型仅支持 int/long/uint/ulong（数据库自增的 32/64 位整数），默认值为 false。
        /// </summary>
        public bool IsIdentity { get; set; }

        /// <summary>
        /// 主键列的数据库类型，仅接受 <see cref="System.Data.DbType"/> 枚举成员；
        /// null（默认）表示未指定，按 .NET 类型推断，非法赋值（字符串、整数等）在构建元数据时抛 <see cref="InvalidOperationException"/>。
        /// <para>string/Guid 主键可借此指定列类型（如 <see cref="DbType.AnsiString"/>，匹配 varchar 列避免隐式转换），用于写路径（插入/更新/删除/查找）生成参数时指定参数类型；
        /// 查询映射按 .NET 类型推断，不受此配置影响。</para>
        /// <para>注意：声明为 object 而非枚举是因为特性实参不支持可空枚举，而非可空枚举的默认值 0 恰为 <see cref="DbType.AnsiString"/>，
        /// object + null 是保留 <c>[PrimaryKey(DbType = DbType.AnsiString)]</c> 枚举书写语法的唯一方案。</para>
        /// </summary>
        public object DbType { get; set; }

        /// <summary>
        /// 初始化主键特性实例。
        /// </summary>
        public PrimaryKeyAttribute()
        {
        }

        /// <summary>
        /// 使用指定列名初始化主键特性。
        /// </summary>
        /// <param name="name">列名。</param>
        public PrimaryKeyAttribute(string name)
        {
            Guard.ThrowIfNullOrWhiteSpace(name, nameof(name));
            Name = name;
        }
    }
}
