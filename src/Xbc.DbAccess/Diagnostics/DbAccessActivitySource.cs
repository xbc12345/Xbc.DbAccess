using System.Diagnostics;

namespace Xbc.DbAccess.Diagnostics
{
    /// <summary>
    /// DbAccess ActivitySource，发布 SQL 执行 span（<see cref="ActivityName"/>，ActivityKind.Client），
    /// 承载指标无法承载的 SQL 文本（慢 SQL 定位）。
    /// <para>tag 遵循 OTel 数据库语义约定（稳定版），db.system.name（DBMS 标识，取语义约定枚举值）、db.operation.name（操作名）、db.query.text（SQL 文本）。</para>
    /// <para>SQL 文本只进 span 不进指标（高基数限制），且不含参数值（框架全参数化执行）。</para>
    /// <para>未接入 ActivityListener 时 <see cref="ActivitySource.StartActivity(string, ActivityKind)"/> 返回 null，调用方判空，零开销。</para>
    /// </summary>
    public static class DbAccessActivitySource
    {
        /// <summary>
        /// ActivitySource 名称，与 Meter 名称一致。
        /// </summary>
        public const string Name = "Xbc.DbAccess";

        /// <summary>
        /// SQL 执行 span 名称。
        /// </summary>
        public const string ActivityName = "Xbc.DbAccess.Execute";

        private static readonly ActivitySource activitySource = new ActivitySource(Name);

        // 驱动名到 OTel db.system.name 枚举值的映射，键不区分大小写；未收录的驱动按约定回退 other_sql
        private static readonly Dictionary<string, string> dbSystemNames = new(StringComparer.OrdinalIgnoreCase)
        {
            ["SqlClient"] = "microsoft.sql_server",
            ["MySqlClient"] = "mysql",
            ["Npgsql"] = "postgresql",
            ["Oracle"] = "oracle.db",
            ["SQLite"] = "sqlite",
        };

        /// <summary>
        /// 将提供程序名称映射为 OTel db.system.name 枚举值，未收录的驱动返回 other_sql。
        /// </summary>
        private static string ToDbSystemName(string provider)
        {
            return dbSystemNames.TryGetValue(provider, out var dbSystemName) ? dbSystemName : "other_sql";
        }

        /// <summary>
        /// 开始一次 SQL 执行 span（ActivityKind.Client）。
        /// </summary>
        /// <param name="provider">提供程序名称，如 SqlClient、MySqlClient。</param>
        /// <param name="operation">操作名称，如 ExecuteNonQuery。</param>
        /// <param name="sql">SQL 命令文本（参数化占位符形式，不含参数值）。</param>
        /// <returns>已开始的 Activity；未接入 listener 时返回 null。</returns>
        internal static Activity StartExecution(string provider, string operation, string sql)
        {
            var activity = activitySource.StartActivity(ActivityName, ActivityKind.Client);
            if (activity != null)
            {
                activity.SetTag("db.system.name", ToDbSystemName(provider));
                activity.SetTag("db.operation.name", operation);
                activity.SetTag("db.query.text", sql);
            }

            return activity;
        }

        /// <summary>
        /// 在失败的 SQL 执行 span 上记录 OTel 约定的 exception 事件（type / message / stacktrace，堆栈为空时省略）与 error.type tag。
        /// </summary>
        /// <param name="activity">SQL 执行 span。</param>
        /// <param name="exception">执行抛出的异常。</param>
        internal static void RecordException(Activity activity, Exception exception)
        {
            // OTel 语义约定：exception.type 为异常类型的完整名称（fully qualified name）
            var exceptionType = exception.GetType().FullName;
            var tags = new ActivityTagsCollection
            {
                { "exception.type", exceptionType },
                { "exception.message", exception.Message }
            };

            if (!string.IsNullOrEmpty(exception.StackTrace))
                tags.Add("exception.stacktrace", exception.StackTrace);

            activity.AddEvent(new ActivityEvent("exception", tags: tags));
            activity.AddTag("error.type", exceptionType);
        }
    }
}
