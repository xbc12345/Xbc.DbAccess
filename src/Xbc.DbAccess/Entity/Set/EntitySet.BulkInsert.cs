namespace Xbc.DbAccess.Entity
{
    /// <content>
    /// EntitySet.BulkInsert.cs 实现实体版批量插入，构建写入上下文与导航同步，执行委托给 <see cref="DbAccessBulkInsertExtensions"/>。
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

            // 写入前同步 1:1 键列并生成初始令牌（幂等）
            foreach (var entity in entityList)
            {
                SyncOneToOneKeys(entity);
                EnsureConcurrencyToken(entity);
            }

            // 构建上下文（实体集合已在入口物化成列表，行值到执行时才枚举）
            var context = BuildBulkInsertContext(entityList);
            var affectedRows = await dbAccess.BulkInsertAsync(context, options, cancellationToken).ConfigureAwait(false);

            // 写入完成后同步 1:N 键列
            foreach (var entity in entityList)
            {
                SyncOneToManyKeys(entity);
            }

            return affectedRows;
        }

        /// <summary>
        /// 构建批量插入上下文，列集为全部非自增列，CLR 类型经 <see cref="ResolveBulkInsertClrType"/> 对齐成行值的实际类型。
        /// </summary>
        private BulkInsertContext BuildBulkInsertContext(IReadOnlyList<T> entityList)
        {
            // 全部非自增列，自增列被忽略且不回填
            var insertColumns = entityMetadata.Columns.Where(c => !c.IsIdentity).ToList();
            if (insertColumns.Count == 0)
                throw new NotSupportedException($"实体表 '{entityMetadata.TableName}' 没有可插入的列，无法执行批量插入。");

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
                        row[i] = insertColumns[i].GetValueForDb(entity);
                    }

                    yield return row;
                }
            }

            return new BulkInsertContext(entityMetadata.Schema, entityMetadata.TableName, bulkInsertColumns, EnumerateRows());
        }

        /// <summary>
        /// 解析列的 bulk 绑定类型，须与 <see cref="ColumnMetadata.GetValueForDb"/> 产物类型一致，否则 SQL Server/MySQL 原生路径填 DataTable 时 Rows.Add 抛 ArgumentException。
        /// </summary>
        private static Type ResolveBulkInsertClrType(ColumnMetadata column, IReadOnlyList<T> entityList)
        {
            // 1. 列级存储格式开关：行值是序列化后的文本（枚举转名称、JSON 转文本）
            if (column.IsJson || column.EnumAsString)
                return typeof(string);

            // 2. 转换器列（列级 [Column(ConverterType)] 或全局注册）：行值是转换产物，接口返回类型是 object，静态拿不到实际类型，用实体集合探测
            if (column.ConverterType != null || DbValueConverterRegistry.GetToDbValueConverter(column.PropertyType) != null)
                return ProbeBulkInsertClrType(column, entityList);

            // 3. 无转换器列：可空值类型取基础类型，枚举取底层整数类型
            var clrType = column.UnderlyingType ?? column.PropertyType;
            return clrType.IsEnum ? Enum.GetUnderlyingType(clrType) : clrType;
        }

        /// <summary>
        /// 探测转换器列的行值实际类型：取第一个非默认值实体经 <see cref="ColumnMetadata.GetValueForDb"/> 取产物类型，探测不到（空集合、全是默认值或产物 null）兜底 <see cref="object"/>。
        /// </summary>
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
