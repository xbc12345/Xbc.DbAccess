namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 列声明配置来源，属性无映射手段时显式声明报错、隐式候选列静默跳过。
    /// </summary>
    internal enum ColumnMetadataConfigSource
    {
        /// <summary>
        /// 显式声明（已标记 [Column] 或 [PrimaryKey]，或经主键命名约定识别）。
        /// </summary>
        Explicit,

        /// <summary>
        /// 隐式约定候选（未标记 [Column] 的非主键属性，无映射手段时静默跳过）。
        /// </summary>
        Implicit,
    }
}
