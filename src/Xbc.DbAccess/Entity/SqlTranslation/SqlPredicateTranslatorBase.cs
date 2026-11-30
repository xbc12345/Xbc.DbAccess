using System.Collections;
using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using Xbc.DbAccess.Common;

namespace Xbc.DbAccess.Entity
{
    /// <summary>
    /// SQL 谓词翻译器的统一骨架（<see cref="WhereClauseTranslator"/> 与 <see cref="AggregateSqlTranslator.HavingTranslator"/> 的共享基础设施）。
    /// <para>单次翻译守卫、谓词参数与引用检测器初始化、各节点类型的谓词访问骨架（逻辑运算括号包裹、比较运算共享流程、HasValue/布尔裸谓词/
    /// Equals 改写识别）与比较操作数解析模板（节点类型互斥分派，分支按常用度排序）单点实现。</para>
    /// <para>语境差异（列解析）经抽象成员下沉子类、操作数解析的语境兜底落点经虚钩子注入，拒绝消息由本类统一承载。</para>
    /// <para>实例仅支持单次 TranslateCore 调用（文本与参数在实例字段上累积），调用方每次翻译新建实例。</para>
    /// </summary>
    internal abstract class SqlPredicateTranslatorBase : ExpressionVisitor
    {
        /// <summary>string.Trim 无参实例方法（判空改写合成的判定调用；转换器列同为存储域 TRIM，空串参数经转换链同域）。</summary>
        private static readonly MethodInfo StringTrimMethod = typeof(string).GetMethod("Trim", Type.EmptyTypes);

        // 单次翻译守卫：文本与参数在实例字段上累积，二次调用会拼出语义错误的 SQL（非崩溃而是错数据），见 TranslateCore
        private bool translated;

        /// <summary>实体元数据（列解析）。</summary>
        protected readonly EntityMetadata metadata;

        /// <summary>SQL 方言（标识符引用）。</summary>
        protected readonly ISqlDialect sqlDialect;

        /// <summary>参数构建器（创建带提供程序前缀的 DbParameter，SQL 文本直接引用其 ParameterName）。</summary>
        protected readonly IDbParameterBuilder parameterBuilder;

        /// <summary>参数名分配器（与同语句其他参数共享名域）。</summary>
        protected readonly ParameterNameAllocator parameterNameAllocator;

        /// <summary>翻译产出的 SQL 片段构建器。</summary>
        protected readonly StringBuilder sql = new StringBuilder();

        /// <summary>翻译产出的参数清单。</summary>
        protected readonly List<DbParameter> parameters = new List<DbParameter>();

        /// <summary>谓词 lambda 参数（WHERE 的 x / HAVING 的 g），随翻译一并初始化。</summary>
        protected ParameterExpression predicateParameter;

        /// <summary>参数引用检测器，随 predicateParameter 一并初始化，单次翻译内跨多次求值复用。</summary>
        protected ParameterReferenceDetector referenceDetector;

        /// <summary>
        /// 初始化谓词翻译骨架。
        /// </summary>
        /// <param name="metadata">实体元数据。</param>
        /// <param name="sqlDialect">SQL 方言（提供标识符引用与单语句参数上限）。</param>
        /// <param name="parameterBuilder">参数构建器（创建带提供程序前缀的 DbParameter，SQL 文本直接引用其 ParameterName）。</param>
        /// <param name="parameterNameAllocator">参数名分配器（与同语句其他参数共享名域）。</param>
        protected SqlPredicateTranslatorBase(
            EntityMetadata metadata,
            ISqlDialect sqlDialect,
            IDbParameterBuilder parameterBuilder,
            ParameterNameAllocator parameterNameAllocator)
        {
            this.metadata = metadata ?? throw new ArgumentNullException(nameof(metadata));
            this.sqlDialect = sqlDialect ?? throw new ArgumentNullException(nameof(sqlDialect));
            this.parameterBuilder = parameterBuilder ?? throw new ArgumentNullException(nameof(parameterBuilder));
            this.parameterNameAllocator = parameterNameAllocator ?? throw new ArgumentNullException(nameof(parameterNameAllocator));
        }

        #region 翻译模板
        /// <summary>
        /// 翻译模板（各步骤注释详述）：单次守卫 → 参数校验 → 初始化 → 谓词访问 → 空产出兜底；
        /// 调用方将产物包装为各自的结果类型。
        /// </summary>
        /// <param name="predicate">谓词表达式（单参数 lambda）。</param>
        /// <returns>条件片段与参数清单。</returns>
        /// <exception cref="InvalidOperationException">实例重复翻译（状态类错误）。</exception>
        /// <exception cref="NotSupportedException">参数数不符、谓词未产出有效条件等形态类错误。</exception>
        protected (string Fragment, List<DbParameter> Parameters) TranslateCore(LambdaExpression predicate)
        {
            // 单次使用契约的运行时守卫：二次调用会把两段条件拼成语义错误的 SQL（静默错数据），转为显式异常
            if (translated)
                throw new InvalidOperationException("谓词翻译器实例仅支持单次 Translate 调用（文本与参数在实例字段上累积，重复调用会拼接出语义错误的 SQL），请每次翻译新建实例。");

            if (predicate.Parameters.Count != 1)
                throw new NotSupportedException($"谓词表达式只支持一个参数，实际包含 {predicate.Parameters.Count} 个。");

            translated = true;
            predicateParameter = predicate.Parameters[0];
            referenceDetector = new ParameterReferenceDetector(predicateParameter);
            VisitPredicate(predicate.Body);

            // 兜底断言：未覆写的节点形态会静默产出空 SQL（Visit 仅递归子节点），空条件会被调用方
            // 当作"无条件"省略子句（查询静默全表、条件写发出非法 SQL），在此显式拦截
            if (sql.Length == 0)
                throw new NotSupportedException($"谓词表达式 '{predicate.Body}' 未产出有效的 SQL 条件。");

            return (sql.ToString(), parameters);
        }

        /// <summary>
        /// 谓词入口统一骨架（各步骤注释详述）：恒定谓词折叠先行 → 常规访问兜底分派。
        /// </summary>
        /// <param name="expression">谓词位置的表达式。</param>
        protected void VisitPredicate(Expression expression)
        {
            // ① 恒定谓词折叠：完全不引用谓词参数的表达式（x => flag、x => true、x => 1 > 2）过滤结果与数据库无关，
            // 在翻译期求值折叠为常量条件（1 = 1 / 1 = 0），命中即完成翻译；非布尔求值结果显式拒绝（手搭树可达，常规代码由编译器类型系统挡住）
            //（逻辑运算嵌套的操作数也经本入口访问，嵌套位置的恒定子树同样覆盖）
            if (!referenceDetector.Detect(expression))
            {
                var value = expression.Evaluate();
                if (value is not bool flag)
                    throw new NotSupportedException($"谓词 '{expression}' 的求值结果不是布尔值（实际为 '{value?.GetType()?.ToString() ?? "null"}'），无法折叠为过滤条件。");

                sql.Append(flag ? "1 = 1" : "1 = 0");
                return;
            }

            // ② 常规访问兜底：member/binary/unary/method call 经各自骨架分派（判空改写、HasValue 改写、Equals 改写、
            // 逻辑比较组合、语境方法等），未识别形态在骨架尾部语境化拒绝
            Visit(expression);
        }

        /// <summary>
        /// 尝试将裸列成员访问表达式解析为列元数据（仅直连列形态，含可空列 .Value 解包；不含字符串变换、日期部分、聚合等派生形态）：
        /// HasValue 通用识别与布尔列裸谓词的内层解析落点，语境差异（WHERE 直连实体列 / HAVING 键列引用）经子类实现。
        /// </summary>
        /// <param name="expression">待解析表达式（实现内部剥离编译器转换节点）。</param>
        /// <returns>命中的列元数据；非语境列形态时返回 null，交回调用方按常规路径处理。</returns>
        protected abstract ColumnMetadata TryResolveColumn(Expression expression);
        #endregion

        #region 二元表达式
        /// <summary>
        /// 谓词位置的二元骨架（各步骤注释详述）：① 逻辑括号递归 → ② 比较共享流程 → ③ 其余显式拒绝。
        /// </summary>
        /// <param name="node">二元表达式。</param>
        /// <returns>原节点（翻译产物累积在 sql 上）。</returns>
        protected override Expression VisitBinary(BinaryExpression node)
        {
            // ① 逻辑运算总是加括号，保证与 C# 运算符优先级一致的嵌套语义；操作数按谓词位置访问
            if (node.NodeType == ExpressionType.AndAlso || node.NodeType == ExpressionType.OrElse)
            {
                sql.Append('(');
                VisitPredicate(node.Left);
                sql.Append(node.NodeType == ExpressionType.AndAlso ? " AND " : " OR ");
                VisitPredicate(node.Right);
                sql.Append(')');
                return node;
            }

            // ② 比较运算交共享流程（HasValue 布尔比较在流程入口改写为谓词同款形态先行化简）：仅比较形态到达此处，
            // 其余二元形态直落 ③ 能力边界拒绝
            switch (node.NodeType)
            {
                case ExpressionType.Equal:
                case ExpressionType.NotEqual:
                case ExpressionType.LessThan:
                case ExpressionType.LessThanOrEqual:
                case ExpressionType.GreaterThan:
                case ExpressionType.GreaterThanOrEqual:
                    TranslateComparisonCore(node);
                    return node;
                    // 其他二元形态（按位与/或等算术位运算）落到底部能力边界拒绝
            }

            // ③ 二元形态是能力边界，显式拒绝
            throw new NotSupportedException($"谓词表达式不支持二元运算 '{node}'，仅支持比较与逻辑运算。");
        }

        /// <summary>
        /// 翻译比较运算的共享流程（各步骤注释带 WHERE/HAVING 两侧示例，编号与流程顺序对应）：
        /// HasValue 改写先行 → 操作数解析 → 双列直拼/单侧交换/常量折叠 → null 特判 → 空串内联 → 参数化收尾。
        /// </summary>
        /// <param name="node">比较二元表达式。</param>
        protected void TranslateComparisonCore(BinaryExpression node)
        {
            // ⓪ HasValue 布尔比较改写为与 null 的比较（x.Score.HasValue == true → x.Score != null、
            // == false → x.Score == null，可空值语义恒等式）：改写为纯表达式替换后重入通用流程，
            // 由 null 特判（⑥）产出判空文本，下游零 HasValue 识别
            if (TryRewriteHasValueComparison(node))
                return;

            // ① 解析两侧操作数（语境单侧解析各调一次：列/聚合/键列侧返回操作数，常量/闭包侧返回 null）：
            // WHERE 例：x.Age >= 18 → left=[Age]、right=null；x.Name.ToLower() == "abc" → left=LOWER([Name])、right=null；
            // HAVING 例：5 <= g.Count() → left=null、right=COUNT(*)
            var left = TryResolveComparisonOperand(node.Left);
            var right = TryResolveComparisonOperand(node.Right);

            // ③ 双操作数直拼，无需参数（WHERE 直连列/变换列/日期部分、HAVING 键列/聚合，含混合组合）。
            // WHERE 例：x.CreatedAt > x.UpdatedAt、x.Name.ToLower() == x.Nick.ToLower() → LOWER([Name]) = LOWER([Nick])；
            // HAVING 例：SUM(x.Amount) > g.Key.Threshold
            if (left != null && right != null)
            {
                sql.Append($"{left.Sql} {GetOperator(node.NodeType)} {right.Sql}");
                return;
            }

            PredicateOperand operand;
            Expression valueExpression;
            string comparisonOperator;

            // ④ 单操作数：列/聚合留在左侧、值表达式放到右侧，列在右侧时走下一分支交换翻转。
            // WHERE 例：x.Age >= 18 → operand=[Age]、value=18、op=">="；
            // HAVING 例：SUM(x.Amount) > 100 → operand=SUM([Amount])、value=100、op=">"
            if (left != null)
            {
                operand = left;
                valueExpression = node.Right;
                comparisonOperator = GetOperator(node.NodeType);
            }
            else if (right != null)
            {
                // 操作数交换：18 < x.Age 翻译为 x.Age > 18，保证列在左侧、值在右侧
                operand = right;
                valueExpression = node.Left;
                comparisonOperator = GetOperator(node.NodeType, swapOperands: true);
            }
            else
            {
                // ⑤ 两侧均非列/聚合：恒定比较（完全不引用谓词参数，如 1 > 2）已被入口 ① 折叠，到达此处必有一侧引用谓词参数却
                // 解析失败（列上的算术运算、嵌套成员路径等）属能力边界，中性消息显式拒绝。
                // WHERE 例：x.Age + 1 > 18（算术）、r.CreatedAt.Millisecond == 5（嵌套路径）；
                // HAVING 例：g.Count() + 1 > 5（值侧引用分组参数经 Evaluate 守卫拒绝）
                var referencingSide = referenceDetector.Detect(node.Left) ? node.Left : node.Right;
                throw new NotSupportedException($"比较运算不支持引用谓词参数的子表达式 '{referencingSide}'，值侧请使用常量或闭包变量。");
            }

            // ⑥ 值侧求值：常量直接取值、闭包变量编译求值（闭包值一律参数化、永不内联进 SQL）。
            // WHERE 例：status == _draftStatus（闭包枚举）→ 求值得到枚举值，待参数化
            if (referenceDetector.Detect(valueExpression))
                throw new NotSupportedException($"谓词表达式不支持引用谓词参数的子表达式 '{valueExpression}'，值侧请使用常量或闭包变量。");

            // ⑦ null 特判：SQL 中 "= null" 恒为 UNKNOWN（永远不会命中），等于/不等于翻译为 IS [NOT] NULL，
            // 大小比较恒 UNKNOWN（> null、<= null 不命中任何行）经语境 hook 拒绝。
            // WHERE 例：x.DeletedAt == null → [DeletedAt] IS NULL、x.DeletedAt != null → [DeletedAt] IS NOT NULL；
            // HAVING 例：g.Max(x => x.Balance) != null → [Balance] IS NOT NULL
            var value = valueExpression.Evaluate();
            if (value == null || value == DBNull.Value)
            {
                if (comparisonOperator == "=")
                {
                    sql.Append(operand.Sql).Append(" IS NULL");
                    return;
                }

                if (comparisonOperator == "<>")
                {
                    sql.Append(operand.Sql).Append(" IS NOT NULL");
                    return;
                }

                // null 大小比较（</<=/>/>=）在 SQL 中结果恒为 UNKNOWN，显式拒绝（仅 ==/!= 有判空语义，翻译为 IS [NOT] NULL）
                throw new InvalidOperationException("谓词表达式不支持与 null 做大小比较（SQL 中结果恒为 UNKNOWN，条件永不成立），仅支持 ==/!= 与 null 比较。");
            }

            // ⑧ 空串字面量内联（零信息固定常量，参数化无收益）；转换器列除外：空串须经列转换链与存储值同域，统一参数化。
            // 空串即 NULL 方言（Oracle）的不等比较退化：'' 即 NULL，<> '' 恒 UNKNOWN（永不命中），改写为 IS NOT NULL；
            // 等值 = '' 在该方言下冗余但无害，保持内联（空串行以 NULL 存储，由正向判空的 IS NULL 分支命中）。
            // 例：string.IsNullOrEmpty(x.Name) → (Name IS NULL OR Name = '')、x.Name != "" → [Name] <> ''（该方言下 → IS NOT NULL）
            var isConverterColumn = operand.Column?.HasConverterTransform == true;
            if (!isConverterColumn && value is string emptyString && emptyString.Length == 0)
            {
                if (comparisonOperator == "<>" && sqlDialect.TreatsEmptyStringAsNull)
                    sql.Append(operand.Sql).Append(" IS NOT NULL");
                else
                    sql.Append($"{operand.Sql} {comparisonOperator} ''");

                return;
            }

            // ⑨ 参数化收尾：值经列转换链（枚举→底层存储值）绑定参数并登记；计数域操作数（Length/日期部分数值/Math）
            // 与 COUNT 无源列聚合的值原样交提供程序推断（不经转换链）。
            // WHERE 例：x.Age >= 18 → [Age] >= @Age；
            // HAVING 例：g.Count() > 5 → COUNT(*) > @Count
            var parameter = operand.CreateParameter(parameterBuilder, parameterNameAllocator, value);
            parameters.Add(parameter);

            // 生成形如 [Age] >= @Age 的 SQL 语句
            sql.Append($"{operand.Sql} {comparisonOperator} {parameter.ParameterName}");
        }

        /// <summary>
        /// 尝试把比较位置的 HasValue 布尔比较（x.Score.HasValue == true、x.Score.HasValue != false，
        /// 值侧可为常量或闭包布尔变量）改写为与 null 的比较后经 VisitPredicate 递归：
        /// HasValue == true / != false → 内层列 != null，HasValue == false / != true → 内层列 == null
        ///（可空值语义的恒等式）。
        /// <para>改写是纯表达式替换，本方法不产出 SQL：重入的 null 比较走通用比较流程，由 null 特判（⑥）
        /// 产出 IS [NOT] NULL，与用户手写的 x.Score == null 同点收口；重入形态不再触发 HasValue 识别
        ///（本方法是该形态的唯一识别点，无重复探测）。</para>
        /// </summary>
        /// <param name="node">比较二元表达式。</param>
        /// <returns>命中 HasValue 比较模式并完成改写递归时返回 true；两侧均非 HasValue 形态返回 false 交常规操作数解析。</returns>
        private bool TryRewriteHasValueComparison(BinaryExpression node)
        {
            // ① 仅等于/不等于参与改写（大小比较与 HasValue 组合无判值语义，交常规路径按嵌套形态拒绝）
            if (node.NodeType != ExpressionType.Equal && node.NodeType != ExpressionType.NotEqual)
                return false;

            // ② 探测列侧 HasValue 形态并归位列侧/值侧（x.Score.HasValue / true == x.Score.HasValue 同形）：
            // 先探左，命中即列侧在左（另一侧是值侧，无需再探测）；未命中再探右；两侧均非返回 false 交常规路径
            Expression hasValueExpression;
            Expression valueExpression;

            if (IsHasValueMember(node.Left))
            {
                hasValueExpression = node.Left;
                valueExpression = node.Right;
            }
            else if (IsHasValueMember(node.Right))
            {
                hasValueExpression = node.Right;
                valueExpression = node.Left;
            }
            else
            {
                return false;
            }

            // ③ 值侧求值（常量直接取值、闭包布尔变量编译求值）；引用谓词参数/非布尔值显式拒绝（手搭树可达）
            if (referenceDetector.Detect(valueExpression))
                throw new NotSupportedException($"HasValue 比较的值侧不支持引用谓词参数的表达式 '{valueExpression}'，请使用布尔常量或闭包布尔变量。");

            var value = valueExpression.Evaluate();
            if (value is not bool flag)
                throw new InvalidOperationException($"HasValue 比较的值必须是布尔常量或闭包布尔变量，实际为 '{value?.GetType()?.ToString() ?? "null"}'。");

            // ④ 按比较符与布尔值改写为 null 比较重入：HasValue == true / != false → != null（IS NOT NULL），
            // HasValue == false / != true → == null（IS NULL），与 Equals(null) 改写的规范形态同款；
            // 重入为普通 null 比较（下游零 HasValue 识别），列侧/常量侧不会再次命中本方法，无递归风险
            var isNotNull = node.NodeType == ExpressionType.Equal ? flag : !flag;
            VisitPredicate(BuildHasValueNullComparison(hasValueExpression, isNotNull));
            return true;
        }

        /// <summary>
        /// 获取比较运算符的 SQL 文本（交换操作数时翻转比较符：18 &lt; x.Age 等价于 x.Age &gt; 18；= 与 &lt;&gt; 两侧对称，交换不变）。
        /// </summary>
        /// <param name="nodeType">二元运算节点类型。</param>
        /// <param name="swapOperands">操作数是否交换（交换时翻转大小比较符，保证列在左侧、值在右侧）。</param>
        /// <returns>SQL 比较运算符。</returns>
        private static string GetOperator(ExpressionType nodeType, bool swapOperands = false)
        {
            switch (nodeType)
            {
                case ExpressionType.Equal:
                    return "=";
                case ExpressionType.NotEqual:
                    return "<>";
                case ExpressionType.LessThan:
                    return swapOperands ? ">" : "<";
                case ExpressionType.LessThanOrEqual:
                    return swapOperands ? ">=" : "<=";
                case ExpressionType.GreaterThan:
                    return swapOperands ? "<" : ">";
                case ExpressionType.GreaterThanOrEqual:
                    return swapOperands ? "<=" : ">=";
                default:
                    throw new NotSupportedException($"比较运算 '{nodeType}' 不受支持。");
            }
        }
        #endregion

        #region 一元表达式
        /// <summary>
        /// 谓词位置的一元骨架（各步骤注释详述）：① 判空改写 → ② HasValue 改写 → ③ NOT 包裹 →
        /// ④ Convert 透传 → ⑤ 其余显式拒绝。
        /// </summary>
        /// <param name="node">一元表达式。</param>
        /// <returns>原节点（翻译产物累积在 sql 上）。</returns>
        protected override Expression VisitUnary(UnaryExpression node)
        {
            switch (node.NodeType)
            {
                case ExpressionType.Not:
                    // ① 判空操作数改写为比较组合（De Morgan 正形免双重否定包裹）
                    if (TryRewriteEmptinessCheck(node.Operand, negated: true))
                        return node;

                    // ② HasValue 取反改写为与 null 的比较（!x.Score.HasValue → x.Score == null，可空值语义恒等式）
                    if (TryRewriteHasValue(node.Operand, isNotNull: false))
                        return node;

                    // ③ 其余操作数括号包裹（"NOT (" + 子谓词 + ")"：操作数按谓词位置递归）
                    sql.Append("NOT (");
                    VisitPredicate(node.Operand);
                    sql.Append(')');
                    return node;

                case ExpressionType.Convert:
                case ExpressionType.ConvertChecked:
                case ExpressionType.TypeAs:
                    // ④ 顶层类型转换直接透传（Convert/ConvertChecked 为值类型与显式引用转换，TypeAs 为 as 引用转换；
                    // 三者与 StripConversions 的剥离清单一致，引用转换在 SQL 语境无对应表达，剥掉后列值直接参与比较）
                    Visit(node.Operand);
                    return node;

                default:
                    // ⑤ 一元运算仅支持逻辑非，其余显式拒绝
                    throw new NotSupportedException($"谓词表达式不支持一元运算 '{node}'，仅支持逻辑非（!）。");
            }
        }
        #endregion

        #region 方法调用表达式
        /// <summary>
        /// 谓词位置的方法调用骨架，白名单分派（各步骤注释详述形态与产物）：
        /// ① Equals 改写 → ② 判空改写 → ③ Contains（IN 展开）→ ④ 字符串方法（LIKE）→ ⑤ 其余显式拒绝。
        /// </summary>
        /// <param name="node">方法调用表达式。</param>
        /// <returns>原节点（翻译产物累积在 sql 上）。</returns>
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            // ① Equals 谓词（x.Name.Equals("abc")、object.Equals(a, b)）改写为等值比较
            if (TryRewriteEqualsPredicate(node))
                return node;

            // ② 判空调用改写为比较组合（IsNullOrEmpty(col) → col == null || col == ''）
            if (TryRewriteEmptinessCheck(node, negated: false))
                return node;

            // ③ 集合 Contains（ids.Contains(x.Id) → IN 展开）
            if (TryTranslateContains(node))
                return node;

            // ④ 字符串成员方法（x.Name.Contains/StartsWith/EndsWith → LIKE）
            if (TryTranslateStringMethod(node))
                return node;

            // ⑤ 白名单之外的方法调用显式拒绝（转储完整调用含接收者与实参，比较器重载等形态可判别）
            throw new NotSupportedException($"谓词表达式不支持方法调用 '{node}'。");
        }

        /// <summary>
        /// 把 Equals 谓词改写为等值比较表达式（实例 Equals 与静态两参 Equals，含编译器装箱绑定的
        /// Object.Equals(object) 形态），经 VisitPredicate 重入共享比较流程；命名非 Equals 与
        /// StringComparison 重载（与 SQL 等值语义不同）返回 false 交骨架 ⑤ 兜底拒绝。
        /// </summary>
        /// <param name="node">方法调用表达式。</param>
        /// <returns>命中 Equals 形态并完成改写重入时返回 true。</returns>
        protected bool TryRewriteEqualsPredicate(MethodCallExpression node)
        {
            if (node.Method.Name != "Equals")
                return false;

            // 实例 Equals（x.Name.Equals("abc")、x.Status.Equals(Status.Draft) 装箱绑定）：接收者剥转换后与实参构造等值比较，
            // 改写一律经 VisitPredicate 递归（子类谓词入口的分派链完整，裸 Visit 在未重写 VisitBinary 的语境会落空）。
            // 值侧实参求值一次判 null 分流构造；列实参类型对齐后走双列比较流程
            if (!node.Method.IsStatic && node.Arguments.Count == 1)
            {
                var receiver = node.Object.StripConversions();
                var argument = node.Arguments[0];

                if (!referenceDetector.Detect(argument))
                {
                    // 值侧实参：求值一次（包装为常量后再求值零成本，比较流程 ⑤ 不会重复编译执行闭包读取）；
                    // 实参经上方分派判定不引用谓词参数，可直接编译求值
                    var value = argument.Evaluate();
                    if (value == null)
                    {
                        // null 实参（装箱 null 常量、可空闭包值）改写为 == null 的规范形态：非可空值类型经可空提升构造，
                        // 引用/可空类型直接与同型 null 常量比较，拆箱求值会对装箱 null 裸抛 NRE，规范形态走比较流程的
                        // null 特判产出 IS [NOT] NULL（非可空值类型列受数据库非空约束恒不命中，与 C# 恒 false 语义一致）
                        var comparedType = receiver.Type.IsValueType && Nullable.GetUnderlyingType(receiver.Type) == null
                            ? typeof(Nullable<>).MakeGenericType(receiver.Type)
                            : receiver.Type;
                        VisitPredicate(
                            Expression.Equal(comparedType == receiver.Type
                                ? receiver
                                : Expression.Convert(receiver, comparedType),
                            Expression.Constant(null, comparedType)));
                    }
                    else
                    {
                        // 非 null：包装为常量，类型与接收者不一致时还原编译器的转换节点（数值宽化等，求值语义为 C# 强制转换），
                        // 不兼容形态由 Convert 构造在构建期抛出
                        argument = Expression.Constant(value);
                        if (argument.Type != receiver.Type)
                            argument = Expression.Convert(argument, receiver.Type);

                        VisitPredicate(Expression.Equal(receiver, argument));
                    }

                    return true;
                }

                // 列实参（x.Name.Equals(x.Alias)）：树形态不可能为 null 值，类型对齐（转换节点由流程操作数解析剥除）后递归
                if (argument.Type != receiver.Type)
                    argument = Expression.Convert(argument, receiver.Type);

                VisitPredicate(Expression.Equal(receiver, argument));
                return true;
            }

            // 静态两参 Equals（string.Equals(x.Name, "abc")、DateTime.Equals(x.CreatedAt, cutoff)、手搭 object.Equals(...)）：
            // 任意声明类型统一按方法名与形态识别（BCL 值类型 DateTime/TimeSpan/DateTimeOffset/decimal 也有静态两参 Equals），两侧构造等值比较递归
            if (node.Method.IsStatic && node.Arguments.Count == 2)
            {
                VisitPredicate(Expression.Equal(node.Arguments[0], node.Arguments[1]));
                return true;
            }

            // 方法名为 Equals 但不匹配任何受支持形态：C# 可编译写出的仅剩 StringComparison 两重载
            //（实例 2 参/静态 3 参），大小写/文化规则比较与 SQL 等值语义不同，返回 false 交骨架 ⑤ 兜底拒绝
            return false;
        }

        #region 集合 Contains
        /// <summary>
        /// 集合 Contains 谓词识别（VisitMethodCall ③）：ids.Contains(x.Id) 与 Enumerable.Contains(ids, x.Id) 两形态 →
        /// IN 展开（<see cref="TranslateIn"/>），元素列经 <see cref="TryResolveColumn"/> 语境解析，
        /// WHERE 实体列与 HAVING 分组键列统一。
        /// </summary>
        /// <param name="node">方法调用表达式。</param>
        /// <returns>命中集合 Contains 并完成翻译时返回 true；其余形态返回 false：string 实例 Contains
        /// （子串语义）交字符串方法识别，其余（比较器重载、自定义静态 Contains、非集合接收者）交骨架 ⑤ 兜底拒绝。</returns>
        protected bool TryTranslateContains(MethodCallExpression node)
        {
            // Contains 方法名统一判定（string 实例 Contains 是子串语义，同样先过本判定再按形态分派）
            if (node.Method.Name != "Contains")
                return false;

            // Enumerable.Contains 扩展调用（按声明类型精确匹配，自定义静态 Contains 不误入）：
            // ids.Contains(x.Id) 编译为 Enumerable.Contains(ids, x.Id)
            if (node.Method.IsStatic
                && node.Method.DeclaringType == typeof(Enumerable)
                && node.Arguments.Count == 2)
            {
                var elementColumn = TryResolveColumn(node.Arguments[1]);
                if (elementColumn == null)
                    throw new NotSupportedException($"Enumerable.Contains 的元素不支持 '{node.Arguments[1]}'，仅支持直连列。");

                TranslateIn(elementColumn, node.Arguments[0]);
                return true;
            }

            // 集合 Contains（实例方法形式）：list.Contains(x.Id) → IN 展开。
            // 接收者必须是可枚举集合且不是 string：string 的实例 Contains 是子串包含语义，归 TryTranslateStringMethod 处理
            if (!node.Method.IsStatic
                && node.Arguments.Count == 1
                && node.Object.Type != typeof(string)
                && typeof(IEnumerable).IsAssignableFrom(node.Object.Type))
            {
                var elementColumn = TryResolveColumn(node.Arguments[0]);
                if (elementColumn == null)
                    throw new NotSupportedException($"集合 Contains 的元素不支持 '{node.Arguments[0]}'，仅支持直连列。");

                TranslateIn(elementColumn, node.Object);
                return true;
            }

            // 方法名为 Contains 但不匹配集合包含形态：string 实例 Contains（子串语义）交 ④ LIKE 三件套，
            // 其余（比较器重载、自定义静态 Contains、非集合接收者）交骨架 ⑤ 兜底拒绝
            return false;
        }

        /// <summary>
        /// 翻译集合 Contains 为 IN 子句，集合元素逐个参数化（空集合无法生成合法 IN 子句，显式失败）。
        /// <para>null 元素不参与 IN 展开（SQL 中 IN 与 NULL 比较恒为 UNKNOWN），单独翻译为判空析取：
        /// <c>(col IN (@p0, @p1) OR col IS NULL)</c>，与 C# Contains 对 null 列返回 true 的语义一致；
        /// 集合仅有 null 元素时无 IN 可展开，直接翻译为 col IS NULL。析取整体加括号，保证与外层 &amp;&amp;/|| 组合及 NOT 包裹的优先级正确。</para>
        /// </summary>
        /// <param name="column">被包含判断的列。</param>
        /// <param name="collectionExpression">集合表达式（闭包变量）。</param>
        protected void TranslateIn(ColumnMetadata column, Expression collectionExpression)
        {
            if (referenceDetector.Detect(collectionExpression))
                throw new NotSupportedException($"IN 的集合表达式不支持引用谓词参数的 '{collectionExpression}'，请使用常量或闭包集合。");

            var collectionValue = collectionExpression.Evaluate();
            if (collectionValue == null)
                throw new InvalidOperationException($"Contains 的调用目标集合为 null：'{collectionExpression}'，请检查闭包变量是否已初始化。");

            if (collectionValue is not IEnumerable collection)
                throw new InvalidOperationException($"Contains 的调用目标必须是集合，实际为 '{collectionExpression}'（求值结果类型 '{collectionValue.GetType()}'）。");

            // 与批量删除的 IN 展开一致，参数名按"列名_序号"展开；null 元素不参数化（IN 与 NULL 比较恒为 UNKNOWN），单独走判空析取
            var parameterReferences = new List<string>();
            var hasNullElement = false;
            var index = 0;

            foreach (var element in collection)
            {
                if (element == null)
                {
                    hasNullElement = true;
                    continue;
                }

                var parameter = column.CreateParameterForProperty(
                    parameterBuilder,
                    parameterNameAllocator.Allocate(column.ColumnName, index),
                    element);
                parameters.Add(parameter);
                parameterReferences.Add(parameter.ParameterName);
                index++;
            }

            if (parameterReferences.Count == 0)
            {
                // 集合仅有 null 元素：无 IN 可展开，直接判空（仅 null 列命中，与 C# Contains 语义一致）
                if (hasNullElement)
                {
                    sql.Append(sqlDialect.QuoteIdentifier(column.ColumnName)).Append(" IS NULL");
                    return;
                }

                throw new InvalidOperationException("Contains 的集合为空，无法生成 IN 子句，请先检查集合是否有元素（或改用其他条件）。");
            }

            var quotedColumn = sqlDialect.QuoteIdentifier(column.ColumnName);
            var inClause = $"{quotedColumn} IN ({string.Join(", ", parameterReferences)})";

            // 含 null 元素时整段析取（IN OR IS NULL）加括号，保证与外层 &&/|| 组合及 NOT 包裹的优先级正确
            if (hasNullElement)
                sql.Append($"({inClause} OR {quotedColumn} IS NULL)");
            else
                sql.Append(inClause);
        }
        #endregion

        #region 字符串 Contains/StartsWith/EndsWith
        /// <summary>
        /// 字符串成员方法谓词识别（VisitMethodCall ④）：x.Name.Contains/StartsWith/EndsWith("...") →
        /// LIKE 三件套，接收者经 <see cref="TryResolveColumn"/> 语境解析，
        /// WHERE 实体列与 HAVING 分组键列统一；按声明类型精确匹配 string，自定义同名方法不误入为 LIKE。
        /// 转换器列按存储域语义翻译（匹配值先经转换链，通配符在转换产物上追加）。
        /// </summary>
        /// <param name="node">方法调用表达式。</param>
        /// <returns>命中字符串匹配方法并完成翻译时返回 true；其余形态返回 false（交后续骨架）。</returns>
        protected bool TryTranslateStringMethod(MethodCallExpression node)
        {
            // string 的实例单参调用才可能是匹配三件套（静态调用与其余实例方法返回 false 交后续骨架）
            if (node.Method.IsStatic
                || node.Arguments.Count != 1
                || node.Method.DeclaringType != typeof(string))
                return false;

            LikePattern pattern;
            switch (node.Method.Name)
            {
                case "Contains":
                    pattern = LikePattern.Contains;
                    break;

                case "StartsWith":
                    pattern = LikePattern.StartsWith;
                    break;

                case "EndsWith":
                    pattern = LikePattern.EndsWith;
                    break;

                default:
                    return false;
            }

            var receiverColumn = TryResolveColumn(node.Object);
            if (receiverColumn == null)
                throw new NotSupportedException($"字符串方法 '{node.Method.Name}' 的接收者不支持 '{node.Object}'，仅支持字符串列。");

            TranslateLike(receiverColumn, node.Arguments[0], pattern);
            return true;
        }

        /// <summary>
        /// LIKE 匹配方式。
        /// </summary>
        protected enum LikePattern
        {
            /// <summary>包含：前后各追加一个 %。</summary>
            Contains,

            /// <summary>前缀匹配：末尾追加一个 %。</summary>
            StartsWith,

            /// <summary>后缀匹配：开头追加一个 %。</summary>
            EndsWith
        }

        /// <summary>
        /// 翻译字符串匹配方法为 LIKE 子句：模式参数化并追加 ESCAPE 子句，通配符（%、_，字符类方言附加 [）与转义符本身被转义，防止用户输入改变匹配范围。
        /// <para>转换器列的转换时序：匹配值先经列转换链（<see cref="ColumnMetadata.ConvertToDb"/>）变换为存储域文本，
        /// 转义与通配符追加在转换产物上执行（转换器引入的通配符字符同样被字面量化），完整模式以数据库域值直绑参数（不再二次转换，
        /// DbType 按绑定值与列声明类型判定，产物形态偏离列类型时交提供程序推断）。</para>
        /// </summary>
        /// <param name="column">字符串列。</param>
        /// <param name="argumentExpression">匹配值表达式（常量或闭包变量）。</param>
        /// <param name="pattern">匹配方式。</param>
        protected void TranslateLike(ColumnMetadata column, Expression argumentExpression, LikePattern pattern)
        {
            if (referenceDetector.Detect(argumentExpression))
                throw new NotSupportedException($"LIKE 的匹配值不支持引用谓词参数的 '{argumentExpression}'，请使用常量或闭包字符串。");

            var value = argumentExpression.Evaluate();
            if (value == null || value == DBNull.Value)
                throw new InvalidOperationException($"属性 '{column.PropertyName}' 的 LIKE 匹配值不能为 null。");

            // char 值（net8 的 Contains('A') 重载）转为单字符字符串，与其余字符串白名单方法行为一致
            var text = value as string ?? (value is char c ? c.ToString() : null);
            if (text == null)
                throw new InvalidOperationException($"属性 '{column.PropertyName}' 的 LIKE 匹配值必须是字符串，实际为 '{value.GetType()}'。");

            // 转换器列先转换到存储域（与等值比较的值侧处理一致），后续转义与通配符追加作用于转换产物；
            // 产物非 string（存储域并非文本）时 LIKE 无文本语义，显式失败
            if (column.HasConverterTransform)
            {
                var converted = column.ConvertToDb(text);
                if (converted is not string convertedText)
                    throw new InvalidOperationException($"属性 '{column.PropertyName}' 的转换器输出必须是字符串才能做 LIKE 匹配，实际为 '{converted?.GetType()?.ToString() ?? "null"}'。");

                text = convertedText;
            }

            // 转义符 '!'：反斜杠在 MySQL 默认模式下会转义闭引号，'!' 各方言无既有身份。规则：转义符自身最先转义，
            // 再按方言声明的通配符字符集逐一转义（各方言只声明真实通配符，如 Oracle 转义符后仅允许通配符或自身）
            var escaped = text.Replace("!", "!!");
            foreach (var wildcard in sqlDialect.LikeWildcardCharacters)
            {
                escaped = escaped.Replace(wildcard.ToString(), $"!{wildcard}");
            }

            switch (pattern)
            {
                case LikePattern.StartsWith:
                    escaped = escaped + "%";
                    break;

                case LikePattern.EndsWith:
                    escaped = "%" + escaped;
                    break;

                default:
                    escaped = "%" + escaped + "%";
                    break;
            }

            // 完整模式已是存储域文本（转换器列经上方转换、转义与通配符已追加），直绑不再经列转换链二次转换；
            // DbType 按绑定值与列声明类型判定（转换产物形态偏离列类型时交提供程序按值推断）
            var parameter = column.CreateParameterForDbValue(parameterBuilder, parameterNameAllocator, escaped);
            parameters.Add(parameter);

            sql.Append(sqlDialect.QuoteIdentifier(column.ColumnName))
                .Append(" LIKE ")
                .Append(parameter.ParameterName)
                // 显式声明转义符，与上面的 ! 转义配套：SQL Server 无默认转义符（不声明则转义不生效），
                // PG/SQLite 默认反斜杠与本方案不符；! 在各方言字符串字面量中无既有身份，全方言语义一致
                .Append(" ESCAPE '!'");
        }
        #endregion
        #endregion

        #region 成员访问表达式
        /// <summary>
        /// 谓词位置的成员访问统一落点：① HasValue 裸谓词改写为 null 比较（x.Score.HasValue → x.Score != null，
        /// 重入通用流程产出 IS NOT NULL）→ ② 布尔列裸谓词（x.IsActive / g.Key.IsActive → [Col] = @p）→
        /// ③ 其余形态拒绝（解析不出语境列的成员访问）。
        /// <para>值位置的列引用不经过本方法（比较操作数经 TryResolveComparisonOperand 解析、值侧经求值），本方法触达形态均为谓词位置。</para>
        /// </summary>
        /// <param name="node">成员表达式。</param>
        /// <returns>原节点（翻译产物累积在 sql 上）。</returns>
        protected override Expression VisitMember(MemberExpression node)
        {
            // ① 可空列 HasValue 裸谓词改写为与 null 的比较（x.Score.HasValue → x.Score != null，可空值语义恒等式）：
            // 两级成员链须先于语境列解析（嵌套成员守卫）识别，改写重入后由 null 特判产出 IS NOT NULL（本方法零 SQL 产出）
            if (TryRewriteHasValue(node, isNotNull: true))
                return node;

            // ② 布尔列裸谓词：x.IsActive / g.Key.IsActive → [Col] = @p（部分方言的布尔列如 bit 不能直接
            // 作谓词，统一参数化比较对所有方言合法）。解析裸列（含可空列 .Value 解包，闭包变量等非列形态
            // 交后续骨架）；非布尔列拒绝（带 implicit operator bool 的自定义结构体列经 Convert 透传到达）
            var column = TryResolveColumn(node);
            if (column != null)
            {
                if (column.PropertyType != typeof(bool) && column.UnderlyingType != typeof(bool))
                    throw new NotSupportedException($"属性 '{column.PropertyName}' 不是布尔类型，不能直接作谓词，请使用比较运算。");

                // 参数化 true 值（经列转换链，bit 列存 1）后拼接比较；无需括号包裹（= 的优先级高于
                // NOT/AND/OR，任何谓词位置都安全）。WHERE 例：x.IsActive → IsActive = @IsActive；
                // HAVING 例：g.Key.IsActive → IsActive = @IsActive
                var parameter = column.CreateParameterForProperty(parameterBuilder, parameterNameAllocator, true);
                parameters.Add(parameter);

                sql.Append(sqlDialect.QuoteIdentifier(column.ColumnName))
                    .Append(" = ")
                    .Append(parameter.ParameterName);

                return node;
            }

            // ③ 其余形态拒绝：解析不出语境列的成员访问（嵌套成员路径、导航属性等在 TryResolveColumn 内已先行拒绝，此处触达的仅剩与实体列无关的成员形态）
            throw new NotSupportedException($"谓词表达式不支持成员表达式 '{node}'，仅支持列形态。");
        }
        #endregion

        #region HasValue 成员
        /// <summary>
        /// HasValue 改写重入一体（VisitMember ① 裸谓词 / VisitUnary Not ② 取反形态共用）：
        /// 识别（<see cref="IsHasValueMember"/>）→ 构造改写表达式（<see cref="BuildHasValueNullComparison"/>）→ VisitPredicate 重入。
        /// </summary>
        /// <param name="node">谓词位置表达式（原始表达式，允许带转换包裹）。</param>
        /// <param name="isNotNull">true 构造 != null（HasValue 真值语义），false 构造 == null（取反语义）。</param>
        /// <returns>命中 HasValue 形态并完成改写重入时返回 true；其余形态返回 false（交后续骨架）。</returns>
        private bool TryRewriteHasValue(Expression node, bool isNotNull)
        {
            if (!IsHasValueMember(node))
                return false;

            VisitPredicate(BuildHasValueNullComparison(node, isNotNull));
            return true;
        }

        /// <summary>
        /// 识别 HasValue 成员访问形态（剥转换后为 Nullable&lt;&gt; 的 HasValue 属性访问）：比较流程入口改写、
        /// VisitMember ① 与 VisitUnary ② 的共用判定。仅做形态识别，内层是否为语境列由重入后的通用比较流程校验。
        /// </summary>
        /// <param name="node">待识别表达式。</param>
        /// <returns>HasValue 成员访问形态时返回 true。</returns>
        private static bool IsHasValueMember(Expression node)
        {
            var member = node.StripConversions() as MemberExpression;
            return member != null
                && member.Member.Name == "HasValue"
                && Nullable.GetUnderlyingType(member.Member.DeclaringType) != null;
        }

        /// <summary>
        /// 将 HasValue 成员访问改写为与 null 的比较表达式（x.Score.HasValue → x.Score != null / == null，
        /// 可空值语义恒等式）：内层表达式与类型化 null 常量构造 Equal/NotEqual，改写产物为普通 null 比较，
        /// 经 VisitPredicate 重入通用比较流程，由 null 特判产出 IS [NOT] NULL（判空产出单点收口，
        /// 三个 HasValue 识别入口（比较流程入口/VisitMember ①/VisitUnary ②）均零 SQL 拼接）。
        /// </summary>
        /// <param name="hasValueExpression">HasValue 成员访问表达式（识别方已确认形态命中，允许带转换包裹）。</param>
        /// <param name="isNotNull">true 构造 != null（HasValue 真值语义），false 构造 == null（取反语义）。</param>
        /// <returns>null 比较表达式。</returns>
        private static Expression BuildHasValueNullComparison(Expression hasValueExpression, bool isNotNull)
        {
            var inner = ((MemberExpression)hasValueExpression.StripConversions()).Expression;
            var nullConstant = Expression.Constant(null, inner.Type);
            return isNotNull
                ? Expression.NotEqual(inner, nullConstant)
                : Expression.Equal(inner, nullConstant);
        }
        #endregion

        #region IsNullOrEmpty/IsNullOrWhiteSpace
        /// <summary>
        /// 判空调用改写重入一体（VisitMethodCall ② 裸形态 / VisitUnary Not ① 取反形态共用）：
        /// 识别（<see cref="IsEmptinessCheck"/>）→ 构造改写表达式（<see cref="BuildEmptinessComparisons"/>）→ VisitPredicate 重入。
        /// </summary>
        /// <param name="node">谓词位置表达式（原始操作数，允许带转换包裹）。</param>
        /// <param name="negated">true 为取反语境（De Morgan 合取展开），false 为裸形态。</param>
        /// <returns>命中判空调用并完成改写重入时返回 true；其余形态返回 false（交后续骨架）。</returns>
        private bool TryRewriteEmptinessCheck(Expression node, bool negated)
        {
            if (!IsEmptinessCheck(node, out var emptinessCall))
                return false;

            VisitPredicate(BuildEmptinessComparisons(emptinessCall, negated));
            return true;
        }

        /// <summary>
        /// 识别判空调用形态（剥转换后为 string.IsNullOrEmpty/IsNullOrWhiteSpace 单参静态调用）：
        /// VisitMethodCall ② 裸形态与 VisitUnary Not ① 取反形态的共用判定（与 IsHasValueMember 识别方式一致）。
        /// </summary>
        /// <param name="node">待识别表达式。</param>
        /// <param name="call">识别命中的判空调用（已剥转换）。</param>
        /// <returns>判空调用形态时返回 true。</returns>
        private static bool IsEmptinessCheck(Expression node, out MethodCallExpression call)
        {
            call = node.StripConversions() as MethodCallExpression;
            return call != null
                && call.Method.IsStatic
                && call.Method.DeclaringType == typeof(string)
                && call.Arguments.Count == 1
                && (call.Method.Name == "IsNullOrEmpty" || call.Method.Name == "IsNullOrWhiteSpace");
        }

        /// <summary>
        /// 构造判空调用的改写表达式（形态识别经 <see cref="IsEmptinessCheck"/>）：裸形态 OR 恒等式组合、取反形态 De Morgan AND 组合。
        /// </summary>
        /// <param name="call">判空调用（已剥转换）。</param>
        /// <param name="negated">true 为取反语境（De Morgan 合取展开），false 为裸形态。</param>
        /// <returns>改写后的比较组合表达式。</returns>
        private Expression BuildEmptinessComparisons(MethodCallExpression call, bool negated)
        {
            // ① 解析参数为语境列（WHERE 直连实体列 / HAVING 分组键列统一；闭包变量、方法调用结果等非列形态语境拒绝），
            // 且须为字符串列（null/空串比较的树构造前提，编译器保证常规代码，手搭树显式拒绝）
            var argument = call.Arguments[0].StripConversions();
            var column = TryResolveColumn(argument);

            if (column == null)
                throw new NotSupportedException($"string.{call.Method.Name} 的参数不支持 '{call.Arguments[0]}'，仅支持字符串列。");

            if (argument.Type != typeof(string))
                throw new NotSupportedException($"string.{call.Method.Name} 的参数不支持 '{argument}'，仅支持字符串列。");

            var isWhiteSpace = call.Method.Name == "IsNullOrWhiteSpace";

            // 空串即 NULL 方言（Oracle）的非转换器列：空串/空白判定整体退化为 null 比较
            //（'' 即 NULL，判定基准落在 null 比较语义；转换器列存储域经转换链同域比较，不退化）
            var degradeToNull = !column.HasConverterTransform && sqlDialect.TreatsEmptyStringAsNull;

            // 取反 IsNullOrEmpty 整体退化为仅 null 比较：第二合取 col <> '' 经比较流程的空串内联分支同样
            // 退化为 IS NOT NULL，语义已由比较流程兜住，此处裁剪该合取（「非 NULL 且非空串」等价于「非 NULL」），
            // 避免产出加倍谓词（IS NOT NULL AND IS NOT NULL）
            if (negated && !isWhiteSpace && degradeToNull)
                return Expression.NotEqual(argument, Expression.Constant(null, typeof(string)));

            // ② 判定基准 emptinessValue：空白判定（IsNullOrWhiteSpace）退化时基准为 null 常量
            //（TRIM(' ') 统一为 NULL，正向形态的空白行只能由 IS NULL 命中，比较流程的空串内联分支仅覆盖
            // <> 方向）；其余为 "" 常量（非转换器列内联 '' 字面量；转换器列经列转换链参数化与存储值同域：
            // ""→"enc:" 时参数 'enc:' 恰命中属性空串行，""→null 时该分支恒 UNKNOWN 冗余无害，空串行由
            // IS NULL 命中，如 IsNullOrEmpty → col == null || col == ''）
            var emptinessValue = isWhiteSpace && degradeToNull
                ? Expression.Constant(null, typeof(string))
                : Expression.Constant("");

            // ③ 判定表达式 tested（比较的列侧）：IsNullOrEmpty 原样为列（col），
            //   IsNullOrWhiteSpace 合成 string.Trim 调用（col.Trim()；转换器列同为存储域 TRIM，空串参数经转换链同域）
            var tested = isWhiteSpace ? Expression.Call(argument, StringTrimMethod) : argument;

            // ④ 按语境展开（四种形态的改写产物）：
            //   IsNullOrEmpty(col)        → col == null || col == ''          （恒等式正向）
            //   !IsNullOrEmpty(col)       → col != null && col != ''          （De Morgan 正形，免 NOT 包裹）
            //   IsNullOrWhiteSpace(col)   → col == null || col.Trim() == ''   （近似恒等式：空白类差异用户责任）
            //   !IsNullOrWhiteSpace(col)  → col != null && col.Trim() != ''
            var nullComparison = negated
                ? Expression.NotEqual(argument, Expression.Constant(null, typeof(string)))
                : Expression.Equal(argument, Expression.Constant(null, typeof(string)));
            var emptinessComparison = negated
                ? Expression.NotEqual(tested, emptinessValue)
                : Expression.Equal(tested, emptinessValue);
            return negated
                ? Expression.AndAlso(nullComparison, emptinessComparison)
                : Expression.OrElse(nullComparison, emptinessComparison);
        }
        #endregion

        #region 比较操作数解析模板
        /// <summary>
        /// 解析单侧比较操作数为语境操作数（比较流程对两侧各调一次，<see cref="TryGetCoalesce"/> 的列槽落点）。
        /// <para>形态分派按节点类型互斥（成员访问/方法调用/空合并），分支序即常用度序：直连列比较最高频居首、函数包裹次之、空合并殿后；
        /// 真实序约束在成员分支内部：日期部分/字符串长度/HasValue 为二级成员链，须先于直连列兜底识别。</para>
        /// <para>引用谓词参数的受支持形态返回操作数，与参数无关的表达式（常量/闭包）返回 null 交由求值路径。</para>
        /// <para>语境差异经语境兜底钩子 <see cref="TryResolveContextOperand"/> 注入（成员/调用两分支的
        /// 最终落点：WHERE 按形态不支持拒绝 / HAVING 聚合白名单匹配与分组键引用守卫）；直连列兜底经
        /// <see cref="TryResolveColumn"/> 语境解析（WHERE 实体列 / HAVING 分组键引用）。</para>
        /// </summary>
        /// <param name="node">比较的一侧表达式。</param>
        /// <returns>语境操作数；与实体列/分组无关时返回 null。</returns>
        protected virtual PredicateOperand TryResolveComparisonOperand(Expression node)
        {
            var expression = node.StripConversions();

            // 成员访问（直连列比较为最高频形态）：日期部分提取与字符串长度同为二级成员链，须在直连列兜底之前识别
            //（日期部分本身就是两级成员链，Length 亦为属性访问而非方法调用）
            if (expression is MemberExpression member)
            {
                if (TryGetDatePart(member, out var dateOperand))
                    return dateOperand;

                if (TryGetStringLength(member, out var lengthOperand))
                    return lengthOperand;

                // 直连列兜底（已剥离转换节点），命中即按列约定构造操作数
                var column = TryResolveColumn(member);
                if (column != null)
                    return PredicateOperand.ForColumn(column, sqlDialect.QuoteIdentifier(column.ColumnName));

                // 兜底解析不出的形态交语境兜底钩子（HAVING 复合键与非键引用拒绝，闭包成员返回 null 交值侧求值）
                return TryResolveContextOperand(member);
            }

            // 方法调用：字符串变换与 Math 函数的列侧包裹（互斥形态，按常用度排序；仅白名单形态才解析调用目标列），
            // 其余方法调用经语境方法钩子分流（闭包方法调用交值侧求值）
            if (expression is MethodCallExpression call)
            {
                if (TryGetStringTransform(call, out var transformOperand))
                    return transformOperand;

                if (TryGetMathCall(call, out var mathOperand))
                    return mathOperand;

                return TryResolveContextOperand(call);
            }

            // 空合并（(x.Score ?? 0) > 5）：左右两侧经列槽解析（与函数包裹族相同，不开放嵌套组合）；
            // 左侧非列形态的分流（引用谓词参数的拒绝 / 纯常量与闭包交值侧求值）内聚在 TryGetCoalesce
            if (expression is BinaryExpression coalesce && coalesce.NodeType == ExpressionType.Coalesce)
                return TryGetCoalesce(coalesce, out var coalesceOperand) ? coalesceOperand : null;

            return null;
        }

        #region COALESCE
        /// <summary>
        /// 尝试将空合并表达式（(x.Score ?? 0) > 5）解析为比较操作数，产物为 COALESCE 包裹（SQL92 标准，全方言同拼写同语义）。
        /// <para>与函数包裹族（Math/字符串变换/日期部分/字符串长度）相同：左右两侧均为列槽，经 <see cref="TryResolveColumn"/>
        /// 语境解析（剥转换与 .Value 后直连列）；右侧为列时列对列直拼，否则求值参数化（值经列转换链与存储值同域，
        /// 与比较流程 ⑦ 一致）；右侧为 null 的空合并（COALESCE(col, NULL) ≡ col）直接折叠为左操作数。</para>
        /// <para>左侧不是列形态时在本方法内分流：引用谓词参数的形态（嵌套路径/导航属性/复合键等）显式拒绝，
        /// 纯常量与闭包返回 false 交调用方降级为值侧求值。</para>
        /// <para>嵌套空合并链（a ?? b ?? 0）与函数包裹/聚合左侧不在槽位面，经引用检测显式拒绝，列变换函数族一律一层，不开放嵌套组合。</para>
        /// </summary>
        /// <param name="coalesce">空合并节点（调用方已按节点形态定型并剥离转换）。</param>
        /// <param name="operand">解析产物。</param>
        /// <returns>完成产物构造时返回 true；左侧为与谓词参数无关的常量/闭包形态时返回 false（调用方交值侧求值）。</returns>
        /// <exception cref="NotSupportedException">右侧引用谓词参数但不是列形态（含嵌套空合并链的右侧）；左侧引用谓词参数但不是列形态。</exception>
        protected bool TryGetCoalesce(BinaryExpression coalesce, out PredicateOperand operand)
        {
            var leftColumn = TryResolveColumn(coalesce.Left);
            if (leftColumn == null)
            {
                // 左侧非列形态按引用检测分流：引用谓词参数的显式拒绝（语境化消息，先于通用的值侧引用守卫），
                // 纯常量与闭包整体交值侧求值（返回 false，调用方降级）
                if (referenceDetector.Detect(coalesce.Left))
                    throw new NotSupportedException($"空合并 '{coalesce.Left}' 的左侧不支持，仅支持列。");

                operand = null;
                return false;
            }

            var leftOperand = PredicateOperand.ForColumn(leftColumn, sqlDialect.QuoteIdentifier(leftColumn.ColumnName));

            var rightColumn = TryResolveColumn(coalesce.Right);
            if (rightColumn != null)
            {
                operand = PredicateOperand.ForColumn(leftColumn, $"COALESCE({leftOperand.Sql}, {sqlDialect.QuoteIdentifier(rightColumn.ColumnName)})");
                return true;
            }

            if (referenceDetector.Detect(coalesce.Right))
                throw new NotSupportedException($"空合并 '{coalesce.Right}' 的右侧不支持，仅支持常量或闭包值。");

            var value = coalesce.Right.Evaluate();
            if (value == null || value == DBNull.Value)
            {
                // 右侧为 null 的空合并无意义（COALESCE(col, NULL) ≡ col），直接折叠为左操作数
                operand = leftOperand;
                return true;
            }

            var fallbackParameter = leftOperand.CreateParameter(parameterBuilder, parameterNameAllocator, value);
            parameters.Add(fallbackParameter);

            operand = PredicateOperand.ForColumn(leftColumn, $"COALESCE({leftOperand.Sql}, {fallbackParameter.ParameterName})");
            return true;
        }
        #endregion

        #region 字符串变换和长度比较
        /// <summary>
        /// 尝试把方法调用解析为字符串列的变换包裹（string 的无参实例方法 ToLower/ToUpper/Trim/TrimStart/TrimEnd）。
        /// <para>调用目标经 <see cref="TryResolveColumn"/> 语境解析（WHERE 直连实体列 / HAVING 分组键列），
        /// 非字符串列显式拒绝；列侧发射方言无关的 SQL 函数（LOWER/UPPER/LTRIM/RTRIM），值侧经列转换链参数化
        /// 与存储值同域比较（函数作用于存储文本，结构保持性由转换器实现方保证）；
        /// 与列无关的调用返回 false。</para>
        /// </summary>
        /// <param name="node">待解析的方法调用表达式。</param>
        /// <param name="operand">解析产物（SQL 函数包裹的列 SQL）。</param>
        /// <returns>命中字符串变换模式时返回 true。</returns>
        protected bool TryGetStringTransform(MethodCallExpression node, out PredicateOperand operand)
        {
            operand = null;

            // 仅 string 的无参实例方法，其余形态交由通用拒绝路径
            if (node.Method.IsStatic
                || node.Method.DeclaringType != typeof(string)
                || node.Arguments.Count != 0)
                return false;

            var column = TryResolveColumn(node.Object);
            if (column == null)
                return false;

            if (column.PropertyType != typeof(string))
                throw new NotSupportedException($"属性 '{column.PropertyName}' 不是字符串类型，不支持字符串变换比较。");

            var quotedColumn = sqlDialect.QuoteIdentifier(column.ColumnName);

            // 方法名白名单即列侧发射形态（方言无关的 SQL 函数），白名单外交由通用拒绝路径；
            // Trim 发射 LTRIM(RTRIM(col)) 而非标准 TRIM(col)：后者需 SQL Server 2017+，嵌套形式全方言兼容
            //（已知边缘差异：SQL 的 LTRIM/RTRIM 仅去除空格，C# Trim 族去除全部空白字符）
            string transformSql;
            switch (node.Method.Name)
            {
                case "ToLower":
                    transformSql = $"LOWER({quotedColumn})";
                    break;
                case "ToUpper":
                    transformSql = $"UPPER({quotedColumn})";
                    break;
                case "TrimStart":
                    transformSql = $"LTRIM({quotedColumn})";
                    break;
                case "TrimEnd":
                    transformSql = $"RTRIM({quotedColumn})";
                    break;
                case "Trim":
                    transformSql = $"LTRIM(RTRIM({quotedColumn}))";
                    break;
                default:
                    return false;
            }

            operand = PredicateOperand.ForColumn(column, transformSql);
            return true;
        }

        /// <summary>
        /// 尝试将字符串列的 Length 访问（x.Name.Length）解析为比较操作数，产物为方言长度函数包裹的列
        ///（默认 LENGTH，SQL Server 为 LEN，LEN 去除尾随空格的边缘差异见方言说明）。
        /// <para>Length 是属性访问而非方法调用，与日期部分提取同为二级成员链形态，须在直连列解析之前识别；
        /// 内层与实体列无关（如闭包字符串的 Length）返回 false 交由值侧求值，内层列非字符串类型时显式拒绝。
        /// 计数域操作数：长度比较值原样绑定不经列转换链。</para>
        /// </summary>
        /// <param name="member">成员访问节点（调用方已剥离转换）。</param>
        /// <param name="operand">解析产物。</param>
        /// <returns>命中 Length 形态并完成产物构造时返回 true；非 Length 访问或内层与列无关时返回 false。</returns>
        protected bool TryGetStringLength(MemberExpression member, out PredicateOperand operand)
        {
            operand = null;

            if (member.Member.DeclaringType != typeof(string) || member.Member.Name != "Length")
                return false;

            var column = TryResolveColumn(member.Expression);
            if (column == null)
                return false;

            if (column.PropertyType != typeof(string))
                throw new NotSupportedException($"属性 '{column.PropertyName}' 不是字符串类型，不支持 Length 比较。");

            var quotedColumn = sqlDialect.QuoteIdentifier(column.ColumnName);
            var lengthSql = sqlDialect.GetStringLengthFunction(quotedColumn);

            // 计数域操作数：长度是属性域派生的计数而非属性域值，比较值原样绑定不经列转换链
            //（转换器面向属性域值，计数经转换链会被错误变换，如加密转换器收到 int 会抛类型异常）
            operand = PredicateOperand.ForRawColumn(column, lengthSql);
            return true;
        }
        #endregion

        /// <summary>
        /// 比较操作数的语境兜底钩子（模板成员/调用分支经各自识别器后的最终落点）：
        /// 基类默认按"引用谓词参数的兜底形态不支持"拒绝（消息按节点类型区分，与谓词位置各骨架同款立场）；
        /// 与谓词参数无关的形态（闭包成员/方法）返回 null 交由求值路径。HAVING 语境改写为聚合白名单匹配与分组键引用守卫。
        /// </summary>
        /// <param name="node">成员访问或方法调用表达式（调用方已剥离转换）。</param>
        /// <returns>语境操作数；与语境无关时返回 null。</returns>
        protected virtual PredicateOperand TryResolveContextOperand(Expression node)
        {
            // 引用谓词参数但兜底解析不出的形态按通用立场拒绝；闭包形态与语境无关，交由求值路径
            if (referenceDetector.Detect(node))
                throw new NotSupportedException($"谓词表达式不支持表达式 '{node}'。");

            return null;
        }

        #region 日期部分提取
        /// <summary>
        /// 尝试把成员访问解析为日期列的日期部分提取（x.CreatedAt.Year / g.Key.CreatedAt.Year / .Month / .Day / .Date / .Hour / .Minute / .Second），
        /// 产物为方言日期函数包裹的列操作数（与 <see cref="TryGetMathCall"/> 同形）。
        /// <para>外层成员名必须是 Year/Month/Day/Date/Hour/Minute/Second 之一；内层表达式（x.CreatedAt / x.CreatedAt.Value）经
        /// <see cref="TryResolveColumn"/> 语境解析（WHERE 实体列 / HAVING 分组键列，转换剥离与可空 .Value 解包由实现方单点处理），
        /// 非日期类型显式拒绝；与列无关的成员链返回 false，交由常规路径处理。</para>
        /// <para>数值部分（Year/Month/Day/Hour/Minute/Second）为计数域操作数：比较值原样绑定不经列转换链；
        /// Date 为属性域值（截断零时刻的日期），与等值比较一样经列转换链。</para>
        /// </summary>
        /// <param name="node">待解析的成员访问表达式。</param>
        /// <param name="operand">解析产物（方言日期函数包裹的列 SQL）。</param>
        /// <returns>命中日期部分提取模式时返回 true。</returns>
        protected bool TryGetDatePart(MemberExpression node, out PredicateOperand operand)
        {
            operand = null;

            // 静态成员（如 Settings.Month，Expression == null）不是实体实例的日期部分，交回常规路径按值侧求值
            if (node.Expression == null)
                return false;

            DatePart part;
            switch (node.Member.Name)
            {
                case "Year":
                    part = DatePart.Year;
                    break;
                case "Month":
                    part = DatePart.Month;
                    break;
                case "Day":
                    part = DatePart.Day;
                    break;
                case "Date":
                    part = DatePart.Date;
                    break;
                case "Hour":
                    part = DatePart.Hour;
                    break;
                case "Minute":
                    part = DatePart.Minute;
                    break;
                case "Second":
                    part = DatePart.Second;
                    break;
                default:
                    return false;
            }

            // 内层表达式（x.CreatedAt / x.CreatedAt.Value）交由语境列解析，转换剥离与可空 .Value 解包由实现方单点处理
            var column = TryResolveColumn(node.Expression);
            if (column == null)
                return false;

            var dateType = column.UnderlyingType ?? column.PropertyType;
            if (dateType != typeof(DateTime) && dateType != typeof(DateTimeOffset))
                throw new NotSupportedException($"属性 '{column.PropertyName}' 不是日期类型，不支持日期部分提取。");

            var quotedColumn = sqlDialect.QuoteIdentifier(column.ColumnName);
            var datePartSql = sqlDialect.GetDatePartFunction(quotedColumn, part);

            // 数值部分为计数域操作数：年份等计数是属性域派生的数值而非属性域值，比较值原样绑定不经列转换链
            //（转换器面向属性域值，计数经转换链会被错误变换）；Date 的比较值是属性域 DateTime，与等值比较一样经列转换链
            operand = part == DatePart.Date
                ? PredicateOperand.ForColumn(column, datePartSql)
                : PredicateOperand.ForRawColumn(column, datePartSql);
            return true;
        }
        #endregion

        #region Math 函数包裹
        /// <summary>
        /// 尝试把方法调用解析为数值列的 Math 函数包裹（Math.Abs/Floor/Ceiling/Sqrt/Sign 单参调用与 Math.Pow 双参调用）。
        /// <para>列实参（剥去类型转换与可空值类型的 .Value 访问后）经 <see cref="TryResolveColumn"/> 语境解析（WHERE 直连实体列 / HAVING 分组键列），非数值列显式拒绝。</para>
        /// <para>Math.Pow 的指数须为可求值数值（常量或闭包值，整型族/浮点/char，可赋给 double，统一转为 double 参数化、永不内联，不支持列）。</para>
        /// <para>白名单之外的 Math 方法（如 Math.Round）在引用谓词参数时显式拒绝，纯闭包形态交由值侧求值；与列无关的调用返回 false。</para>
        /// <para>计数域操作数：比较值原样绑定不经列转换链。</para>
        /// </summary>
        /// <param name="node">待解析的方法调用表达式。</param>
        /// <param name="operand">解析产物（方言函数名包裹的列 SQL，Pow 含指数参数占位）。</param>
        /// <returns>命中 Math 函数包裹模式时返回 true。</returns>
        protected bool TryGetMathCall(MethodCallExpression node, out PredicateOperand operand)
        {
            operand = null;

            if (!node.Method.IsStatic || node.Method.DeclaringType != typeof(Math))
                return false;

            MathFunction function;
            switch (node.Method.Name)
            {
                case "Abs":
                    function = MathFunction.Abs;
                    break;
                case "Floor":
                    function = MathFunction.Floor;
                    break;
                case "Ceiling":
                    function = MathFunction.Ceiling;
                    break;
                case "Sqrt":
                    function = MathFunction.Sqrt;
                    break;
                case "Sign":
                    function = MathFunction.Sign;
                    break;
                case "Pow":
                    function = MathFunction.Pow;
                    break;
                default:
                    // 白名单之外的 Math 方法：引用谓词参数时精确拒绝；纯闭包形态（如 Math.Round(闭包值)）交由值侧求值
                    if (referenceDetector.Detect(node))
                        throw new NotSupportedException($"谓词表达式不支持方法调用 '{node}'。");

                    return false;
            }

            // 单参函数与双参 Pow 的实参数须匹配，其余形态（如手搭的 Math.Abs(x, y)）交由通用拒绝路径
            if (node.Arguments.Count != (function == MathFunction.Pow ? 2 : 1))
                return false;

            // 实参（x.Score 或 x.Score.Value）交由语境列解析，转换剥离与可空 .Value 解包由实现方单点处理
            var column = TryResolveColumn(node.Arguments[0]);
            if (column == null)
                return false;

            var valueType = column.UnderlyingType ?? column.PropertyType;
            if (!TypeHelper.IsNumeric(valueType, includeNullable: false))
                throw new NotSupportedException($"属性 '{column.PropertyName}' 不是数值类型，不支持 Math 函数包裹。");

            // 产物：方言产出的函数调用文本（拼写与实参定形）。Pow 的指数须为可求值数值
            //（常量与闭包值同待遇，求值并参数化、永不内联；引用列等不可求值形态由 Evaluate 的守卫拒绝）
            string exponentParameter = null;
            if (function == MathFunction.Pow)
            {
                var exponent = node.Arguments[1];
                if (referenceDetector.Detect(exponent))
                    throw new NotSupportedException("Math.Pow 的指数不支持，仅支持常量或闭包值。");

                // 指数统一转为 double 参数化（与 Math.Pow(double, double) 的编译期隐式转换一致，数值与 char 均可转换），
                // 非数值形态由 Convert 直接抛出，翻译期无需再分类
                var parameter = parameterBuilder.CreateParameter(parameterNameAllocator.Allocate("Exponent"), Convert.ToDouble(exponent.Evaluate()));
                parameters.Add(parameter);
                exponentParameter = parameter.ParameterName;
            }

            var quotedColumn = sqlDialect.QuoteIdentifier(column.ColumnName);
            var mathSql = sqlDialect.GetMathFunction(function, quotedColumn, exponentParameter);

            // 计数域操作数：数值比较值（如 5.5）是属性域派生的数值而非属性域值，原样绑定不经列转换链
            //（转换器面向属性域值，计数经转换链会被错误变换）
            operand = PredicateOperand.ForRawColumn(column, mathSql);
            return true;
        }
        #endregion
        #endregion

        #region 非法表达式
        protected override Expression VisitTypeBinary(TypeBinaryExpression node) => ThrowUnsupportedPredicate(node);
        protected override Expression VisitConditional(ConditionalExpression node) => ThrowUnsupportedPredicate(node);
        protected override Expression VisitInvocation(InvocationExpression node) => ThrowUnsupportedPredicate(node);
        protected override Expression VisitLambda<T>(Expression<T> node) => ThrowUnsupportedPredicate(node);
        protected override Expression VisitParameter(ParameterExpression node) => ThrowUnsupportedPredicate(node);
        protected override Expression VisitNew(NewExpression node) => ThrowUnsupportedPredicate(node);
        protected override Expression VisitNewArray(NewArrayExpression node) => ThrowUnsupportedPredicate(node);
        protected override Expression VisitMemberInit(MemberInitExpression node) => ThrowUnsupportedPredicate(node);
        protected override Expression VisitListInit(ListInitExpression node) => ThrowUnsupportedPredicate(node);
        protected override Expression VisitDynamic(DynamicExpression node) => ThrowUnsupportedPredicate(node);
        protected override Expression VisitIndex(IndexExpression node) => ThrowUnsupportedPredicate(node);
        protected override Expression VisitBlock(BlockExpression node) => ThrowUnsupportedPredicate(node);
        protected override Expression VisitTry(TryExpression node) => ThrowUnsupportedPredicate(node);
        protected override Expression VisitLabel(LabelExpression node) => ThrowUnsupportedPredicate(node);
        protected override Expression VisitGoto(GotoExpression node) => ThrowUnsupportedPredicate(node);
        protected override Expression VisitSwitch(SwitchExpression node) => ThrowUnsupportedPredicate(node);
        protected override Expression VisitLoop(LoopExpression node) => ThrowUnsupportedPredicate(node);
        protected override Expression VisitDefault(DefaultExpression node) => ThrowUnsupportedPredicate(node);
        protected override Expression VisitDebugInfo(DebugInfoExpression node) => ThrowUnsupportedPredicate(node);
        protected override Expression VisitRuntimeVariables(RuntimeVariablesExpression node) => ThrowUnsupportedPredicate(node);
        protected override Expression VisitExtension(Expression node) => ThrowUnsupportedPredicate(node);

        /// <summary>非谓词合法形态的统一拒绝。</summary>
        protected Expression ThrowUnsupportedPredicate(Expression node)
        {
            // 类型测试/三元等若放行，默认 Visit 行为会递归子节点静默产出空片段或垃圾 SQL，在此统一拦截
            throw new NotSupportedException($"谓词表达式不支持 '{node}'。");
        }
        #endregion
    }
}
