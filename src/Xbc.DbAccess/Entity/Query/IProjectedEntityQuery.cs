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
        /// 去重：DISTINCT 作用于投影列集整体（与 EF Core 的 Distinct 一致），无参方法，返回新查询实例，原实例不变。
        /// <para>已调用 Skip/Take 之后再调用会抛 <see cref="InvalidOperationException"/>，请改为先 Distinct 再 Skip/Take。</para>
        /// <para>分组投影（GroupBy 链的 Select 终结）不受此限制：键列在分组结果里不会重复，去重发生在取组页之后。</para>
        /// <para>DISTINCT 下排序引用未投影的列时交数据库报错。</para>
        /// </summary>
        /// <remarks>
        /// <para>按调用位置分两种语义：</para>
        /// <list type="bullet">
        /// <item><b>Select 之后调用</b>：对投影结果去重（去重后返回给调用方的行）。</item>
        /// <item><b>实体查询先 Distinct 再 Select</b>：对源查询全列去重（先去重、后取页、再投影）。</item>
        /// </list>
        /// </remarks>
        IProjectedEntityQuery<TResult> Distinct();
    }
}
