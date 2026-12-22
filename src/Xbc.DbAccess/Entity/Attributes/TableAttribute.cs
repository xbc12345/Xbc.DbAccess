namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 表映射特性，指定实体对应的表名与架构名，未指定表名时默认使用实体类名的复数形式。
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
    public sealed class TableAttribute : Attribute
    {
        /// <summary>
        /// 表名。
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// 架构名（如 "dbo" 或 "public"），未指定时不带架构前缀，按数据库默认架构解析。
        /// </summary>
        public string Schema { get; set; }

        /// <summary>
        /// 初始化表映射特性。
        /// </summary>
        public TableAttribute()
        {
        }

        /// <summary>
        /// 使用指定的表名初始化表映射特性。
        /// </summary>
        /// <param name="name">表名。</param>
        public TableAttribute(string name)
        {
            Guard.ThrowIfNullOrWhiteSpace(name, nameof(name));
            Name = name;
        }
    }
}
