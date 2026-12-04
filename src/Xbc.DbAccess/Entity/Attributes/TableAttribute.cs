namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 表特性，指定实体类对应的数据库表名与架构名，未标记此特性时默认使用实体类名的复数形式作为表名。
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
    public sealed class TableAttribute : Attribute
    {
        /// <summary>
        /// 表名。
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// 架构名（例如 "dbo" 或 "public"），未指定时不带架构前缀，按数据库默认架构解析。
        /// </summary>
        public string Schema { get; set; }

        /// <summary>
        /// 使用指定表名初始化表特性。
        /// </summary>
        /// <param name="name">表名。</param>
        public TableAttribute(string name)
        {
            Guard.ThrowIfNullOrWhiteSpace(name, nameof(name));
            Name = name;
        }
    }
}
