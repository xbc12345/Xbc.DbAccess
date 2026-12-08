using System.Linq.Expressions;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// 实体的不可变映射元数据，承载表名、架构、列集合与主键/标识列/并发令牌列/导航属性。
    /// <para>由 <see cref="EntityMetadataCache"/> 构造半成品实例，构建过程中分步注入列与导航，完成后对外只读。</para>
    /// </summary>
    internal sealed class EntityMetadata
    {
        // 属性名到列元数据的查找字典，SetColumns 时一次性建立
        private Dictionary<string, ColumnMetadata> columnMap;

        /// <summary>
        /// 实体类型。
        /// </summary>
        public Type EntityType { get; }

        /// <summary>
        /// 表名。
        /// </summary>
        public string TableName { get; }

        /// <summary>
        /// 架构名。
        /// </summary>
        public string Schema { get; }

        /// <summary>
        /// 全部映射列，顺序与属性声明顺序一致。
        /// </summary>
        public IReadOnlyList<ColumnMetadata> Columns { get; private set; }

        /// <summary>
        /// 主键列。
        /// </summary>
        public ColumnMetadata PrimaryKey { get; }

        /// <summary>
        /// 标识列。
        /// </summary>
        public ColumnMetadata IdentityColumn { get; }

        /// <summary>
        /// 乐观并发令牌列。
        /// </summary>
        public ColumnMetadata ConcurrencyTokenColumn { get; }

        /// <summary>
        /// 全部导航属性，顺序与属性声明顺序一致。
        /// </summary>
        public IReadOnlyList<NavigationMetadata> Navigations { get; private set; }

        /// <summary>
        /// 全量装配构造，由缓存层在解析备齐后调用（出生即完整：表信息与特殊列齐备，列集合与导航由 SetColumns/SetNavigations 分步注入）。
        /// </summary>
        internal EntityMetadata(
            Type entityType,
            string tableName,
            string schema,
            ColumnMetadata primaryKey,
            ColumnMetadata identityColumn,
            ColumnMetadata concurrencyTokenColumn)
        {
            EntityType = entityType;
            TableName = tableName;
            Schema = schema;
            PrimaryKey = primaryKey;
            IdentityColumn = identityColumn;
            ConcurrencyTokenColumn = concurrencyTokenColumn;
        }

        /// <summary>
        /// 设置列集合并建立属性名查找字典，构建过程中由 <see cref="EntityMetadataCache"/> 调用。
        /// </summary>
        internal void SetColumns(List<ColumnMetadata> columns)
        {
            // 属性名查找字典：序数比较（区分大小写）；属性名重复时先注册者胜出
            columnMap = new Dictionary<string, ColumnMetadata>(columns.Count, StringComparer.Ordinal);
            foreach (var column in columns)
            {
                if (!columnMap.ContainsKey(column.PropertyName))
                    columnMap[column.PropertyName] = column;
            }

            Columns = columns.AsReadOnly();
        }

        /// <summary>
        /// 设置导航属性集合，构建过程中由 <see cref="EntityMetadataCache"/> 调用。
        /// </summary>
        internal void SetNavigations(List<NavigationMetadata> navigations)
        {
            Navigations = navigations.AsReadOnly();
        }

        /// <summary>
        /// 获取指定属性名的列元数据，未找到时返回 null。
        /// </summary>
        public ColumnMetadata GetColumn(string propertyName)
        {
            // 属性名为 null 时无匹配（不抛异常）；列尚未设置时（构建中）同样返回 null
            if (string.IsNullOrEmpty(propertyName))
                return null;

            return columnMap?.TryGetValue(propertyName, out var column) == true ? column : null;
        }

        /// <summary>
        /// 解析列选择器表达式为映射列，非单级属性访问或非映射列时抛出异常，供排序键、聚合列与投影列解析共用。
        /// </summary>
        internal ColumnMetadata ResolveColumn(LambdaExpression selector)
        {
            Guard.ThrowIfNull(selector, nameof(selector));

            var accessor = MemberAccessor.Create(selector);
            if (accessor.IsDeepPath)
                throw new ArgumentException($"列选择器不支持多级访问路径 '{accessor.MemberPath}'，请使用单级属性访问。", nameof(selector));

            // ResolveColumn 仅在元数据完整构建后（查询解析路径）被调用，columnMap 已就绪，无需构建中空值防护
            if (!columnMap.TryGetValue(accessor.MemberName, out var column))
                throw new InvalidOperationException($"未能在实体 '{EntityType}' 中找到映射列 '{accessor.MemberName}'。");

            return column;
        }

        /// <summary>
        /// 获取指定属性名的导航属性元数据，未找到时返回 null。
        /// </summary>
        public NavigationMetadata GetNavigation(string propertyName)
        {
            if (string.IsNullOrEmpty(propertyName))
                return null;

            return Navigations?.FirstOrDefault(n => n.PropertyName == propertyName);
        }

        /// <summary>
        /// 解析导航选择器表达式为导航属性，多级路径或非导航属性时抛出异常。
        /// </summary>
        public NavigationMetadata ResolveNavigation(LambdaExpression selector)
        {
            Guard.ThrowIfNull(selector, nameof(selector));

            var accessor = MemberAccessor.Create(selector);
            if (accessor.IsDeepPath)
                throw new ArgumentException($"导航属性选择器不支持多级访问路径 '{accessor.MemberPath}'，请使用单级导航属性访问。", nameof(selector));

            var navigation = Navigations.FirstOrDefault(n => n.PropertyName == accessor.MemberName);
            if (navigation == null)
                throw new InvalidOperationException($"未能在实体 '{EntityType}' 中找到导航属性 '{accessor.MemberName}'，请使用 [Navigation] 特性标记。");

            return navigation;
        }

        /// <summary>
        /// 生成全部映射列的方言引用列名清单（顺序与 Columns 一致），用作 SELECT 的显式列清单以替代 SELECT *，未映射列不进入框架 SQL。
        /// </summary>
        /// <param name="sqlDialect">SQL 方言（标识符引用）。</param>
        internal List<string> GetQuotedColumnNames(ISqlDialect sqlDialect)
        {
            var quotedNames = new List<string>(Columns.Count);
            foreach (var column in Columns)
            {
                quotedNames.Add(sqlDialect.QuoteIdentifier(column.ColumnName));
            }

            return quotedNames;
        }
    }
}
