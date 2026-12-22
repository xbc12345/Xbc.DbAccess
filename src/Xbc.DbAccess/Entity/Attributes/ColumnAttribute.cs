using System.Data;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 列映射特性，配置属性对应的数据库列名、数据库类型、类型转换器、DBNull 处理、自增列、乐观并发令牌、枚举/JSON 存储等。
    /// <para>注意：不能与 <see cref="PrimaryKeyAttribute"/>、<see cref="NavigationAttribute"/> 或 <see cref="NotMappedAttribute"/> 同时标记，
    /// 否则在构建元数据时抛出 <see cref="InvalidOperationException"/>。</para>
    /// </summary>
    [AttributeUsage(AttributeTargets.Property, Inherited = false, AllowMultiple = false)]
    public sealed class ColumnAttribute : Attribute
    {
        /// <summary>
        /// 列名，未指定时默认使用属性名。
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// 是否为自增列，仅支持 int/long/uint/ulong（数据库自增的 32/64 位整数），默认值为 false。
        /// </summary>
        public bool IsIdentity { get; set; }

        /// <summary>
        /// 是否为乐观并发令牌列，令牌列的类型必须为 <see cref="byte"/>[]（映射 varbinary(16)/BLOB 等二进制列），默认值为 false。
        /// <para>插入时生成初始 Guid 字节，更新/删除时在 WHERE 中附带令牌等值条件做并发校验，成功后自动生成并回填新令牌，令牌不匹配或目标行不存在时抛 <see cref="DbConcurrencyException"/>。</para>
        /// <para>条件更新与 Upsert 不校验令牌、但会换发新令牌（条件更新不回填实体）；条件删除不校验也不换发。</para>
        /// </summary>
        public bool IsConcurrencyToken { get; set; }

        /// <summary>
        /// 表示数据库值为 NULL 时，如何给实体属性赋值的处理方式，默认值为 <see cref="DbNullHandling.Default"/>。
        /// </summary>
        public DbNullHandling DbNullHandling { get; set; } = DbNullHandling.Default;

        /// <summary>
        /// 列的数据库类型，仅接受 <see cref="System.Data.DbType"/> 枚举成员，默认值为 null（表示未指定，按属性类型推断）。
        /// 非法赋值在构建元数据时抛 <see cref="InvalidOperationException"/>。
        /// <para>配置后写路径与谓词参数按此类型绑定（如 string 列指定 <see cref="DbType.AnsiString"/> 避免 varchar 隐式转换），查询映射不受影响。</para>
        /// </summary>
        public object DbType { get; set; }

        /// <summary>
        /// 自定义属性值与数据库存储值之间的双向转换器类型，用于属性类型无法直接映射到列类型或需自定义持久化形态的场景（如加密、编码等）。
        /// <para>转换器类型必须实现与属性类型匹配的闭式 <see cref="IDbValueConverter{T}"/> 接口并具有公共无参构造函数
        /// （T 为属性类型，可空属性兼容 T 为基础类型，两种形态同时实现时精确匹配优先）。</para>
        /// <para>谓词语义：值域谓词（等值/比较/IN/LIKE 等）的比较值经转换链与存储值同域比较，
        /// 计数域谓词（Length/日期部分等）的比较值原样绑定、SQL 函数作用于存储值；谓词语义一致性由转换器实现方保证。</para>
        /// </summary>
        public Type ConverterType { get; set; }

        /// <summary>
        /// 枚举列以名称字符串存储（写入枚举名称，读取按名称解析、忽略大小写），默认值为 false（存底层整数）。
        /// <para>仅枚举类型列（含可空枚举）可启用，不能与 <see cref="IsJson"/> 或 <see cref="ConverterType"/> 同时使用。</para>
        /// </summary>
        public bool EnumAsString { get; set; }

        /// <summary>
        /// 列以 JSON 文本存储复杂类型属性，属性必须是引用类型（string/byte[] 等可直接映射列的类型除外），默认值为 false。
        /// <para>写入经 System.Text.Json 序列化的字符串，读取按属性类型反序列化；列的数据库类型应为文本类型（如 TEXT/NVARCHAR），
        /// 不能与 <see cref="EnumAsString"/> 或 <see cref="ConverterType"/> 同时使用，也不支持参与 WHERE 条件。</para>
        /// </summary>
        public bool IsJson { get; set; }

        /// <summary>
        /// 初始化列映射特性，使用属性名作为列名。
        /// </summary>
        public ColumnAttribute()
        {
        }

        /// <summary>
        /// 使用指定的列名初始化列映射特性。
        /// </summary>
        /// <param name="name">列名。</param>
        public ColumnAttribute(string name)
        {
            Guard.ThrowIfNullOrWhiteSpace(name, nameof(name));
            Name = name;
        }
    }
}
