namespace Xbc.DbAccess.Entity
{
    /// <content>
    /// 实体版 bulk 插入操作：构建写入上下文与导航同步等实体逻辑，执行部分（事务、原生路径连接解包、回退路径分批）
    /// 委托给 <see cref="DbAccessBulkInsertExtensions.BulkInsertAsync(IDbAccess, BulkInsertContext, BulkInsertOptions, CancellationToken)"/>。
    /// </content>
    internal sealed partial class EntitySet<T>
    {
        /// <summary>
        /// 异步 bulk 插入实体，只插入主表行。方言有原生批量写入 API 时走原生路径，否则回退多值 INSERT（执行委托给
        /// <see cref="DbAccessBulkInsertExtensions.BulkInsertAsync(IDbAccess, BulkInsertContext, BulkInsertOptions, CancellationToken)"/>）。
        /// <para>自增列被忽略且不回填生成的 ID；全部列为自增列的退化场景抛出异常。</para>
        /// <para>导航属性同步与 <see cref="InsertRangeAsync"/> 一致（1:1 前置、1:N 后置，均不递归写入）。</para>
        /// <para>整批在事务中执行（已有活动事务时自动嵌套为保存点子事务）；<paramref name="options"/> 仅原生路径生效，回退路径静默忽略。</para>
        /// </summary>
        /// <param name="entities">实体集合。</param>
        /// <param name="options">bulk 插入选项，null 时使用方言默认值。</param>
        /// <param name="cancellationToken">取消令牌。</param>
        /// <returns>已插入的行数。</returns>
        /// <exception cref="ArgumentException"><paramref name="entities"/> 为 null、空集合或包含 null 元素，或选项值非法。</exception>
        public async Task<long> BulkInsertAsync(
            IEnumerable<T> entities,
            BulkInsertOptions options = null,
            CancellationToken cancellationToken = default)
        {
            var entityList = Guard.ToValidatedList(entities, nameof(entities));

            // 写入前逐实体前置：初始并发令牌（幂等）与 1:1 引用外键同步
            foreach (var entity in entityList)
            {
                EnsureConcurrencyToken(entity);
                SyncOneToOneForeignKeys(entity);
            }

            // 构建上下文（实体集合已在入口物化，行值延迟枚举），事务与执行由扩展方法负责
            var context = BuildBulkInsertContext(entityList);

            // 有原生批量写入 API 的方言（SQL Server SqlBulkCopy、MySQL MySqlBulkCopy、PostgreSQL COPY、Oracle ArrayBind）走原生路径，
            // 其余回退多值 INSERT；原生 API 均无法返回逐行自增 ID（自增列不回填），部分原生路径（如 SQL Server）
            // 默认不校验 CHECK/外键约束、不触发触发器，NULL 值按字面写入（KeepNulls）
            var affectedRows = await dbAccess.BulkInsertAsync(context, options, cancellationToken).ConfigureAwait(false);

            // 插入完成后同步 1:N 集合导航（自增列不回填，本方主键值有效时才发生实际回填）
            foreach (var entity in entityList)
            {
                SyncOneToManyForeignKeys(entity);
            }

            return affectedRows;
        }

        /// <summary>
        /// 构建 bulk 插入上下文（列集为全部非自增列，CLR 类型经 <see cref="ResolveBulkInsertClrType"/> 对齐为行值的实际绑定类型）。
        /// </summary>
        /// <param name="entityList">实体列表。</param>
        /// <returns>bulk 插入上下文。</returns>
        private BulkInsertContext BuildBulkInsertContext(IReadOnlyList<T> entityList)
        {
            // 全部非自增列（bulk 插入语义：自增列被忽略且不回填）
            var columnMetadataList = entityMetadata.Columns.Where(c => !c.IsIdentity).ToList();

            // 全部为自增列的退化场景无法生成合法的插入，显式失败
            if (columnMetadataList.Count == 0)
                throw new NotSupportedException($"实体表 '{entityMetadata.TableName}' 没有可插入的列（全部为自增列），无法执行 bulk 插入。");

            var columns = new List<BulkInsertColumn>(columnMetadataList.Count);
            foreach (var column in columnMetadataList)
            {
                var clrType = ResolveBulkInsertClrType(column, entityList);
                columns.Add(new BulkInsertColumn(column.ColumnName, clrType));
            }

            // 行值延迟枚举：执行时才逐行取值转换，构建上下文本身不遍历实体
            IEnumerable<object[]> EnumerateRows()
            {
                foreach (var entity in entityList)
                {
                    var row = new object[columnMetadataList.Count];
                    for (int i = 0; i < columnMetadataList.Count; i++)
                    {
                        // null 统一为 DBNull（直连路径下游无 CreateParameter 的统一转换保护）
                        row[i] = columnMetadataList[i].GetValueForDb(entity);
                    }

                    yield return row;
                }
            }

            return new BulkInsertContext(entityMetadata.Schema, entityMetadata.TableName, columns, EnumerateRows());
        }

        /// <summary>
        /// 解析列的 bulk 绑定 CLR 类型为「实际绑定类型」：DataTable 建列类型（ClrType）必须与行值
        ///（<see cref="ColumnMetadata.GetValueForDb"/> 产物的运行时类型）一致，否则 SQL Server/MySQL 原生 bulk
        /// 路径物化 <see cref="System.Data.DataTable"/> 时 Rows.Add 抛 ArgumentException（PostgreSQL COPY 按行值运行时类型写入不受影响）。
        /// </summary>
        /// <param name="column">列元数据。</param>
        /// <param name="entityList">实体列表，供全局转换器列的产物类型探测。</param>
        /// <returns>与行值运行时类型对齐的 CLR 类型。</returns>
        private static Type ResolveBulkInsertClrType(ColumnMetadata column, IReadOnlyList<T> entityList)
        {
            // 1. 列级存储格式开关：行值为序列化文本（枚举转名称字符串、JSON 转文本）
            if (column.IsJson || column.EnumAsString)
                return typeof(string);

            // 2. 列级转换器：行值为转换产物，产物类型经 ConvertTo 方法签名的返回类型静态可得
            if (column.ConvertToMethod != null)
                return column.ConvertToMethod.ReturnType;

            // 3. 全局转换器：行值为转换产物，产物类型无法静态确定，经实体集合探测
            if (DbValueConverterRegistry.GetToDbValueConverter(column.UnderlyingType ?? column.PropertyType) != null)
                return ProbeBulkInsertClrType(column, entityList);

            // 4. 无转换器列：可空值类型取基础类型、枚举取底层整数类型
            var clrType = column.UnderlyingType ?? column.PropertyType;
            return clrType.IsEnum ? Enum.GetUnderlyingType(clrType) : clrType;
        }

        /// <summary>
        /// 探测全局转换器列的行值运行时类型：取首个属性值非 null 且非默认值的实体，经列转换链（<see cref="ColumnMetadata.GetValueForDb"/>）
        /// 取转换产物的运行时类型；实体集合无有效值（空集合或全部为默认值）时兜底 <see cref="object"/>，交提供程序按值处理。
        /// </summary>
        /// <param name="column">列元数据。</param>
        /// <param name="entityList">实体列表。</param>
        /// <returns>探测到的转换产物运行时类型。</returns>
        private static Type ProbeBulkInsertClrType(ColumnMetadata column, IReadOnlyList<T> entityList)
        {
            foreach (var entity in entityList)
            {
                if (column.IsDefaultValue(entity))
                    continue;

                var dbValue = column.GetValueForDb(entity);
                return dbValue?.GetType() ?? typeof(object);
            }

            return typeof(object);
        }
    }
}
