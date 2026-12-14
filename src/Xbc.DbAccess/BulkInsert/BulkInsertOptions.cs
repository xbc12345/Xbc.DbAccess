namespace Xbc.DbAccess
{
    /// <summary>
    /// 批量插入操作选项。
    /// </summary>
    public sealed class BulkInsertOptions
    {
        /// <summary>
        /// 分批写入时每批的行数，默认值为 null，使用提供程序默认值（通常表示不分批）。
        /// <para>部分提供程序可能不支持此选项，忽略此选项。</para>
        /// </summary>
        public int? BatchSize { get; set; }

        /// <summary>
        /// 命令超时时间（秒），默认值为 null，使用提供程序默认值。
        /// <para>部分提供程序可能不支持此选项，忽略此选项。</para>
        /// </summary>
        public int? CommandTimeout { get; set; }
    }
}
