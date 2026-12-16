namespace ChartAnalysis
{
    /// <summary>
    /// Application metadata shown to the user, such as the Settings About panel.
    /// </summary>
    public static class AppInfo
    {
        private const string FallbackVersion = "v0.1";

        public const string AppName = "Chart Analysis AI";
        public const string DeveloperName = "Jonathan";
        public const string DeveloperRole = "Developer";
        public const string DeveloperLocation = "Hong Kong";

        /// <summary>
        /// Short display version derived from the executing assembly version,
        /// formatted as <c>v&lt;major&gt;.&lt;minor&gt;</c>.
        /// </summary>
        public static string DisplayVersion
        {
            get
            {
                Version? version = typeof(AppInfo).Assembly.GetName().Version;
                return version is null
                    ? FallbackVersion
                    : $"v{version.Major}.{version.Minor}";
            }
        }
    }
}
