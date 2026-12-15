namespace Xbc.DbAccess.Entity
{
    /// <content>
    /// 实体版批量插入操作：构建写入上下文与导航同步等实体逻辑，执行部分（事务、原生路径连接解包、回退路径分批）
    /// 委托给 <see cref="DbAccessBulkInsertExtensions.BulkInsertAsync(IDbAccess, BulkInsertContext, BulkInsertOptions, CancellationToken)"/>。
    /// </content>
    internal sealed partial class EntitySet<T>
    {
        /// <inheritdoc/>
        public async Task<long> BulkInsertAsync(
            IEnumerable<T> entities,
            BulkInsertOptions options = null,
            CancellationToken cancellationToken = default)
        {
            var entityList = Guard.ToValidatedList(entities, nameof(entities));

            // 写入前同步 1:1 引用键列并生成初始令牌（幂等）
            foreach (var entity in entityList)
            {
                SyncOneToOneForeignKeys(entity);
                EnsureConcurrencyToken(entity);
            }

            // 构建上下文（实体集合已在入口物化成列表，行值到执行时才枚举），事务和执行交给扩展方法
            var context = BuildBulkInsertContext(entityList);

            // 有原生批量写入 API 的方言（SQL Server SqlBulkCopy、MySQL MySqlBulkCopy、PostgreSQL COPY、Oracle ArrayBind）走原生路径，其余回退多值 INSERT。
            // 原生 API 都拿不到逐行自增 ID（自增列不回填）；部分原生路径（如 SQL Server）默认不校验 CHECK/外键约束、不触发触发器，NULL 按字面写入（KeepNulls）
            var affectedRows = await dbAccess.BulkInsertAsync(context, options, cancellationToken).ConfigureAwait(false);

            // 写入完成后同步 1:N 集合导航键列
            foreach (var entity in entityList)
            {
                SyncOneToManyForeignKeys(entity);
            }

            return affectedRows;
        }

        /// <summary>
        /// 构建批量插入上下文，列集为全部非自增列，CLR 类型经 <see cref="ResolveBulkInsertClrType"/> 对齐成行值的实际类型。
        /// </summary>
        /// <param name="entityList">实体列表。</param>
        private BulkInsertContext BuildBulkInsertContext(IReadOnlyList<T> entityList)
        {
            // 全部非自增列（批量插入语义：自增列被忽略且不回填）
            var insertColumns = entityMetadata.Columns.Where(c => !c.IsIdentity).ToList();
            if (insertColumns.Count == 0)
                throw new NotSupportedException($"实体表 '{entityMetadata.TableName}' 没有可插入的列（全部为自增列），无法执行批量插入。");

            var bulkInsertColumns = new List<BulkInsertColumn>(insertColumns.Count);
            foreach (var column in insertColumns)
            {
                var clrType = ResolveBulkInsertClrType(column, entityList);
                bulkInsertColumns.Add(new BulkInsertColumn(column.ColumnName, clrType));
            }

            // 行值延迟枚举：构建上下文时不遍历实体，执行时才逐行取值转换
            IEnumerable<object[]> EnumerateRows()
            {
                foreach (var entity in entityList)
                {
                    var row = new object[insertColumns.Count];
                    for (int i = 0; i < insertColumns.Count; i++)
                    {
                        // null 统一转 DBNull（直连路径下游没有参数化转换的兜底）
                        row[i] = insertColumns[i].GetValueForDb(entity);
                    }

                    yield return row;
                }
            }

            return new BulkInsertContext(entityMetadata.Schema, entityMetadata.TableName, bulkInsertColumns, EnumerateRows());
        }

        /// <summary>
        /// 解析列的 bulk 绑定类型：DataTable 建列的类型必须和行值的实际运行时类型一致（<see cref="ColumnMetadata.GetValueForDb"/> 的产物），
        /// 否则 SQL Server/MySQL 的原生 bulk 路径在填 DataTable 时 Rows.Add 会抛 ArgumentException（PostgreSQL COPY 按行值类型写入，不受影响）。
        /// </summary>
        /// <param name="column">列元数据。</param>
        /// <param name="entityList">实体列表，用来探测转换器列的产物类型。</param>
        private static Type ResolveBulkInsertClrType(ColumnMetadata column, IReadOnlyList<T> entityList)
        {
            // 1. 列级存储格式开关：行值是序列化后的文本（枚举转名称、JSON 转文本）
            if (column.IsJson || column.EnumAsString)
                return typeof(string);

            // 2. 转换器列（列级 [Column(ConverterType)] 或全局注册）：行值是转换产物，接口返回类型是 object，静态拿不到实际类型，用实体集合探测
            if (column.ConverterType != null || DbValueConverterRegistry.GetToDbValueConverter(column.UnderlyingType ?? column.PropertyType) != null)
                return ProbeBulkInsertClrType(column, entityList);

            // 3. 无转换器列：可空值类型取基础类型，枚举取底层整数类型
            var clrType = column.UnderlyingType ?? column.PropertyType;
            return clrType.IsEnum ? Enum.GetUnderlyingType(clrType) : clrType;
        }

        /// <summary>
        /// 探测转换器列（列级 <c>[Column(ConverterType)]</c> 或全局注册）的行值实际类型：找到第一个属性值不是默认值的实体，
        /// 走转换链（<see cref="ColumnMetadata.GetValueForDb"/>）取产物的运行时类型；
        /// 找不到（空集合或全是默认值）就兜底 <see cref="object"/>，交给提供程序按值处理。
        /// </summary>
        /// <param name="column">列元数据。</param>
        /// <param name="entityList">实体列表。</param>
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
