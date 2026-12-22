using System.Data;
using System.Reflection;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 列的声明配置载体。
    /// </summary>
    internal sealed class ColumnMetadataConfig
    {
        public ColumnMetadataConfigSource Source { get; set; }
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
