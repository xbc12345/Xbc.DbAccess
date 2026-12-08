namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 导航关系形态：1:1 引用 / 1:N 集合。
    /// </summary>
    internal enum NavigationType
    {
        /// <summary>
        /// 1:1 引用：本方持有一个对方实体的引用。
        /// </summary>
        OneToOne,

        /// <summary>
        /// 1:N 集合：本方持有对方实体的集合。
        /// <para>不支持多对多：如需表达，请通过中间实体加两个 1:N 导航属性显式建模。</para>
        /// </summary>
        OneToMany,
    }
}
