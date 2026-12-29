namespace ChartAnalysis
{
    /// <summary>
    /// Application metadata shown to the user, such as the Settings About panel.
    /// </summary>
    public static class AppInfo
    {
        private const string FallbackVersion = "v1.1";

        public const string AppName = "Chart Analysis AI";
        public const string Subtitle = "AI control panel";
        public const string DeveloperName = "Jonathan";
        public const string DeveloperRole = "Developer";
        public const string DeveloperLocation = "Hong Kong";
        public const string DeveloperTitle = "Developer · Hong Kong";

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

        /// <summary>Alias matching the AppTemplate shell naming.</summary>
        public static string VersionText => DisplayVersion;
    }
}
