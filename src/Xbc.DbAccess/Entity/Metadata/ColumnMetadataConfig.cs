using System.Data;
using System.Reflection;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 列的声明配置载体。
    /// </summary>
    internal sealed class ColumnMetadataConfig
    {
        /// <summary>
        /// 声明配置来源，属性无映射手段时按来源决定报错或静默跳过（默认显式来源，测试等直接构造场景视为显式声明）。
        /// </summary>
        public ColumnConfigSource Source { get; set; }

        public PropertyInfo PropertyInfo { get; set; }
        public string ColumnName { get; set; }
        public bool IsPrimaryKey { get; set; }
        public bool IsIdentity { get; set; }
        public bool IsConcurrencyToken { get; set; }
        public DbNullHandling DbNullHandling { get; set; }
        public DbType? DbType { get; set; }
        public Type ConverterType { get; set; }
        public bool EnumAsString { get; set; }
        public bool IsJson { get; set; }
    }
}
