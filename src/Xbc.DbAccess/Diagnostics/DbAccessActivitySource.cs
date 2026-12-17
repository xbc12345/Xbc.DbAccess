using System.Diagnostics;

namespace Xbc.DbAccess.Diagnostics
{
    /// <summary>
    /// DbAccess ActivitySource，发布 SQL 执行 span（<see cref="ActivityName"/>，ActivityKind.Client），
    /// 携带 SQL 文本，供业务问题排查与慢 SQL 定位。
    /// <para>tag 遵循 OTel 数据库语义约定（db.system.name / db.operation.name / db.query.text），SQL 文本不含参数值。</para>
    /// <para>未接入 ActivityListener 时 <see cref="ActivitySource.StartActivity(string, ActivityKind)"/> 返回 null，调用方判空，零开销。</para>
    /// </summary>
    public static class DbAccessActivitySource
    {
        /// <summary>
        /// ActivitySource 名称，与 <see cref="DbAccessMetrics.MeterName"/> 同名。
        /// </summary>
        public const string Name = "Xbc.DbAccess";

        /// <summary>
        /// SQL 执行 span 名称。
        /// </summary>
        public const string ActivityName = "Xbc.DbAccess.Execute";

        private static readonly ActivitySource activitySource = new ActivitySource(Name);

        private static readonly Dictionary<string, string> dbSystemNames = new(StringComparer.OrdinalIgnoreCase)
        {
            ["SqlClient"] = "microsoft.sql_server",
            ["MySqlClient"] = "mysql",
            ["Npgsql"] = "postgresql",
            ["Oracle"] = "oracle.db",
            ["SQLite"] = "sqlite",
        };

        /// <summary>
        /// 将提供程序名称映射为 OTel db.system.name 枚举值，未收录的提供程序返回 other_sql。
        /// </summary>
        private static string ToDbSystemName(string provider)
        {
            return dbSystemNames.TryGetValue(provider, out var dbSystemName) ? dbSystemName : "other_sql";
        }

        /// <summary>
        /// 开始一次 SQL 执行 span（ActivityKind.Client），未接入 listener 时返回 null。
        /// </summary>
        /// <param name="provider">提供程序名称（如 SqlClient、MySqlClient）。</param>
        /// <param name="operation">操作名称（如 ExecuteNonQuery）。</param>
        /// <param name="sql">SQL 命令文本（参数化占位符形式，不含参数值）。</param>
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
