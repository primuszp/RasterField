using System;
using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace RasterField.Tests
{
    /// <summary>Keeps every test run (parallel ones too) away from the user's real settings file.</summary>
    public class TestSettingsFolder
    {
        private static readonly string Folder = Path.Combine(Path.GetTempPath(), "rasterfield-tests-" + Environment.ProcessId);

#pragma warning disable CA2255 // the override must be in place before any test touches the settings
        [ModuleInitializer]
        internal static void Redirect()
        {
            AppSettings.FolderOverride = Folder;
            AppDomain.CurrentDomain.ProcessExit += (_, _) => { if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true); };
        }
#pragma warning restore CA2255

        [Fact]
        public void Settings_are_redirected_away_from_the_user_profile() =>
            Assert.StartsWith(Folder, AppSettings.SettingsPath(), StringComparison.Ordinal);
    }
}
