using System;
using System.Windows;
using musicApp.Helpers;

namespace musicApp
{
    public partial class App : Application
    {
        private static bool _pendingOpenSettings;
        private static bool _pendingOpenInfo;
        private static string? _pendingSettingsSection;
        private static string? _pendingInfoSection;

        internal static LaunchParseResult TakeLaunchPending()
        {
            var r = new LaunchParseResult
            {
                OpenSettings = _pendingOpenSettings,
                OpenInfo = _pendingOpenInfo,
                SettingsSection = _pendingSettingsSection,
                InfoSection = _pendingInfoSection,
            };
            _pendingOpenSettings = false;
            _pendingOpenInfo = false;
            _pendingSettingsSection = null;
            _pendingInfoSection = null;
            return r;
        }

        /// <summary>Set when launched by scripts\shot.ps1: take one screenshot and exit.</summary>
        internal static Screenshot.ShotRequest? Shot { get; private set; }

        protected override void OnStartup(StartupEventArgs e)
        {
            try
            {
                Shot = Screenshot.ShotRequest.Parse(e.Args);
            }
            catch (ArgumentException ex)
            {
                Screenshot.ShotLog.WriteForArgs(e.Args, $"ERROR {ex.Message}");
                Environment.Exit(1);
            }

            var parsed = LaunchArgsParser.Parse(e.Args);
            _pendingOpenSettings = parsed.OpenSettings;
            _pendingOpenInfo = parsed.OpenInfo;
            _pendingSettingsSection = parsed.SettingsSection;
            _pendingInfoSection = parsed.InfoSection;
            SmoothScroll.Register();
            base.OnStartup(e);
        }

        protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
        {
            base.OnSessionEnding(e);
            if (!e.Cancel)
                (MainWindow as MainWindow)?.SaveForSessionEnd();
        }
    }
}
