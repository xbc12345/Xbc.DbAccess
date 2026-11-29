namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 投影查询接口：Select 之后的终结执行层（单列为列值类型，多列为匿名类型实例）。
    /// <para>构建已结束，仅提供取数方法；Select 前已设置的排序与 Skip/Take 窗口在执行时生效。</para>
    /// </summary>
    /// <typeparam name="TResult">投影结果类型：单列为属性类型，多列为匿名类型。</typeparam>
    public interface IProjectedEntityQuery<TResult>
    {
        /// <summary>异步取投影的第一行，无行时抛 <see cref="InvalidOperationException"/>。</summary>
        Task<TResult> FirstAsync(CancellationToken cancellationToken = default);

        /// <summary>异步取投影的第一行，无行时返回 default。</summary>
        Task<TResult> FirstOrDefaultAsync(CancellationToken cancellationToken = default);

        /// <summary>异步取投影的唯一一行，无行或存在多行时抛 <see cref="InvalidOperationException"/>（窗口已截断时以截断结果为准）。</summary>
        Task<TResult> SingleAsync(CancellationToken cancellationToken = default);

        /// <summary>异步取投影的唯一一行，无行时返回 default，存在多行时抛 <see cref="InvalidOperationException"/>。</summary>
        Task<TResult> SingleOrDefaultAsync(CancellationToken cancellationToken = default);

        /// <summary>异步执行投影查询，返回投影实例列表（各列值转换与实体赋值一致）。</summary>
        Task<List<TResult>> ToListAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 去重：DISTINCT 作用于投影列集整体（组合去重，与 EF Core 的 Distinct 口径一致），复制式派生（幂等，重复调用同态实例）。
        /// <para>列集锚定按链上调用位置分两种形态：Select 之后调用（本方法，列集 = Select 项）时 DISTINCT 作用于客户端所见行集
        /// （外层裁剪前缀）；Select 之前在实体查询上调用的 DISTINCT（列集 = 全列）随 Select 传入执行器，DISTINCT 作用于源行集
        /// （语义 = 全列去重 → 取页 → 投影）。两种形态接线点跟随列集锚定，不相互偷换。</para>
        /// <para>窗口态（Skip/Take 已设置）后调用抛 <see cref="InvalidOperationException"/>（消歧守卫，唯一合法顺序为
        /// 先 Distinct 后 Skip/Take）；分组投影（GroupBy 链的 Select 终结）豁免该守卫——键列在分组层恒唯一，
        /// DISTINCT 只有组页后的裁剪外层才有真实折叠作用，位置天然唯一。排序与 DISTINCT 正交，任意顺序合法；
        /// DISTINCT 下外层排序引用未投影列时交数据库报错（不守卫）。详见设计文档 12-DistinctDesign.md。</para>
        /// </summary>
        /// <returns>带去重状态的新查询实例（不可变构建器，原实例不变）。</returns>
        IProjectedEntityQuery<TResult> Distinct();
    }
}
