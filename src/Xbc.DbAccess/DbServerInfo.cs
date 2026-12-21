namespace Xbc.DbAccess
{
    /// <summary>
    /// 数据库服务器信息，包含提供程序报告的服务器版本、数据源、数据库名称，以及解析出的主/次/修订版本号。
    /// </summary>
    public class DbServerInfo
    {
        /// <summary>
        /// 提供程序报告的服务器版本字符串，未经解析。
        /// </summary>
        public string ServerVersion { get; set; }

        /// <summary>
        /// 数据源名称。
        /// </summary>
        public string DataSource { get; set; }

        /// <summary>
        /// 连接打开后的当前数据库名。
        /// </summary>
        public string Database { get; set; }

        /// <summary>
        /// 解析出的主版本号，未解析出时为 0。
        /// </summary>
        public int MajorVersion { get; set; }

        /// <summary>
        /// 解析出的次版本号，未解析出时为 0。
        /// </summary>
        public int MinorVersion { get; set; }

        /// <summary>
        /// 解析出的修订版本号，未解析出时为 0。
        /// </summary>
        public int RevisionVersion { get; set; }
    }
}
