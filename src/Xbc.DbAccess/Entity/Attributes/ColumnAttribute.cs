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
        /// 是否为标识列（自增列），属性类型仅支持 int/long/uint/ulong（数据库自增的 32/64 位整数，不含可空形式），默认值为 false。
        /// </summary>
        public bool IsIdentity { get; set; }

        /// <summary>
        /// 是否为乐观并发令牌列，令牌列的 CLR 类型必须为 <see cref="byte"/>[]（映射 varbinary(16)/BLOB 等二进制列），默认值为 false。
        /// <para>启用后的行为：插入时由框架生成初始 Guid 字节；进行实体更新或删除操作时在 WHERE 中附带令牌等值条件做乐观并发校验，
        /// 更新成功后自动生成并回填新令牌，令牌不匹配或目标行不存在时抛 <see cref="DbConcurrencyException"/>。</para>
        /// <para>注意：条件更新、条件删除与 Upsert 操作不做令牌校验。</para>
        /// </summary>
        public bool IsConcurrencyToken { get; set; }

        /// <summary>
        /// 数据库列值为 NULL 时，如何给实体属性赋值的处理方式，默认值为 <see cref="DbNullHandling.Default"/>。
        /// </summary>
        public DbNullHandling DbNullHandling { get; set; } = DbNullHandling.Default;

        /// <summary>
        /// 列的数据库类型，仅接受 <see cref="System.Data.DbType"/> 枚举成员；
        /// null（默认）表示未指定，按属性 .NET 类型自动推断，非法赋值（字符串、整数等）在构建元数据时抛 <see cref="InvalidOperationException"/>。
        /// <para>注意：声明为 object 而非枚举是因为特性实参不支持可空枚举，而非可空枚举的默认值 0 恰为 <see cref="DbType.AnsiString"/>，
        /// object + null 是保留 <c>[Column(DbType = DbType.String)]</c> 枚举书写语法的唯一方案。</para>
        /// </summary>
        public object DbType { get; set; }

        /// <summary>
        /// 自定义属性值与数据库存储值之间的双向转换器类型，用于属性类型无法直接映射到列类型或需自定义持久化形态的场景（如加密、编码）。
        /// <para>转换器类型必须实现与属性类型匹配的闭式 <see cref="IDbValueConverter{T}"/> 接口并具有公共无参构造函数
        /// （T 为属性类型，可空属性兼容 T 为基础类型，两种形态同时实现时精确匹配优先）；
        /// 未实现或缺无参构造函数在构建元数据时抛 <see cref="InvalidOperationException"/>。</para>
        /// <para><b>谓词语义</b>：存储值与属性值可能不同，包裹列的谓词语义一致性由转换器实现方保证。
        /// 值域谓词（等值/比较/IN/判空/字符串变换/LIKE）的比较值经转换链与存储值同域比较；
        /// 计数域谓词（Length/日期部分/Math）的数值比较值原样绑定，SQL 函数作用于存储值。</para>
        /// </summary>
        public Type ConverterType { get; set; }

        /// <summary>
        /// 枚举列以名称字符串存储（写入 <see cref="Enum.ToString()"/> 名称，读取按名称解析、忽略大小写），默认值为 false（存底层整数）。
        /// <para>仅枚举类型列（含可空枚举）可启用，不能与 <see cref="IsJson"/> 或 <see cref="ConverterType"/> 同时使用。</para>
        /// </summary>
        public bool EnumAsString { get; set; }

        /// <summary>
        /// 列以 JSON 文本存储复杂类型属性（对象、集合等），属性必须是引用类型（string/byte[] 等可直接映射列的类型除外），默认值为 false。
        /// <para>为 true 时写入序列化（经 System.Text.Json）的字符串，读取则按属性类型反序列化；列的数据库类型应为文本类型（如 TEXT/NVARCHAR），
        /// 不能与 <see cref="EnumAsString"/> 或 <see cref="ConverterType"/> 同时使用，也不支持参与 WHERE 条件。</para>
        /// </summary>
        public bool IsJson { get; set; }

        /// <summary>
        /// 初始化列映射特性实例。
        /// </summary>
        public ColumnAttribute()
        {
        }

        /// <summary>
        /// 使用指定列名初始化列映射特性。
        /// </summary>
        /// <param name="name">列名。</param>
        public ColumnAttribute(string name)
        {
            Guard.ThrowIfNullOrWhiteSpace(name, nameof(name));
            Name = name;
        }
    }
}
