using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Linq.Expressions;
using Xbc.DbAccess.Entity;
using Xunit;
using XbcDbEntity = Xbc.DbAccess.Entity;

namespace Xbc.DbAccess.UnitTests.Entity
{
    /// <summary>
    /// WhereClauseTranslator 的纯翻译单元测试：直接断言 SQL 文本与参数（不依赖数据库）。
    /// </summary>
    public class WhereClauseTranslatorTests
    {
        #region 测试实体

        [XbcDbEntity.Table("TranslatorRows")]
        public class TranslatorRow
        {
            [XbcDbEntity.PrimaryKey(IsIdentity = true)]
            public int Id { get; set; }

            public string Name { get; set; } = string.Empty;
            public int Age { get; set; }
            public int? Score { get; set; }
            public bool IsActive { get; set; }
            public bool? IsApproved { get; set; }
            public byte[] Payload { get; set; }
            public Guid Uid { get; set; }
            public DateTime CreatedAt { get; set; }
            public DateTime? DeletedAt { get; set; }
            public RowStatus Status { get; set; }

            [XbcDbEntity.Column(EnumAsString = true)]
            public RowStatus Level { get; set; }
            public char Grade { get; set; }

            // 带自定义转换器的列：LIKE/字符串变换/日期部分/Math 的转换语义测试载体（存储值与属性值不同）
            [XbcDbEntity.Column(ConverterType = typeof(RowTokenConverter))]
            public string Token { get; set; }

            [XbcDbEntity.Column(ConverterType = typeof(RowTimestampConverter))]
            public DateTime SecuredAt { get; set; }

            // 数值列的转换器载体：Math 函数包裹的计数域绑定测试（长整型以编码字符串存储）
            [XbcDbEntity.Column(ConverterType = typeof(RowAmountConverter))]
            public long Amount { get; set; }

            [XbcDbEntity.NotMapped]
            public string Note { get; set; }
        }

        /// <summary>
        /// Token 列的模拟转换器：属性值加前缀后存储，读取原样返回（模拟加密等存储值与属性值不一致的场景）。
        /// </summary>
        private sealed class RowTokenConverter : IDbValueConverter<string>
        {
            // null/DBNull/空串双向守卫：null→null、空串恒空串，非空业务值加 enc: 前缀（读向恒等）
            public object ConvertTo(string value) => value == null || value.Length == 0 ? value! : "enc:" + value;

            public string ConvertFrom(object dbValue)
            {
                if (dbValue is null || dbValue is DBNull) return null!;
                return (string)dbValue;
            }
        }

        /// <summary>
        /// SecuredAt 列的模拟转换器：DateTime 以 ticks 长整型存储（模拟日期列的数值化存储）。
        /// </summary>
        private sealed class RowTimestampConverter : Xbc.DbAccess.Entity.IDbValueConverter<DateTime>
        {
            public DateTime ConvertFrom(object dbValue) => new DateTime(Convert.ToInt64(dbValue));
            public object ConvertTo(DateTime value) => value.Ticks;
        }

        /// <summary>
        /// Amount 列的模拟转换器：long 以编码字符串存储（模拟数值列存储值与属性值不一致的场景）。
        /// </summary>
        private sealed class RowAmountConverter : Xbc.DbAccess.Entity.IDbValueConverter<long>
        {
            public long ConvertFrom(object dbValue) => Convert.ToInt64(dbValue);
            public object ConvertTo(long value) => "enc:" + value.ToString();
        }

        public enum RowStatus
        {
            Normal = 0,
            Locked = 1
        }

        #endregion

        /// <summary>
        /// 以"不引用标识符 + @ 前缀"的最简方言执行翻译，保证断言的 SQL 文本稳定。
        /// </summary>
        private static WhereClauseTranslation Translate(Expression<Func<TranslatorRow, bool>> predicate, ParameterNameAllocator sharedNames = null, ISqlDialect dialect = null)
        {
            return new WhereClauseTranslator(
                EntityMetadataCache.GetMetadata(typeof(TranslatorRow)),
                dialect ?? new NeutralDialect(),
                new PrefixOnlyParameterBuilder(),
                sharedNames ?? new ParameterNameAllocator())
                .Translate(predicate);
        }

        /// <summary>
        /// 纯翻译测试用最简方言：标识符直通不引用、参数上限 999，翻译器用不到的成员一律抛出；
        /// 日期部分提取发射 <c>PART(col)</c> 形态（如 YEAR(CreatedAt)）便于断言。
        /// </summary>
        private class NeutralDialect : SqlDialectBase
        {
            private readonly bool treatsEmptyStringAsNull;

            public NeutralDialect(bool treatsEmptyStringAsNull = false)
            {
                this.treatsEmptyStringAsNull = treatsEmptyStringAsNull;
            }

            public override bool SupportsSchema => false;
            public override int MaxParameterCount => 999;
            public override int MaxRowsPerInsertValues => int.MaxValue;
            public override bool TreatsEmptyStringAsNull => treatsEmptyStringAsNull;

            public override string QuoteIdentifier(string identifier) => identifier;
            public override string QuoteTableName(string schema, string tableName) => tableName;
            public override ISavepointSqlDialect Savepoint => throw new NotSupportedException();
            public override IInsertIdentityDialect InsertIdentity => throw new NotSupportedException();
            public override string GetDatePartFunction(string quotedColumn, DatePart part) => part.ToString().ToUpperInvariant() + "(" + quotedColumn + ")";
            public override string GetAverageFunction(string quotedColumn) => throw new NotSupportedException();
        }

        /// <summary>
        /// 纯翻译测试用参数构建器：@ 前缀 + 最小 DbParameter 桩（仅承载 ParameterName/Value/DbType 供断言）。
        /// </summary>
        private sealed class PrefixOnlyParameterBuilder : IDbParameterBuilder
        {
            public string ParameterPrefix => "@";

            public string GetParameterName(string name) => "@" + name;

            public object NormalizeDbValue(object value) => value;

            public DbParameter CreateParameter(string name, object value, DbType? dbType = null)
                => CreateParameter(name, value, dbType, ParameterDirection.Input);

            public DbParameter CreateParameter(string name, object value, DbType? dbType, ParameterDirection direction, int? size = null)
            {
                var parameter = new StubDbParameter
                {
                    ParameterName = GetParameterName(name),
                    Value = value ?? DBNull.Value
                };

                if (dbType.HasValue)
                    parameter.DbType = dbType.Value;

                return parameter;
            }
        }

        /// <summary>
        /// 断言用途的最小 DbParameter 桩：仅承载 ParameterName/Value/DbType，其余成员为空实现；
        /// DbType 未指定时保持默认值 Object（用于断言"参数未沿用日期列的 DbType"）。
        /// </summary>
        private sealed class StubDbParameter : DbParameter
        {
            public override DbType DbType { get; set; } = DbType.Object;
            public override ParameterDirection Direction { get; set; }
            public override bool IsNullable { get; set; }
            public override string ParameterName { get; set; }
            public override int Size { get; set; }
            public override string SourceColumn { get; set; }
            public override bool SourceColumnNullMapping { get; set; }
            public override DataRowVersion SourceVersion { get; set; }
            public override object Value { get; set; }

            public override void ResetDbType()
            {
                DbType = DbType.Object;
            }
        }

        #region 比较运算

        [Fact]
        public void Translate_Equal_TranslatesToParameterizedEquality()
        {
            var result = Translate(r => r.Age == 18);

            Assert.Equal("Age = @Age", result.WhereClause);
            var parameter = Assert.Single(result.Parameters);
            Assert.Equal("@Age", parameter.ParameterName);
            Assert.Equal(18, parameter.Value);
        }

        [Fact]
        public void Translate_InstanceEquals_TranslatesAsEquality()
        {
            // 实例 Equals 与 == 语义同义，改写为比较运算走共享流程
            var result = Translate(r => r.Name.Equals("abc"));

            Assert.Equal("Name = @Name", result.WhereClause);
            var parameter = Assert.Single(result.Parameters);
            Assert.Equal("abc", parameter.Value);
        }

        [Fact]
        public void Translate_ValueColumnEquals_TranslatesAsEquality()
        {
            var result = Translate(r => r.Age.Equals(18));

            Assert.Equal("Age = @Age", result.WhereClause);
            Assert.Equal(18, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_StaticStringEquals_TranslatesAsEquality()
        {
            var result = Translate(r => string.Equals(r.Name, "abc"));

            Assert.Equal("Name = @Name", result.WhereClause);
            Assert.Equal("abc", Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_EqualsWithStringComparison_Throws()
        {
            // StringComparison 重载是大小写/文化规则比较，与 SQL = 语义不同，显式拒绝
            Assert.Throws<NotSupportedException>(
                () => Translate(r => r.Name.Equals("abc", StringComparison.OrdinalIgnoreCase)));
        }

        [Fact]
        public void Translate_StaticObjectEquals_TranslatesAsEquality()
        {
            // 静态 object.Equals(a, b) 一律翻译为相等比较（值侧参数化）
            var result = Translate(r => object.Equals(r.Name, "abc"));

            Assert.Equal("Name = @Name", result.WhereClause);
            Assert.Equal("abc", Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_StaticDateTimeEquals_TranslatesAsEquality()
        {
            // 静态两参 Equals 按方法名与形态识别，不查声明类型（BCL 值类型也有静态 Equals）
            var result = Translate(r => DateTime.Equals(r.CreatedAt, new DateTime(2024, 1, 1)));

            Assert.Equal("CreatedAt = @CreatedAt", result.WhereClause);
            Assert.Equal(new DateTime(2024, 1, 1), Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_ObjectInstanceEquals_TranslatesAsEquality()
        {
            // 装箱绑定的 Object.Equals(object) 实例形态一律改写为相等比较，
            // 参数装箱经拆箱转换恢复列类型（覆盖自定义类型 Equals 的同路径）
            var parameter = Expression.Parameter(typeof(TranslatorRow), "r");
            var call = Expression.Call(
                Expression.Property(parameter, nameof(TranslatorRow.Name)),
                typeof(object).GetMethod(nameof(object.Equals), new[] { typeof(object) })!,
                Expression.Constant("abc"));
            var predicate = Expression.Lambda<Func<TranslatorRow, bool>>(call, parameter);

            var result = Translate(predicate);

            Assert.Equal("Name = @Name", result.WhereClause);
            Assert.Equal("abc", Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_TransformedColumnEquals_TranslatesAsEquality()
        {
            // 变换列的 Equals 同路：改写后列侧经共享流程解析为函数包裹形态
            var result = Translate(r => r.Name.ToLower().Equals("abc"));

            Assert.Equal("LOWER(Name) = @Name", result.WhereClause);
            Assert.Equal("abc", Assert.Single(result.Parameters).Value);
        }

        [Theory]
        [InlineData(ExpressionType.NotEqual, "<>")]
        [InlineData(ExpressionType.LessThan, "<")]
        [InlineData(ExpressionType.LessThanOrEqual, "<=")]
        [InlineData(ExpressionType.GreaterThan, ">")]
        [InlineData(ExpressionType.GreaterThanOrEqual, ">=")]
        public void Translate_ComparisonOperators_TranslateToSqlOperators(ExpressionType nodeType, string expectedOperator)
        {
            Expression<Func<TranslatorRow, bool>> predicate = nodeType switch
            {
                ExpressionType.NotEqual => r => r.Age != 18,
                ExpressionType.LessThan => r => r.Age < 18,
                ExpressionType.LessThanOrEqual => r => r.Age <= 18,
                ExpressionType.GreaterThan => r => r.Age > 18,
                _ => r => r.Age >= 18
            };

            var result = Translate(predicate);

            Assert.Equal($"Age {expectedOperator} @Age", result.WhereClause);
            Assert.Equal(18, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_OperandSwapOnRightColumn_FlipsOperator()
        {
            // 18 < x.Age 翻译为 x.Age > 18，保证列在左侧、值在右侧
            var result = Translate(r => 18 < r.Age);

            Assert.Equal("Age > @Age", result.WhereClause);
            Assert.Equal(18, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_ColumnVersusColumn_NoParameters()
        {
            var result = Translate(r => r.Age == r.Id);

            Assert.Equal("Age = Id", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_ClosureVariable_IsParameterizedNeverInlined()
        {
            var minAge = 18;

            var result = Translate(r => r.Age >= minAge);

            Assert.Equal("Age >= @Age", result.WhereClause);
            Assert.Equal(18, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_EnumConstant_ConvertsToUnderlyingValue()
        {
            var result = Translate(r => r.Status == RowStatus.Locked);

            Assert.Equal("Status = @Status", result.WhereClause);
            Assert.Equal(1, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_EnumEquals_TranslatesAsEquality()
        {
            // 枚举的 Equals 声明在 BCL Enum 基类（值比较语义规范保证），白名单内改写走共享流程
            var result = Translate(r => r.Status.Equals(RowStatus.Locked));

            Assert.Equal("Status = @Status", result.WhereClause);
            Assert.Equal(1, Assert.Single(result.Parameters).Value);
        }

        #endregion

        #region null 特判

        [Fact]
        public void Translate_EqualNull_TranslatesToIsNull()
        {
            var result = Translate(r => r.Score == null);

            Assert.Equal("Score IS NULL", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_NotEqualNull_TranslatesToIsNotNull()
        {
            var result = Translate(r => r.Score != null);

            Assert.Equal("Score IS NOT NULL", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_NullClosureVariableEqualToNull_TranslatesToIsNull()
        {
            int? expectedScore = null;

            var result = Translate(r => r.Score == expectedScore);

            Assert.Equal("Score IS NULL", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_NullComparisonWithOrdering_Throws()
        {
            // 经闭包变量传入 null，避免编译期常量折叠产生的 CS0464 警告
            int? upperBound = null;

            Assert.Throws<InvalidOperationException>(() => Translate(r => r.Score > upperBound));
        }

        #endregion

        #region 逻辑运算与布尔列

        [Fact]
        public void Translate_LogicalCombination_AlwaysParenthesizesLogicalOperators()
        {
            var result = Translate(r => r.Age > 18 && r.Name == "Alice" || !r.IsActive);

            // 逻辑运算恒加括号保证嵌套语义一目了然；布尔列谓词与 NOT 均为单层括号（无冗余包裹）
            Assert.Equal("((Age > @Age AND Name = @Name) OR NOT (IsActive = @IsActive))", result.WhereClause);
            Assert.Equal(3, result.Parameters.Count);
            Assert.Equal("@Age", result.Parameters[0].ParameterName);
            Assert.Equal(18, result.Parameters[0].Value);
            Assert.Equal("@Name", result.Parameters[1].ParameterName);
            Assert.Equal("Alice", result.Parameters[1].Value);
            Assert.Equal("@IsActive", result.Parameters[2].ParameterName);
            Assert.Equal(true, result.Parameters[2].Value);
        }

        [Fact]
        public void Translate_OrNestedUnderAnd_Parenthesizes()
        {
            var result = Translate(r => r.Age < 30 && (r.Name == "Alice" || r.IsActive));

            Assert.Equal("(Age < @Age AND (Name = @Name OR IsActive = @IsActive))", result.WhereClause);
            Assert.Equal(3, result.Parameters.Count);
        }

        [Fact]
        public void Translate_AndNestedUnderOr_Parenthesizes()
        {
            var result = Translate(r => r.Age < 30 || r.Name == "Alice" && r.IsActive);

            Assert.Equal("(Age < @Age OR (Name = @Name AND IsActive = @IsActive))", result.WhereClause);
            Assert.Equal(3, result.Parameters.Count);
        }

        [Fact]
        public void Translate_BooleanColumnAsPredicate_TranslatesToParameterizedComparison()
        {
            var result = Translate(r => r.IsActive);

            // SQL Server 的 bit 列不能直接作谓词，布尔列统一翻译为参数化比较（对所有方言合法）
            Assert.Equal("IsActive = @IsActive", result.WhereClause);
            Assert.Single(result.Parameters);
            Assert.Equal("@IsActive", result.Parameters[0].ParameterName);
            Assert.Equal(true, result.Parameters[0].Value);
        }

        #endregion

        #region 集合 Contains → IN

        [Fact]
        public void Translate_ListContains_TranslatesToInExpansion()
        {
            var ids = new List<int> { 1, 2, 3 };

            var result = Translate(r => ids.Contains(r.Id));

            Assert.Equal("Id IN (@Id_0, @Id_1, @Id_2)", result.WhereClause);
            Assert.Equal(3, result.Parameters.Count);
            Assert.Equal("@Id_0", result.Parameters[0].ParameterName);
            Assert.Equal(1, result.Parameters[0].Value);
            Assert.Equal("@Id_2", result.Parameters[2].ParameterName);
            Assert.Equal(3, result.Parameters[2].Value);
        }

        [Fact]
        public void Translate_ArrayContains_TranslatesToInExpansion()
        {
            // 数组的 Contains 编译为静态扩展调用 Enumerable.Contains(ids, x.Id)
            var ids = new[] { 5, 6 };

            var result = Translate(r => ids.Contains(r.Id));

            Assert.Equal("Id IN (@Id_0, @Id_1)", result.WhereClause);
            Assert.Equal(2, result.Parameters.Count);
        }

        [Fact]
        public void Translate_EmptyCollection_Throws()
        {
            var ids = new List<int>();

            Assert.Throws<InvalidOperationException>(() => Translate(r => ids.Contains(r.Id)));
        }

        [Fact]
        public void Translate_CollectionWithNullElement_GeneratesIsNullDisjunction()
        {
            // null 元素不参与 IN 展开（IN 与 NULL 比较恒为 UNKNOWN），单独生成判空析取（与 EF Core 语义相同）
            var ids = new List<int?> { 1, null };
            var result = Translate(r => ids.Contains(r.Score));

            Assert.Equal("(Score IN (@Score_0) OR Score IS NULL)", result.WhereClause);
            Assert.Single(result.Parameters);
            Assert.Equal(1, result.Parameters[0].Value);
        }

        [Fact]
        public void Translate_EnumAsStringOrderComparison_TranslatesByStoredValue()
        {
            // 枚举名称字符串列的大小比较放行（「合法就不拒绝」）：按存储值（名称字典序）翻译，
            // 与枚举数值序的差异由用户自行把握，语义与 SUM/AVG 枚举聚合的放行同一原则
            var result = Translate(r => r.Level < RowStatus.Locked);

            Assert.Contains("Level < @", result.WhereClause);
            Assert.Equal("Locked", result.Parameters.Single().Value);
        }

        #endregion

        #region 字符串匹配 → LIKE

        [Fact]
        public void Translate_StringContains_TranslatesToLikeWithEscaping()
        {
            var result = Translate(r => r.Name.Contains("a%c"));

            Assert.Equal(@"Name LIKE @Name ESCAPE '!'", result.WhereClause);
            var parameter = Assert.Single(result.Parameters);
            Assert.Equal("@Name", parameter.ParameterName);
            Assert.Equal(@"%a!%c%", parameter.Value);
        }

        [Fact]
        public void Translate_StringStartsWith_AppendsWildcardAtEnd()
        {
            var result = Translate(r => r.Name.StartsWith("ab"));

            Assert.Equal(@"Name LIKE @Name ESCAPE '!'", result.WhereClause);
            Assert.Equal("ab%", Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_StringEndsWith_PrependsWildcardAtStart()
        {
            var result = Translate(r => r.Name.EndsWith("cd"));

            Assert.Equal(@"Name LIKE @Name ESCAPE '!'", result.WhereClause);
            Assert.Equal("%cd", Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_LikeEscapesUnderscoreAndEscapeChar()
        {
            var result = Translate(r => r.Name.Contains("a_b!c"));

            Assert.Equal(@"%a!_b!!c%", Assert.Single(result.Parameters).Value);
        }

        /// <summary>
        /// 支持方括号字符类的方言替身（SQL Server 语义）：LIKE 模式中 '[' 是通配符，须转义。
        /// </summary>
        private sealed class CharacterClassDialect : NeutralDialect
        {
            public override string LikeWildcardCharacters => "%_[";
        }

        [Fact]
        public void Translate_LikeKeepsBracketLiteralOnPlainDialect()
        {
            // '[' 仅是 SQL Server 方言的 LIKE 通配符：字符类方言转义防注入，其余方言按字面匹配不转义
            //（Oracle 等方言的转义符后仅允许通配符或转义符自身，转义 '[' 反而执行失败）
            var result = Translate(r => r.Name.Contains("a[b"));

            Assert.Equal(@"%a[b%", Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_LikeEscapesBracketOnCharacterClassDialect()
        {
            // 支持方括号字符类的方言（SQL Server）：'[' 是通配符，转义为 '![' 防注入
            var result = Translate(r => r.Name.Contains("a[b"), dialect: new CharacterClassDialect());

            Assert.Equal(@"%a![b%", Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_ContainsWithNullElement_GeneratesIsNullDisjunction()
        {
            // null 元素不参与 IN 展开（IN 与 NULL 比较恒为 UNKNOWN），单独生成判空析取（与 EF Core 语义相同）
            var ids = new List<int?> { 42, null };
            var result = Translate(r => ids.Contains(r.Id));

            Assert.Equal("(Id IN (@Id_0) OR Id IS NULL)", result.WhereClause);
            Assert.Single(result.Parameters);
            Assert.Equal(42, result.Parameters[0].Value);
        }

        [Fact]
        public void Translate_ContainsWithAllNullElements_TranslatesToIsNull()
        {
            // 集合仅有 null 元素：无 IN 可展开，直接判空（仅 null 列命中）
            var ids = new List<int?> { null };
            var result = Translate(r => ids.Contains(r.Id));

            Assert.Equal("Id IS NULL", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_ValueTypeColumnEqualsNull_TranslatesToIsNull()
        {
            // 非可空值类型列的 Equals(null)（装箱绑定 Equals(object)）：null 实参不插拆箱转换，与 == null 相同，产出 IS NULL
            //（数据库端非空约束下恒不命中，与 C# 恒 false 语义一致）
            var result = Translate(r => r.CreatedAt.Equals(null));

            Assert.Equal("CreatedAt IS NULL", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_ColumnEqualsColumn_TranslatesToColumnComparison()
        {
            // 列实参的 Equals（x.Name.Equals(x.Alias) 形态）：跳过 null 预检（列引用树形态不为 null 值），走双列比较流程；
            // Token 为转换器列，等值域形态不受限
            var result = Translate(r => r.Name.Equals(r.Token));

            Assert.Equal("Name = Token", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_LikeOnConverterColumn_ConvertsValueThenAppendsWildcard()
        {
            // 与 EF Core 一致：匹配值先经转换链到存储域（enc: 前缀），通配符在转换产物上追加
            var result = Translate(r => r.Token.StartsWith("abc"));

            Assert.Equal("Token LIKE @Token ESCAPE '!'", result.WhereClause);
            var parameter = Assert.Single(result.Parameters);
            Assert.Equal("@Token", parameter.ParameterName);
            Assert.Equal("enc:abc%", parameter.Value);
        }

        [Fact]
        public void Translate_LikeOnConverterColumn_EscapesWildcardAfterConversion()
        {
            // 转义在转换产物上执行：用户输入的通配符与转换器引入的通配符字符一律字面量化
            var result = Translate(r => r.Token.Contains("a%b"));

            Assert.Equal("Token LIKE @Token ESCAPE '!'", result.WhereClause);
            Assert.Equal("%enc:a!%b%", Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_StringTransformOnConverterColumn_ConvertsComparisonValue()
        {
            // 与 EF Core 一致：LOWER(存储文本) 与转换后的比较值同域比较
            var result = Translate(r => r.Token.ToLower() == "abc");

            Assert.Equal("LOWER(Token) = @Token", result.WhereClause);
            Assert.Equal("enc:abc", Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_DatePartOnConverterColumn_BindsCountValueRaw()
        {
            // 计数域：Year 的比较值原样绑定不经转换链（SecuredAt 转换器面向 DateTime，
            // 计数经转换链会收到 int 抛类型异常，原样绑定对齐 EF Core 的计数语义）
            var result = Translate(r => r.SecuredAt.Year == 2024);

            Assert.Equal("YEAR(SecuredAt) = @SecuredAt", result.WhereClause);
            Assert.Equal(2024, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_DatePartDateOnConverterColumn_ConvertsComparisonValue()
        {
            // Date 为属性域值（截断零时刻的日期），与等值比较一样经列转换链（ticks 数值化存储）
            var moment = new DateTime(2024, 1, 2);
            var result = Translate(r => r.SecuredAt.Date == moment);

            Assert.Equal("DATE(SecuredAt) = @SecuredAt", result.WhereClause);
            Assert.Equal(moment.Ticks, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_IsNullOrEmptyOnConverterColumn_ParameterizesEmptyString()
        {
            // IsNullOrEmpty 可归约为 IS NULL OR 等值比较：空串参数经转换器与存储值同域，任意映射语义自洽
            //（转换器空串守卫下 "" 属性恒存储为 ""，参数 "" 直接命中属性空串行）
            var result = Translate(r => string.IsNullOrEmpty(r.Token));

            Assert.Equal("(Token IS NULL OR Token = @Token)", result.WhereClause);
            var parameter = Assert.Single(result.Parameters);
            Assert.Equal("@Token", parameter.ParameterName);
            Assert.Equal("", parameter.Value);
        }

        [Fact]
        public void Translate_IsNullOrWhiteSpaceOnConverterColumn_ParameterizesEmptyString()
        {
            // 与 EF Core 一致：判定 trim(存储值) = T("")，空串参数经转换器与存储值同域
            var result = Translate(r => string.IsNullOrWhiteSpace(r.Token));

            Assert.Equal("(Token IS NULL OR LTRIM(RTRIM(Token)) = @Token)", result.WhereClause);
            Assert.Equal("", Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_ClosureStringTransformMethod_TranslatesAsValue()
        {
            // 闭包变量上的字符串变换方法是值侧可求值表达式（原样求值参数化），不应被字符串变换分支误拒
            var localName = " Alice ";

            var result = Translate(r => r.Name == localName.Trim());

            Assert.Equal("Name = @Name", result.WhereClause);
            Assert.Equal("Alice", Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_LikeWithNullValue_Throws()
        {
            string pattern = null;

            Assert.Throws<InvalidOperationException>(() => Translate(r => r.Name.Contains(pattern)));
        }

        #endregion

        #region string 空值判断

        [Fact]
        public void Translate_StringIsNullOrEmpty_TranslatesToNullOrEmpty()
        {
            // 精确恒等式改写：IsNullOrEmpty(col) → col == null || col == ''，空串为固定常量直接内联 '' 字面量
            var result = Translate(r => string.IsNullOrEmpty(r.Name));

            Assert.Equal("(Name IS NULL OR Name = '')", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_StringIsNullOrWhiteSpace_TranslatesToNullOrTrimmedEmpty()
        {
            // 近似恒等式改写：IsNullOrWhiteSpace(col) → col == null || col.Trim() == ''（SQL TRIM 仅去空格，
            // C# Trim 族去除全部空白字符，已知边缘差异与原判空译文承诺一致）；空串内联 ''
            var result = Translate(r => string.IsNullOrWhiteSpace(r.Name));

            Assert.Equal("(Name IS NULL OR LTRIM(RTRIM(Name)) = '')", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_StringIsNullOrEmpty_OnEmptyStringAsNullDialect_UsesUnifiedForm()
        {
            // IsNullOrEmpty 不按空串即 NULL 方言退化：恒等式两支（IS NULL、空串等值）全方言统一，
            // "= ''" 在该方言下恒 UNKNOWN 冗余无害，空串行由 IS NULL 分支命中
            var result = Translate(r => string.IsNullOrEmpty(r.Name), dialect: new NeutralDialect(treatsEmptyStringAsNull: true));

            Assert.Equal("(Name IS NULL OR Name = '')", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_StringIsNullOrWhiteSpace_OnOracleUsesTrimIsNull()
        {
            // 空串即 NULL 方言：TRIM(' ') 统一为 NULL，"= ''" 永不命中空白串，判定基准改写为 TRIM 产物 IS NULL
            //（Trim判定 == null 经 null 特判自然产出；变换落 LTRIM(RTRIM(col)) 嵌套形式，全方言兼容）
            var result = Translate(r => string.IsNullOrWhiteSpace(r.Name), dialect: new NeutralDialect(treatsEmptyStringAsNull: true));

            Assert.Equal("(Name IS NULL OR LTRIM(RTRIM(Name)) IS NULL)", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_NegatedIsNullOrEmpty_DeMorganPositiveForm()
        {
            // 取反形态按 De Morgan 展开为 AND 正形（col IS NOT NULL AND col <> ''），免双重否定包裹；空串内联 ''
            var result = Translate(r => !string.IsNullOrEmpty(r.Name));

            Assert.Equal("(Name IS NOT NULL AND Name <> '')", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_StringIsNullOrEmptyOnMethodResult_Throws()
        {
            // 参数必须是直连字符串列，方法调用结果（如 x.Name.ToLower()）不支持
            Assert.Throws<NotSupportedException>(() => Translate(r => string.IsNullOrEmpty(r.Name.ToLower())));
        }

        [Fact]
        public void Translate_StringIsNullOrEmptyOnNotMappedProperty_Throws()
        {
            // 未映射成员在列解析处显式失败，报错直接指出未找到映射列
            var exception = Assert.Throws<InvalidOperationException>(() => Translate(r => string.IsNullOrEmpty(r.Note)));

            Assert.Contains("未能在实体 '", exception.Message);
            Assert.Contains("中找到映射列 'Note'", exception.Message);
        }

        [Fact]
        public void Translate_StringIsNullOrEmptyOnClosureVariable_FoldsToConstantCondition()
        {
            var localName = "abc";

            // 白名单方法作用于闭包变量：整体不引用实体列，折叠为常量条件
            var result = Translate(r => string.IsNullOrEmpty(localName));

            Assert.Equal("1 = 0", result.WhereClause);
        }

        #endregion

        #region 字符串变换

        [Fact]
        public void Translate_ToLowerEqual_TranslatesToLowerFunctionWithValueVerbatim()
        {
            var result = Translate(r => r.Name.ToLower() == "Alice");

            // 值侧原样参数化（忠实直参立场）：用户的值应被尊重，右侧大小写形态由用户自行保证
            Assert.Equal("LOWER(Name) = @Name", result.WhereClause);
            var parameter = Assert.Single(result.Parameters);
            Assert.Equal("@Name", parameter.ParameterName);
            Assert.Equal("Alice", parameter.Value);
        }

        [Fact]
        public void Translate_ToUpperNotEqual_TranslatesToUpperFunctionWithValueVerbatim()
        {
            var result = Translate(r => r.Name.ToUpper() != "Bob");

            Assert.Equal("UPPER(Name) <> @Name", result.WhereClause);
            Assert.Equal("Bob", Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_ToLowerWithClosureVariable_UsesEvaluatedValueVerbatim()
        {
            var expected = "Alice";

            var result = Translate(r => r.Name.ToLower() == expected);

            Assert.Equal("LOWER(Name) = @Name", result.WhereClause);
            Assert.Equal("Alice", Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_ToLowerWithNullValue_TranslatesToIsNull()
        {
            // x.Name.ToLower() == null 是编译期合法写法，意图即列值为 NULL 的行（变换结果亦为 NULL），与共享流程相同的收尾
            string expected = null;

            var result = Translate(r => r.Name.ToLower() == expected);

            Assert.Equal("LOWER(Name) IS NULL", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_ToLowerWithNullValueNotEqual_TranslatesToIsNotNull()
        {
            string expected = null;

            var result = Translate(r => r.Name.ToLower() != expected);

            Assert.Equal("LOWER(Name) IS NOT NULL", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_ToLowerChainedLike_Throws()
        {
            // 链式调用不支持：x.Name.ToLower().StartsWith 的接收者不是直连字符串列
            Assert.Throws<NotSupportedException>(() => Translate(r => r.Name.ToLower().StartsWith("a")));
        }

        [Fact]
        public void Translate_ToLowerColumnVersusColumn_TranslatesBothSides()
        {
            // 双操作数直拼：列侧函数与另一列的比较忠实直拼，NULL/排序规则差异属列对列比较的已知边缘差异
            var result = Translate(r => r.Name.ToLower() == r.Name);

            Assert.Equal("LOWER(Name) = Name", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_ToLowerWithCulture_Throws()
        {
            // 仅支持无参重载；带 CultureInfo 的重载不在白名单
            Assert.Throws<NotSupportedException>(() => Translate(r => r.Name.ToLower(CultureInfo.InvariantCulture) == "a"));
        }

        [Fact]
        public void Translate_TrimEqual_TranslatesToNestedTrimWithValueVerbatim()
        {
            var result = Translate(r => r.Name.Trim() == "Alice");

            // Trim 发射 LTRIM(RTRIM(col)) 而非 TRIM(col)：标准 TRIM 需 SQL Server 2017+，嵌套形式全方言兼容
            Assert.Equal("LTRIM(RTRIM(Name)) = @Name", result.WhereClause);
            var parameter = Assert.Single(result.Parameters);
            Assert.Equal("@Name", parameter.ParameterName);
            Assert.Equal("Alice", parameter.Value);
        }

        [Fact]
        public void Translate_TrimWithSurroundingSpaces_UsesEvaluatedValueVerbatim()
        {
            var expected = "  Alice  ";

            var result = Translate(r => r.Name.Trim() == expected);

            // 值侧原样参数化（忠实直参立场）：首尾空格不做变换，右侧形态由用户自行保证
            Assert.Equal("LTRIM(RTRIM(Name)) = @Name", result.WhereClause);
            Assert.Equal("  Alice  ", Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_TrimStartEqual_TranslatesToLeftTrim()
        {
            var result = Translate(r => r.Name.TrimStart() == "Alice ");

            Assert.Equal("LTRIM(Name) = @Name", result.WhereClause);
            Assert.Equal("Alice ", Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_TrimEndNotEqual_TranslatesToRightTrim()
        {
            var result = Translate(r => r.Name.TrimEnd() != " Alice");

            Assert.Equal("RTRIM(Name) <> @Name", result.WhereClause);
            Assert.Equal(" Alice", Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_TrimWithCharactersArgument_Throws()
        {
            // 仅支持无参重载；带字符参数的 Trim 不在白名单
            Assert.Throws<NotSupportedException>(() => Translate(r => r.Name.Trim('x') == "a"));
        }

        [Fact]
        public void Translate_TrimChainedStartsWith_Throws()
        {
            // 链式调用不支持：x.Name.Trim().StartsWith 的接收者不是直连字符串列
            Assert.Throws<NotSupportedException>(() => Translate(r => r.Name.Trim().StartsWith("a")));
        }

        #endregion

        #region 日期部分提取

        [Fact]
        public void Translate_YearEqual_TranslatesToDatePartFunction()
        {
            var result = Translate(r => r.CreatedAt.Year == 2024);

            Assert.Equal("YEAR(CreatedAt) = @CreatedAt", result.WhereClause);
            var parameter = Assert.Single(result.Parameters);
            Assert.Equal("@CreatedAt", parameter.ParameterName);
            Assert.Equal(2024, parameter.Value);
            // 整数参数不沿用日期列的 DbType，保持桩的默认 Object（未指定）
            Assert.Equal(DbType.Object, parameter.DbType);
        }

        [Fact]
        public void Translate_MonthGreaterThan_TranslatesToDatePartFunction()
        {
            var result = Translate(r => r.CreatedAt.Month > 6);

            Assert.Equal("MONTH(CreatedAt) > @CreatedAt", result.WhereClause);
            Assert.Equal(6, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_DayLessThanOrEqual_TranslatesToDatePartFunction()
        {
            var result = Translate(r => r.CreatedAt.Day <= 15);

            Assert.Equal("DAY(CreatedAt) <= @CreatedAt", result.WhereClause);
            Assert.Equal(15, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_DateEqual_TranslatesToDateNormalization()
        {
            var expected = new DateTime(2024, 1, 2);

            var result = Translate(r => r.CreatedAt.Date == expected);

            Assert.Equal("DATE(CreatedAt) = @CreatedAt", result.WhereClause);
            var parameter = Assert.Single(result.Parameters);
            Assert.Equal("@CreatedAt", parameter.ParameterName);
            Assert.Equal(expected, parameter.Value);
        }

        [Fact]
        public void Translate_NullableColumnDatePart_TranslatesViaValueAccess()
        {
            // 可空日期列经 .Value 访问（C# 语法要求），翻译时剥去 .Value 直接作用于列
            var result = Translate(r => r.DeletedAt!.Value.Year == 2024);

            Assert.Equal("YEAR(DeletedAt) = @DeletedAt", result.WhereClause);
            Assert.Equal(2024, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_NullableColumnDatePartWithNullValue_TranslatesToIsNull()
        {
            // 与直连列/字符串变换立场统一：Year == null 意图即列值为 NULL 的行（变换结果亦为 NULL），IS NULL 直译
            int? expectedYear = null;

            var result = Translate(r => r.DeletedAt!.Value.Year == expectedYear);

            Assert.Equal("YEAR(DeletedAt) IS NULL", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_StaticMemberNamedAsDatePart_TranslatesAsValue()
        {
            // 静态成员名恰为日期部分名（Settings.Month）不是实体实例的日期部分，按值侧求值参数化（不应 NRE）
            var result = Translate(r => r.Age == DateConstants.Month);

            Assert.Equal("Age = @Age", result.WhereClause);
            Assert.Equal(DateConstants.Month, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_TypeBinaryPredicate_Throws()
        {
            // x is T（恒真/可降形态仅编译警告）：未覆写节点会静默产出空 WHERE（查询路径静默全表），节点白名单显式拒绝
            Assert.Throws<NotSupportedException>(() => Translate(r => r is TranslatorRow));
        }

        [Fact]
        public void Translate_ConditionalPredicate_Throws()
        {
            // 三元谓词：未覆写节点会产出无分隔符的拼接垃圾 SQL，节点白名单显式拒绝（值侧三元不受影响）
            Assert.Throws<NotSupportedException>(() => Translate(r => r.IsActive ? r.Age > 5 : r.Age < 3));
        }

        [Fact]
        public void Translate_CharValueOnCharColumn_NormalizesToChar()
        {
            // char 列 == 'A'：编译器把 char 提升为 int，值须按列类型对齐回 char（Int32 在 MySQL/SQLite 字符列上静默不命中）
            var result = Translate(r => r.Grade == 'A');

            Assert.Equal("Grade = @Grade", result.WhereClause);
            Assert.Equal('A', Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_ContainsCharValue_TranslatesAsLike()
        {
            // net8 的 Contains('A') char 重载：转为单字符字符串走 LIKE（与其余字符串白名单方法一致）
            var result = Translate(r => r.Name.Contains('A'));

            Assert.Equal("Name LIKE @Name ESCAPE '!'", result.WhereClause);
            Assert.Equal("%A%", Assert.Single(result.Parameters).Value);
        }

        private static class DateConstants
        {
            public const int Month = 6;
        }

        [Fact]
        public void Translate_DatePartColumnVersusColumn_TranslatesBothSides()
        {
            var result = Translate(r => r.CreatedAt.Year == r.Id);

            Assert.Equal("YEAR(CreatedAt) = Id", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_DatePartWithNonIntegerValue_TranslatesWithInferredDbType()
        {
            // int == double 编译为 double 比较：忠实放行（值 double 对日期列类型不一致 → DbType 置 null 交提供程序按值推断，
            // SQL 下 YEAR(col) = 2024.5 恒不命中，与 C# 提升比较语义一致）
            var result = Translate(r => r.CreatedAt.Year == 2024.5);

            Assert.Equal("YEAR(CreatedAt) = @CreatedAt", result.WhereClause);
            var parameter = Assert.Single(result.Parameters);
            Assert.Equal(2024.5, parameter.Value);
        }

        [Fact]
        public void Translate_DatePartWithNullOrdering_Throws()
        {
            int? upperBound = null;

            Assert.Throws<InvalidOperationException>(() => Translate(r => r.DeletedAt!.Value.Year < upperBound));
        }

        [Fact]
        public void Translate_HourEqual_TranslatesToDatePartFunction()
        {
            var result = Translate(r => r.CreatedAt.Hour == 9);

            Assert.Equal("HOUR(CreatedAt) = @CreatedAt", result.WhereClause);
            var parameter = Assert.Single(result.Parameters);
            Assert.Equal("@CreatedAt", parameter.ParameterName);
            Assert.Equal(9, parameter.Value);
            Assert.Equal(DbType.Object, parameter.DbType);
        }

        [Fact]
        public void Translate_MinuteGreaterThan_TranslatesToDatePartFunction()
        {
            var result = Translate(r => r.CreatedAt.Minute > 30);

            Assert.Equal("MINUTE(CreatedAt) > @CreatedAt", result.WhereClause);
            Assert.Equal(30, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_SecondLessThanOrEqual_TranslatesToDatePartFunction()
        {
            var result = Translate(r => r.CreatedAt.Second <= 59);

            Assert.Equal("SECOND(CreatedAt) <= @CreatedAt", result.WhereClause);
            Assert.Equal(59, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_NullableColumnHour_TranslatesViaValueAccess()
        {
            // 可空日期列经 .Value 访问（C# 语法要求），翻译时剥去 .Value 直接作用于列
            var result = Translate(r => r.DeletedAt!.Value.Hour == 18);

            Assert.Equal("HOUR(DeletedAt) = @DeletedAt", result.WhereClause);
            Assert.Equal(18, Assert.Single(result.Parameters).Value);
        }

        #endregion

        #region 数值 Math 函数

        [Fact]
        public void Translate_MathAbsGreaterThan_TranslatesToAbsFunction()
        {
            // Math.Abs(int 列)：列侧函数包裹，值侧参数化
            var result = Translate(r => Math.Abs(r.Age) > 5);

            Assert.Equal("ABS(Age) > @Age", result.WhereClause);
            Assert.Equal(5, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_MathFloorEqual_TranslatesToFloorFunction()
        {
            // Math.Floor（double 重载）：方言函数包裹（FLOOR），值侧常量按折叠后的 double 类型参数化
            var result = Translate(r => Math.Floor((double)r.Age) == 5);

            Assert.Equal("FLOOR(Age) = @Age", result.WhereClause);
            Assert.Equal(5.0, Convert.ToDouble(Assert.Single(result.Parameters).Value));
        }

        [Fact]
        public void Translate_MathCeilingEqual_TranslatesToCeilingFunction()
        {
            // Math.Ceiling：方言函数包裹（CEILING）
            var result = Translate(r => Math.Ceiling((double)r.Age) == 5);

            Assert.Equal("CEILING(Age) = @Age", result.WhereClause);
            Assert.Equal(5.0, Convert.ToDouble(Assert.Single(result.Parameters).Value));
        }

        [Fact]
        public void Translate_MathSqrtGreaterThan_TranslatesToSqrtFunction()
        {
            // Math.Sqrt（int 列隐式转 double，转换节点剥离）：方言函数包裹（SQRT）
            var result = Translate(r => Math.Sqrt(r.Age) > 1);

            Assert.Equal("SQRT(Age) > @Age", result.WhereClause);
            Assert.Equal(1.0, Convert.ToDouble(Assert.Single(result.Parameters).Value));
        }

        [Fact]
        public void Translate_MathSignEqual_TranslatesToSignFunction()
        {
            // Math.Sign：重载按列类型精确匹配（int），方言函数包裹（SIGN）
            var result = Translate(r => Math.Sign(r.Age) == 1);

            Assert.Equal("SIGN(Age) = @Age", result.WhereClause);
            Assert.Equal(1, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_MathPowGreaterThan_TranslatesToPowerFunctionWithParameterizedExponent()
        {
            // Math.Pow 双参：列侧 POWER(Age, 指数参数)，指数（常量 2）参数化不内联
            var result = Translate(r => Math.Pow(r.Age, 2) > 5);

            Assert.Equal("POWER(Age, @Exponent) > @Age", result.WhereClause);
            Assert.Equal(2, result.Parameters.Count);
            Assert.Equal(2.0, Convert.ToDouble(result.Parameters[0].Value));
            Assert.Equal(5.0, Convert.ToDouble(result.Parameters[1].Value));
        }

        [Fact]
        public void Translate_MathPowWithClosureExponent_ParameterizesExponent()
        {
            // 指数为闭包值：与常量同待遇，一律参数化（永不内联）
            var exponent = 3;
            var result = Translate(r => Math.Pow(r.Age, exponent) > 5);

            Assert.Equal("POWER(Age, @Exponent) > @Age", result.WhereClause);
            Assert.Equal(2, result.Parameters.Count);
            Assert.Equal(3.0, Convert.ToDouble(result.Parameters[0].Value));
        }

        [Fact]
        public void Bcl_CharExponentEqualsItsCodePointAsDouble()
        {
            // 语言语义证明（不靠记忆推导）：C# char→double 是码点转换，'A' 与 65 同值，
            // 这是指数必须翻译期转为 double 的依据（SQL 侧字符转数值的语义与 C# 不同）
            Assert.Equal(Math.Pow(2, 'A'), Math.Pow(2, 65));
        }

        /// <summary>
        /// 指数"可赋给 double"的编译可达形态清单：每种形态一条用例，证明守卫白名单与 C# 编译器放行面逐项一致。
        /// 语言语义以测试锁定而非记忆推导；枚举须显式转换，编译器放行的形态已带转换节点（到达时是数值）。
        /// </summary>
        public static IEnumerable<object[]> MathPowDoubleAssignableExponents()
        {
            yield return new object[] { (Expression<Func<TranslatorRow, bool>>)(r => Math.Pow(r.Age, 3) > 5), 3.0 };
            yield return new object[] { (Expression<Func<TranslatorRow, bool>>)(r => Math.Pow(r.Age, 3L) > 5), 3.0 };
            yield return new object[] { (Expression<Func<TranslatorRow, bool>>)(r => Math.Pow(r.Age, 3) > 5), 3.0 };
            yield return new object[] { (Expression<Func<TranslatorRow, bool>>)(r => Math.Pow(r.Age, 3) > 5), 3.0 };
            yield return new object[] { (Expression<Func<TranslatorRow, bool>>)(r => Math.Pow(r.Age, 3u) > 5), 3.0 };
            yield return new object[] { (Expression<Func<TranslatorRow, bool>>)(r => Math.Pow(r.Age, 3ul) > 5), 3.0 };
            yield return new object[] { (Expression<Func<TranslatorRow, bool>>)(r => Math.Pow(r.Age, 3f) > 5), 3.0 };
            yield return new object[] { (Expression<Func<TranslatorRow, bool>>)(r => Math.Pow(r.Age, 3.5) > 5), 3.5 };
            yield return new object[] { (Expression<Func<TranslatorRow, bool>>)(r => Math.Pow(r.Age, 'A') > 5), 65.0 };
            yield return new object[] { (Expression<Func<TranslatorRow, bool>>)(r => Math.Pow(r.Age, (int)DayOfWeek.Friday) > 5), 5.0 };
            yield return new object[] { (Expression<Func<TranslatorRow, bool>>)(r => Math.Pow(r.Age, (double)3.5m) > 5), 3.5 };
        }

        [Theory]
        [MemberData(nameof(MathPowDoubleAssignableExponents))]
        public void Translate_MathPowExponent_DoubleAssignableFormsParameterizeAsDouble(
            Expression<Func<TranslatorRow, bool>> predicate, double expectedExponent)
        {
            var result = Translate(predicate);

            Assert.Equal("POWER(Age, @Exponent) > @Age", result.WhereClause);
            Assert.Equal(expectedExponent, Convert.ToDouble(result.Parameters[0].Value));
        }

        [Fact]
        public void Translate_MathPowWithColumnExponent_Throws()
        {
            // 指数为列不支持：POWER(colA, colB) 超出"列与值比较"的形态面
            var exception = Assert.Throws<NotSupportedException>(() => Translate(r => Math.Pow(r.Age, r.Score!.Value) > 1));

            Assert.Contains("指数不支持", exception.Message);
        }

        [Fact]
        public void Translate_CoalesceWithValueFallback_TranslatesToCoalesce()
        {
            // (x.Score ?? 0) > 5：COALESCE 包裹（SQL92，全方言同拼写），兜底值经转换链参数化，比较值参数名防重名
            var result = Translate(r => (r.Score ?? 0) > 5);

            Assert.Equal("COALESCE(Score, @Score) > @Score_2", result.WhereClause);
            Assert.Equal(2, result.Parameters.Count);
            Assert.Equal(0, result.Parameters[0].Value);
            Assert.Equal(5, result.Parameters[1].Value);
        }

        [Fact]
        public void Translate_CoalesceWithColumnFallback_TranslatesToCoalesce()
        {
            // (x.Score ?? x.Age) > 5：双列空合并，兜底列为直连列（零参数产生于空合并内，仅比较值参数化）
            var result = Translate(r => (r.Score ?? r.Age) > 5);

            Assert.Equal("COALESCE(Score, Age) > @Score", result.WhereClause);
            Assert.Equal(5, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_NestedCoalesce_Throws()
        {
            // 嵌套空合并链（a ?? b ?? 0）不在列槽面：右侧为 Coalesce 节点、解析不出列，按引用检测显式拒绝
            //（与嵌套 Math 等函数组合同一立场：列变换函数族一律一层）
            var exception = Assert.Throws<NotSupportedException>(() => Translate(r => (r.Score ?? (int?)r.Age ?? 0) > 5));

            Assert.Contains("右侧不支持", exception.Message);
        }

        [Fact]
        public void Translate_CoalesceOnConverterColumn_ConvertsFallbackToDbValue()
        {
            // 转换器列空合并：兜底值与比较值均经 ConvertToDb 与存储值同域（enc: 前缀）
            var result = Translate(r => (r.Token ?? "abc") == "x");

            Assert.Equal("COALESCE(Token, @Token) = @Token_2", result.WhereClause);
            Assert.Equal(2, result.Parameters.Count);
            Assert.Equal("enc:abc", result.Parameters[0].Value);
            Assert.Equal("enc:x", result.Parameters[1].Value);
        }

        [Fact]
        public void Translate_CoalesceWithClosureSides_FoldsAsValueSide()
        {
            // 左右均与谓词参数无关（纯闭包空合并）：交由求值路径折叠，不走 COALESCE 产物
            int? a = 1;
            var result = Translate(r => (a ?? 2) > 0);

            Assert.Equal("1 = 1", result.WhereClause);
        }

        [Fact]
        public void Translate_StringLength_TranslatesToLengthFunction()
        {
            // x.Name.Length == 5：Length 是属性访问（二级成员链），中性方言 LENGTH
            var result = Translate(r => r.Name.Length == 5);

            Assert.Equal("LENGTH(Name) = @Name", result.WhereClause);
            Assert.Equal(5, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_StringLengthWithSwappedComparison_TranslatesToLengthFunction()
        {
            // 0 < x.Name.Length：操作数交换翻转比较符
            var result = Translate(r => 0 < r.Name.Length);

            Assert.Equal("LENGTH(Name) > @Name", result.WhereClause);
        }

        [Fact]
        public void Translate_StringLengthOnConverterColumn_BindsCountValueRaw()
        {
            // 计数域：Length 的比较值原样绑定不经转换链（对齐 EF Core 的计数语义）
            var result = Translate(r => r.Token.Length == 3);

            Assert.Equal("LENGTH(Token) = @Token", result.WhereClause);
            Assert.Equal(3, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_MathAbsOnNullableColumnViaValue_TranslatesToAbsFunction()
        {
            // 可空数值列经 .Value 进入 Math 包裹：剥去 .Value 后按内层列翻译
            var result = Translate(r => Math.Abs(r.Score!.Value) > 5);

            Assert.Equal("ABS(Score) > @Score", result.WhereClause);
            Assert.Equal(5, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_MathRound_Throws()
        {
            // 白名单之外的 Math 方法（Math.Round 的银行家舍入与 SQL ROUND 语义分裂）：显式拒绝
            var exception = Assert.Throws<NotSupportedException>(() => Translate(r => Math.Round((double)r.Age) > 1));

            Assert.Contains("Round(", exception.Message);
        }

        [Fact]
        public void Translate_MathOnConverterColumn_BindsCountValueRaw()
        {
            // 计数域：Math 包裹列的数值比较值原样绑定不经转换链（long 属性经编码字符串存储，
            // 转换链收到比较值会抛类型异常，原样绑定对齐 EF Core 的计数语义）；
            // Math.Abs(long) 的比较值经编译器 Convert 节点提升为 long（5L）
            var result = Translate(r => Math.Abs(r.Amount) > 5);

            Assert.Equal("ABS(Amount) > @Amount", result.WhereClause);
            Assert.Equal(5L, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_MathOnNonNumericColumn_Throws()
        {
            // 手工构建的表达式树（Math.Abs 的重载约束使编译可达代码恒为数值列，非数值列仅经装箱桥接构造可达）：
            // 转换节点剥离后列类型为 string，按类型显式拒绝
            var parameter = Expression.Parameter(typeof(TranslatorRow), "r");
            var member = Expression.MakeMemberAccess(parameter, typeof(TranslatorRow).GetProperty(nameof(TranslatorRow.Name)));
            var call = Expression.Call(
                typeof(Math).GetMethod(nameof(Math.Abs), new[] { typeof(decimal) }),
                Expression.Convert(Expression.Convert(member, typeof(object)), typeof(decimal)));
            var predicate = Expression.Lambda<Func<TranslatorRow, bool>>(
                Expression.GreaterThan(call, Expression.Constant(5m)), parameter);

            var exception = Assert.Throws<NotSupportedException>(() => Translate(predicate));

            Assert.Contains("不是数值类型", exception.Message);
        }

        #endregion

        #region 可空列 HasValue

        [Fact]
        public void Translate_HasValue_TranslatesToIsNotNull()
        {
            var result = Translate(r => r.Score.HasValue);

            Assert.Equal("Score IS NOT NULL", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_NegatedHasValue_TranslatesToIsNull()
        {
            var result = Translate(r => !r.Score.HasValue);

            // NOT 语境提前识别 HasValue，直接化简为 IS NULL（免 NOT (IS NOT NULL) 双重否定包裹）
            Assert.Equal("Score IS NULL", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_HasValueOnNullableDateColumn_TranslatesToIsNotNull()
        {
            var result = Translate(r => r.DeletedAt.HasValue);

            Assert.Equal("DeletedAt IS NOT NULL", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_HasValueWithinLogicalCombination_TranslatesInline()
        {
            var result = Translate(r => r.IsActive && r.Score.HasValue);

            Assert.Equal("(IsActive = @IsActive AND Score IS NOT NULL)", result.WhereClause);
            var parameter = Assert.Single(result.Parameters);
            Assert.Equal("@IsActive", parameter.ParameterName);
            Assert.Equal(true, parameter.Value);
        }

        #endregion

        #region 参数名分配

        [Fact]
        public void Translate_SameColumnTwice_AllocatesSuffixedParameterName()
        {
            var result = Translate(r => r.Age > 18 && r.Age < 30);

            Assert.Equal("(Age > @Age AND Age < @Age_2)", result.WhereClause);
            Assert.Equal("@Age", result.Parameters[0].ParameterName);
            Assert.Equal("@Age_2", result.Parameters[1].ParameterName);
        }

        [Fact]
        public void Translate_SharedAllocator_AvoidsConflictWithSetSideNames()
        {
            // 模拟条件更新场景：SET 侧已占用 Age，WHERE 侧同名列参数追加后缀
            var sharedNames = new ParameterNameAllocator();
            sharedNames.Allocate("Age");

            var result = Translate(r => r.Age == 18, sharedNames);

            Assert.Equal("Age = @Age_2", result.WhereClause);
            Assert.Equal("@Age_2", Assert.Single(result.Parameters).ParameterName);
        }

        #endregion

        #region 不支持的表达式

        [Fact]
        public void Translate_ClosureBooleanPredicate_FoldsToConstantCondition()
        {
            // 闭包布尔变量作谓词：翻译期求值折叠为常量条件
            bool flag = true;

            var result = Translate(r => flag);

            Assert.Equal("1 = 1", result.WhereClause);
        }

        [Fact]
        public void Translate_ClosureBooleanAsLogicalOperand_FoldsToConstantCondition()
        {
            // 逻辑运算的操作数为闭包布尔：同样折叠为常量条件
            bool flag = false;

            var result = Translate(r => r.IsActive && flag);

            Assert.Contains("1 = 0", result.WhereClause);
        }

        [Fact]
        public void Translate_ArithmeticOnColumn_Throws()
        {
            Assert.Throws<NotSupportedException>(() => Translate(r => r.Age + 1 > 10));
        }

        [Fact]
        public void Translate_NestedMemberPath_Throws()
        {
            // Millisecond 不在日期部分白名单（仅 Year/Month/Day/Date/Hour/Minute/Second），仍按嵌套成员路径显式失败
            Assert.Throws<NotSupportedException>(() => Translate(r => r.CreatedAt.Millisecond == 5));
        }

        [Fact]
        public void Translate_UnmappedMember_Throws()
        {
            Assert.Throws<InvalidOperationException>(() => Translate(r => r.Note == "x"));
        }

        [Fact]
        public void Translate_UnsupportedMethod_Throws()
        {
            // Substring 不在字符串方法白名单（Contains/StartsWith/EndsWith/IsNullOrEmpty/IsNullOrWhiteSpace/字符串变换族）
            Assert.Throws<NotSupportedException>(() => Translate(r => r.Name.Substring(0, 2) == "A"));
        }

        [Fact]
        public void Translate_StringMethodWithComparisonArgument_Throws()
        {
            Assert.Throws<NotSupportedException>(() => Translate(r => r.Name.StartsWith("A", StringComparison.Ordinal)));
        }

        [Fact]
        public void Translate_BothSidesNonColumn_FoldsToConstantCondition()
        {
            var age = 18;

            // 两侧均非实体列的恒定比较：折叠为常量条件
            var result = Translate(r => age == 19);

            Assert.Equal("1 = 0", result.WhereClause);
        }

        #endregion

        #region 形态矩阵回归

        [Fact]
        public void Translate_LongValueOnIntColumn_ParameterizesAsLongValue()
        {
            // int 列 vs long 字面值：编译器把列提升为 long 后比较，值按列类型对齐为 Int32（与列同型，避免严格方言的类型不匹配）
            var result = Translate(r => r.Age == 18L);

            Assert.Equal("Age = @Age", result.WhereClause);
            var parameter = Assert.Single(result.Parameters);
            Assert.Equal(18, Assert.IsType<int>(parameter.Value));
        }

        [Fact]
        public void Translate_EnumValueOnIntColumn_ConvertsToUnderlyingValue()
        {
            // (RowStatus)x.Id == RowStatus.Locked：列侧显式转换被 StripConversions 剥离，值侧枚举按底层整数参数化
            var result = Translate(r => (RowStatus)r.Id == RowStatus.Locked);

            Assert.Equal("Id = @Id", result.WhereClause);
            Assert.Equal(1, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_DeferredLinqContains_TranslatesToInAfterEvaluation()
        {
            // 延迟 LINQ 的 ids.Where(...).Contains(x.Id)：值侧子树整体求值（含嵌套 lambda 与延迟枚举）后按元素展开
            var ids = new List<int> { 1, 2, 3, 4 };

            var result = Translate(r => ids.Where(i => i > 2).Contains(r.Id));

            Assert.Equal("Id IN (@Id_0, @Id_1)", result.WhereClause);
            Assert.Equal(3, result.Parameters[0].Value);
            Assert.Equal(4, result.Parameters[1].Value);
        }

        [Fact]
        public void Translate_ValueSideConditional_FoldsToSingleParameter()
        {
            // 值侧条件表达式：不引用实体参数，整体求值后参数化
            var useShort = true;

            var result = Translate(r => r.Name == (useShort ? "a" : "b"));

            Assert.Equal("Name = @Name", result.WhereClause);
            Assert.Equal("a", Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_ValueSideInterpolation_FoldsToSingleParameter()
        {
            // 值侧字符串插值（string.Format 调用）：整体求值后参数化
            var prefix = "pre";

            var result = Translate(r => r.Name == $"{prefix}_sfx");

            Assert.Equal("Name = @Name", result.WhereClause);
            Assert.Equal("pre_sfx", Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_NullableBoolColumnComparedToTrue_Parameterizes()
        {
            var result = Translate(r => r.IsApproved == true);

            Assert.Equal("IsApproved = @IsApproved", result.WhereClause);
            Assert.Equal(true, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_CastToBoolOnNullableBoolColumn_TranslatesAsBoolPredicate()
        {
            // (bool)x.IsApproved：可空布尔列的显式转换透传后仍走布尔列谓词分支（[Col] = @p），NULL 行排除与 C# 一致
            var result = Translate(r => (bool)r.IsApproved!);

            Assert.Equal("IsApproved = @IsApproved", result.WhereClause);
            Assert.Equal(true, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_HasValueOnNullableBoolColumn_TranslatesToIsNotNull()
        {
            var result = Translate(r => r.IsApproved.HasValue);

            Assert.Equal("IsApproved IS NOT NULL", result.WhereClause);
        }

        [Fact]
        public void Translate_HasValueEqualToTrue_TranslatesToIsNotNull()
        {
            // 比较位置的 HasValue 布尔比较：Equal(true) 化简为 IS NOT NULL（与谓词位置语义一致）
            var result = Translate(r => r.Score.HasValue == true);

            Assert.Equal("Score IS NOT NULL", result.WhereClause);
        }

        [Fact]
        public void Translate_HasValueEqualsCall_TranslatesToIsNotNull()
        {
            // HasValue.Equals(true)：bool.Equals 在值比较白名单，改写 Equal 后经 HasValue 比较化简，与 == true 一致
            var result = Translate(r => r.Score.HasValue.Equals(true));

            Assert.Equal("Score IS NOT NULL", result.WhereClause);
        }

        [Fact]
        public void Translate_HasValueNotEqualToClosureFalse_TranslatesToIsNotNull()
        {
            // NotEqual(false) 同样是 IS NOT NULL；值侧闭包布尔先求值再分派
            bool flag = false;

            var result = Translate(r => r.Score.HasValue != flag);

            Assert.Equal("Score IS NOT NULL", result.WhereClause);
        }

        [Fact]
        public void Translate_HasValueEqualToFalse_TranslatesToIsNull()
        {
            var result = Translate(r => r.Score.HasValue == false);

            Assert.Equal("Score IS NULL", result.WhereClause);
        }

        [Fact]
        public void Translate_NullableValueUnwrap_TranslatesAsInnerColumnComparison()
        {
            // 可空列 .Value 解包：剥离后按内层列翻译（null 语义与 SQL 三值逻辑一致，NULL 行不命中）
            var result = Translate(r => r.Score!.Value > 80);

            Assert.Equal("Score > @Score", result.WhereClause);
            Assert.Equal(80, result.Parameters[0].Value);
        }

        [Fact]
        public void Translate_NullableBoolValueUnwrapAsPredicate_TranslatesAsBoolColumnPredicate()
        {
            // 可空布尔列 .Value 直接作谓词：剥离后走布尔列谓词分支（与 (bool)x.IsApproved 的透传语义一致）
            var result = Translate(r => r.IsApproved!.Value);

            Assert.Equal("IsApproved = @IsApproved", result.WhereClause);
            Assert.Equal(true, result.Parameters.Single().Value);
        }

        [Fact]
        public void Translate_ByteArrayColumnComparison_ParameterizesByteArray()
        {
            var payload = new byte[] { 1, 2, 3 };

            var result = Translate(r => r.Payload == payload);

            Assert.Equal("Payload = @Payload", result.WhereClause);
            var parameter = Assert.Single(result.Parameters);
            Assert.Equal(payload, parameter.Value);
        }

        [Fact]
        public void Translate_TypeAsOnColumn_StrippedForPlainComparison()
        {
            // 列侧 as 转换（TypeAs 节点）被 StripConversions 剥离，按直连列与值比较
            var name = "Alice";

            var result = Translate(r => r.Name == (object)name);

            Assert.Equal("Name = @Name", result.WhereClause);
            Assert.Equal("Alice", Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_ConvertCheckedOnColumn_StrippedForPlainComparison()
        {
            // checked 上下文的显式转换（ConvertChecked）同样剥离，按整列与值比较
            var result = Translate(r => checked((short)r.Id) == 5);

            Assert.Equal("Id = @Id", result.WhereClause);
            Assert.Equal(5, Assert.Single(result.Parameters).Value);
        }

        #endregion

        #region 有损舍入防护（浮点/decimal 谓词值）

        [Fact]
        public void Translate_FractionalDoubleOnIntColumn_KeepsOriginalValue()
        {
            // r.Age == 3.7：Age 提升为 double 与常量比较，值带非零小数部分，若转为 int 会静默舍入成 4，
            // WHERE Age = 4 改写匹配行集（错数据）。防护保持原值 3.7 交数据库隐式比较（自然不命中，与手写 SQL 一致）
            var result = Translate(r => r.Age == 3.7);

            Assert.Equal("Age = @Age", result.WhereClause);
            var parameter = Assert.Single(result.Parameters);
            Assert.Equal(3.7, Assert.IsType<double>(parameter.Value));
        }

        [Fact]
        public void Translate_FractionalClosureDoubleOnIntColumn_KeepsOriginalValue()
        {
            // 闭包 double 变量是最真实的触发形态（配置阈值/计算值在运行时到达）
            double limit = 3.7;

            var result = Translate(r => r.Age == limit);

            Assert.Equal("Age = @Age", result.WhereClause);
            Assert.Equal(3.7, Assert.IsType<double>(Assert.Single(result.Parameters).Value));
        }

        [Fact]
        public void Translate_FractionalDecimalOnIntColumn_KeepsOriginalValue()
        {
            // decimal 源同族防护：37.5 不得被舍入成 38
            var result = Translate(r => r.Age == 37.5m);

            Assert.Equal("Age = @Age", result.WhereClause);
            Assert.Equal(37.5m, Assert.IsType<decimal>(Assert.Single(result.Parameters).Value));
        }

        [Fact]
        public void Translate_FractionalFloatOnIntColumn_KeepsOriginalValue()
        {
            // float 源同族防护
            var result = Translate(r => r.Age == 3.7f);

            Assert.Equal("Age = @Age", result.WhereClause);
            Assert.Equal(3.7f, Assert.IsType<float>(Assert.Single(result.Parameters).Value));
        }

        [Fact]
        public void Translate_IntegralDoubleOnIntColumn_NormalizesLosslessly()
        {
            // 42.0 无小数部分：无损对齐为 int 42（与列同型，保留索引比较；拦截它反而误伤合法写法）
            var result = Translate(r => r.Age == 42.0);

            Assert.Equal("Age = @Age", result.WhereClause);
            Assert.Equal(42, Assert.IsType<int>(Assert.Single(result.Parameters).Value));
        }

        [Fact]
        public void Translate_FractionalDoubleOnNullableIntColumn_KeepsOriginalValue()
        {
            // 可空 int 列同防护（可空解包后走同一守卫）
            var result = Translate(r => r.Score == 3.7);

            Assert.Equal("Score = @Score", result.WhereClause);
            Assert.Equal(3.7, Assert.IsType<double>(Assert.Single(result.Parameters).Value));
        }

        [Fact]
        public void Translate_FractionalDoubleWithComparisonOperator_KeepsOriginalValue()
        {
            // 守卫在 ConvertToDb 值转换层，与比较运算符无关（>、<、>= 同理）
            var result = Translate(r => r.Age > 3.7);

            Assert.Equal("Age > @Age", result.WhereClause);
            Assert.Equal(3.7, Assert.IsType<double>(Assert.Single(result.Parameters).Value));
        }

        #endregion

        #region 补充覆盖（Equals / Not / IN / HasValue / Math / 比较与恒定边角）

        [Fact]
        public void Translate_EqualsWithClosureValue_IsParameterized()
        {
            // 实例 Equals 的闭包非 null 值：与 == 闭包同路求值参数化（不内联）
            var cutoff = new DateTime(2024, 6, 1);

            var result = Translate(r => r.CreatedAt.Equals(cutoff));

            Assert.Equal("CreatedAt = @CreatedAt", result.WhereClause);
            Assert.Equal(cutoff, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_WidenedLongEqualsCall_ParameterizesAsColumnValue()
        {
            // x.Age.Equals(5L)：long 实参经装箱绑定 Equals，求值后按接收者类型还原转换节点（long→int），参数值转为列同型 int 5
            var result = Translate(r => r.Age.Equals(5L));

            Assert.Equal("Age = @Age", result.WhereClause);
            Assert.Equal(5, Assert.IsType<int>(Assert.Single(result.Parameters).Value));
        }

        [Fact]
        public void Translate_ReferenceColumnEqualsNull_TranslatesToIsNull()
        {
            // 引用类型列的 Equals(null)（装箱绑定 Equals(object)）：null 实参改写为 == null 规范形态产出 IS NULL
            var result = Translate(r => r.Name.Equals(null));

            Assert.Equal("Name IS NULL", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_EnumAsStringColumnEquals_TranslatesByStoredName()
        {
            // EnumAsString 列的枚举 Equals：参数值经列转换链为存储名称字符串（"Locked"），与底层整数无关
            var result = Translate(r => r.Level.Equals(RowStatus.Locked));

            Assert.Equal("Level = @Level", result.WhereClause);
            Assert.Equal("Locked", Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_IncompatibleValueSideEquals_Throws()
        {
            // 值侧类型不兼容（string 实参对 int 列）：改写按接收者类型还原 Convert(string→int) 无 coercion，构建期显式失败
            Assert.Throws<InvalidOperationException>(() => Translate(r => r.Id.Equals("abc")));
        }

        [Fact]
        public void Translate_IncompatibleColumnSideEquals_Throws()
        {
            // 列侧类型不兼容（string 列实参对 int 接收者）：改写类型对齐时 Convert 构造显式失败，不得产出跨类型列比较
            Assert.Throws<InvalidOperationException>(() => Translate(r => r.Age.Equals(r.Name)));
        }

        [Fact]
        public void Translate_NegatedEquals_WrapsWithNot()
        {
            // NOT 语境的实例 Equals：改写为等值比较后由 NOT 括号包裹
            var result = Translate(r => !r.Name.Equals("abc"));

            Assert.Equal("NOT (Name = @Name)", result.WhereClause);
            Assert.Equal("abc", Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_HasValueNotEqualToTrue_TranslatesToIsNull()
        {
            // 比较位置的 HasValue 与 true 不等：NotEqual(true) 与 Equal(false) 一样化简为 IS NULL
            var result = Translate(r => r.Score.HasValue != true);

            Assert.Equal("Score IS NULL", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_NegatedHasValueComparison_WrapsWithNot()
        {
            // NOT 包裹 HasValue 布尔比较（双重否定）：操作数不是 HasValue 成员本身，外层常规 NOT 括号包裹
            var result = Translate(r => !(r.Score.HasValue == true));

            Assert.Equal("NOT (Score IS NOT NULL)", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_NegatedContains_WrapsWithNot()
        {
            // NOT 语境的 LIKE 匹配方法：LIKE 子句整体括号包裹于 NOT
            var result = Translate(r => !r.Name.Contains("a"));

            Assert.Equal("NOT (Name LIKE @Name ESCAPE '!')", result.WhereClause);
            Assert.Equal("%a%", Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_NegatedContainsWithNullElement_WrapsDisjunctionWithNot()
        {
            // NOT 与含 null 元素集合组合：IN OR IS NULL 析取自带括号，外层 NOT 再包裹（验证组合优先级）
            var ids = new List<int?> { 42, null };

            var result = Translate(r => !ids.Contains(r.Id));

            Assert.Equal("NOT ((Id IN (@Id_0) OR Id IS NULL))", result.WhereClause);
            var parameter = Assert.Single(result.Parameters);
            Assert.Equal("@Id_0", parameter.ParameterName);
            Assert.Equal(42, parameter.Value);
        }

        [Fact]
        public void Translate_NegatedIsNullOrWhiteSpace_DeMorganPositiveForm()
        {
            // 取反形态按 De Morgan 展开为 AND 正形（col IS NOT NULL AND TRIM判定 <> ''），免双重否定包裹；空串内联 ''
            var result = Translate(r => !string.IsNullOrWhiteSpace(r.Name));

            Assert.Equal("(Name IS NOT NULL AND LTRIM(RTRIM(Name)) <> '')", result.WhereClause);
            Assert.Empty(result.Parameters);
        }

        [Fact]
        public void Translate_DoubleNegatedBoolColumn_WrapsNestedNot()
        {
            // !!x.IsActive（C# 合法双重否定）：逐层 NOT 括号包裹，语义等价
            var result = Translate(r => !!r.IsActive);

            Assert.Equal("NOT (NOT (IsActive = @IsActive))", result.WhereClause);
            Assert.Equal(true, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_EnumerableContainsStaticCall_TranslatesToInExpansion()
        {
            // 显式静态扩展调用 Enumerable.Contains(ids, x.Id)：与实例形态同路 IN 展开
            var ids = new List<int> { 7, 8 };

            var result = Translate(r => Enumerable.Contains(ids, r.Id));

            Assert.Equal("Id IN (@Id_0, @Id_1)", result.WhereClause);
            Assert.Equal(2, result.Parameters.Count);
        }

        [Fact]
        public void Translate_SingleElementIn_TranslatesToInExpansion()
        {
            // 单元素集合：IN 展开为单参数（不退化为等值比较，保持统一形态）
            var ids = new List<int> { 9 };

            var result = Translate(r => ids.Contains(r.Id));

            Assert.Equal("Id IN (@Id_0)", result.WhereClause);
            var parameter = Assert.Single(result.Parameters);
            Assert.Equal("@Id_0", parameter.ParameterName);
            Assert.Equal(9, parameter.Value);
        }

        [Fact]
        public void Translate_EnumAsStringColumnIn_TranslatesByStoredNames()
        {
            // EnumAsString 列的 IN 展开：元素逐个经列转换链参数化为存储名称字符串
            var levels = new List<RowStatus> { RowStatus.Locked, RowStatus.Normal };

            var result = Translate(r => levels.Contains(r.Level));

            Assert.Equal("Level IN (@Level_0, @Level_1)", result.WhereClause);
            Assert.Equal(2, result.Parameters.Count);
            Assert.Equal("Locked", result.Parameters[0].Value);
            Assert.Equal("Normal", result.Parameters[1].Value);
        }

        [Fact]
        public void Translate_ContainsEmptyString_TranslatesToDoubleWildcard()
        {
            // 空串模式：无通配符可转义，Contains 形态包裹为 %%（ESCAPE 子句保持统一发射）
            var result = Translate(r => r.Name.Contains(""));

            Assert.Equal("Name LIKE @Name ESCAPE '!'", result.WhereClause);
            Assert.Equal("%%", Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_MathSignOnNullableColumnViaValue_TranslatesToSignFunction()
        {
            // Math.Sign 应用于可空数值列的 .Value：剥去 .Value 后按内层列翻译
            var result = Translate(r => Math.Sign(r.Score!.Value) == 1);

            Assert.Equal("SIGN(Score) = @Score", result.WhereClause);
            Assert.Equal(1, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_MathPowWithFractionalExponent_ParameterizesExponent()
        {
            // Math.Pow 小数指数（0.5 即开方）：指数一律参数化（常量与闭包同待遇），值侧照常参数化
            var result = Translate(r => Math.Pow(r.Age, 0.5) > 1);

            Assert.Equal("POWER(Age, @Exponent) > @Age", result.WhereClause);
            Assert.Equal(2, result.Parameters.Count);
            Assert.Equal(0.5, result.Parameters[0].Value);
            Assert.Equal(1.0, Convert.ToDouble(result.Parameters[1].Value));
        }

        [Fact]
        public void Translate_GuidClosureComparison_IsParameterized()
        {
            // Guid 闭包比较：与 byte[] 等引用值类型同路参数化，不内联
            var uid = Guid.Parse("2b1c9a7e-3f4d-4a5b-8c9d-0e1f2a3b4c5d");

            var result = Translate(r => r.Uid == uid);

            Assert.Equal("Uid = @Uid", result.WhereClause);
            Assert.Equal(uid, Assert.Single(result.Parameters).Value);
        }

        [Fact]
        public void Translate_ClosureBooleanPredicateFalse_FoldsToConstantCondition()
        {
            // 闭包布尔 false 作谓词：翻译期求值折叠为恒假条件
            bool flag = false;

            var result = Translate(r => flag);

            Assert.Equal("1 = 0", result.WhereClause);
        }

        [Fact]
        public void Translate_NegatedClosureBoolean_FoldsToConstantCondition()
        {
            // NOT 包裹的恒定谓词：整体不引用谓词参数，入口恒定折叠先行（NOT 未触达）
            bool flag = true;

            var result = Translate(r => !flag);

            Assert.Equal("1 = 0", result.WhereClause);
        }

        [Fact]
        public void Translate_BareParameterPredicate_Throws()
        {
            // 手工构建参数原始表达式作谓词体（引用谓词参数本身，绕过恒定折叠）：节点白名单显式拒绝，不产出垃圾 SQL
            var parameter = Expression.Parameter(typeof(bool), "flag");
            var predicate = Expression.Lambda<Func<bool, bool>>(parameter, parameter);

            var translator = new WhereClauseTranslator(
                EntityMetadataCache.GetMetadata(typeof(TranslatorRow)),
                new NeutralDialect(),
                new PrefixOnlyParameterBuilder(),
                new ParameterNameAllocator());

            var exception = Assert.Throws<NotSupportedException>(() => translator.Translate(predicate));

            Assert.Contains("谓词表达式不支持", exception.Message);
        }

        #endregion
    }
}
