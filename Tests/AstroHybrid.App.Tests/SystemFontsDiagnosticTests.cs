using System;
using System.IO;
using AstroHybrid.App.Services;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public class SystemFontsDiagnosticTests
    {
        [Fact]
        public void MissingFontsDirectoryReportsDiagnosticWarning()
        {
            var root = Path.Combine(Path.GetTempPath(), "ah-fonts-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var warning = LauncherService.CheckSystemFontsDirectory(root);
                Assert.NotNull(warning);
                Assert.Contains("anyps5-fonts", warning!, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        [Fact]
        public void CompleteFontsDirectoryReturnsNull()
        {
            var root = Path.Combine(Path.GetTempPath(), "ah-fonts-test-" + Guid.NewGuid().ToString("N"));
            var fonts = Path.Combine(root, "Build", "RunHybrid", "anyps5-fonts");
            Directory.CreateDirectory(fonts);
            try
            {
                for (int i = 0; i < 16; i++) File.WriteAllBytes(Path.Combine(fonts, $"font{i}.ttf"), new byte[] { 1 });
                for (int i = 0; i < 4; i++) File.WriteAllBytes(Path.Combine(fonts, $"cjk{i}.ttc"), new byte[] { 1 });
                Assert.Null(LauncherService.CheckSystemFontsDirectory(root));
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }
    }
}
