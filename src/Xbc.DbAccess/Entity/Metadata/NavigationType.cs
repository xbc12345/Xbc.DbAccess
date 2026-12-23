namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 导航关系类型。
    /// </summary>
    internal enum NavigationType
    {
        /// <summary>
        /// 1:1 引用，本方持有对方实体引用。
        /// </summary>
        OneToOne,

        /// <summary>
        /// 1:N 集合，本方持有对方实体集合。
        /// </summary>
        OneToMany,
    }
}
