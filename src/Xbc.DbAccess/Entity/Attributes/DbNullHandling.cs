using System.Data.Common;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 数据库值为 NULL（DBNull.Value）时给实体属性赋值的处理方式。
    /// </summary>
    public enum DbNullHandling
    {
        /// <summary>
        /// 默认行为，根据属性类型自动选择处理方式。
        /// <para>非可空值类型：不检查 NULL 直接读取，行为同 <see cref="ProviderException"/>；</para>
        /// <para>可空类型与引用类型：跳过赋值，行为同 <see cref="SkipAssignment"/>。</para>
        /// </summary>
        Default = 0,

        /// <summary>
        /// 数据库值为 NULL 时抛出 <see cref="InvalidCastException"/>，无论属性类型是否为可空类型。
        /// </summary>
        ThrowException = 1,

        /// <summary>
        /// 数据库值为 NULL 时跳过赋值，保持属性的初始值，属性无初始化器时初始值即 default(T)（数值 0、引用 null）。
        /// </summary>
        SkipAssignment = 2,

        /// <summary>
        /// 不检查数据库值是否为 NULL（不调用 <see cref="DbDataReader.IsDBNull"/>），此为非可空值类型列的默认行为，无需显式声明，可空类型与引用类型显式声明后生效。
        /// <para>NULL 的处置由列值的读取方式决定，类型化读取（如 <see cref="DbDataReader.GetInt32"/>、<see cref="DbDataReader.GetString"/> 等）由提供程序抛原生异常，
        /// 经 GetValue 读取（如转换器列）时提供程序恒不抛，由转换器处理。</para>
        /// </summary>
        ProviderException = 3,
    }
}
