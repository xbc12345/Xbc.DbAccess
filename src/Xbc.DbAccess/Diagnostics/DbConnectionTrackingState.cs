namespace Xbc.DbAccess.Diagnostics
{
    /// <summary>
    /// 连接追踪记录的生命周期状态。
    /// <para>
    /// 沿 Acquired → Active → Recycled → Acquired（复用）循环推进，Released 为终态；中间环节可跳过（如预创建连接未经 Active 直接入池）。
    /// </para>
    /// </summary>
    public enum DbConnectionTrackingState
    {
        /// <summary>
        /// 已借出（首次创建或池内复用），尚未执行命令。
        /// </summary>
        Acquired,

        /// <summary>
        /// 正在执行命令，追踪记录携带该次 SQL。
        /// </summary>
        Active,

        /// <summary>
        /// 已归还入池待复用，非池化连接销毁时直接进入 Released。
        /// </summary>
        Recycled,

        /// <summary>
        /// 终态，连接已物理销毁，追踪记录移除后不再参与泄漏检测。
        /// </summary>
        Released,
    }
}
