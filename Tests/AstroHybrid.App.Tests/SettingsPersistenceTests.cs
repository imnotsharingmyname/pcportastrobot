using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AstroHybrid.App.Services;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public sealed class SettingsPersistenceTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "AstroHybrid-Settings-" + Guid.NewGuid());

        [Fact]
        public async Task UpdateCheckKeepsGraphicsChangesMadeDuringTheRequest()
        {
            var settingsManager = new SettingsManager(_root);
            var settings = settingsManager.Load();
            settingsManager.Save(settings);
            using var handler = new DelayedReleases();
            using var client = new HttpClient(handler);
            var updater = new UpdateService(_root, settingsManager, client);
            var check = updater.CheckForUpdatesAsync();
            Assert.False(check.IsCompleted);

            settings.Size = 3;
            settings.UpscaleAuto = false;
            settings.Upscale = 0;
            settingsManager.Save(settings);

            handler.Respond();
            var state = await check;
            Assert.Null(state.ErrorMessage);

            var saved = new SettingsManager(_root).Load();
            Assert.Equal(3, saved.Size);
            Assert.False(saved.UpscaleAuto);
            Assert.Equal(0, saved.Upscale);
            Assert.Equal(state.LastCheckTime, saved.LastUpdateCheck);
        }

        [Fact]
        public void IgnoringAndClearingAnUpdateKeepsLaterGraphicsChanges()
        {
            var settingsManager = new SettingsManager(_root);
            using var client = new HttpClient();
            var updater = new UpdateService(_root, settingsManager, client);
            updater.IgnoreVersion("9.0.0");
            Assert.Equal("9.0.0", new SettingsManager(_root).Load().IgnoredUpdateVersion);

            var settings = settingsManager.Load();
            settings.Fullscreen = false;
            settings.Fixed1080p = true;
            settingsManager.Save(settings);

            updater.ClearIgnoredVersion();
            var saved = new SettingsManager(_root).Load();
            Assert.Null(saved.IgnoredUpdateVersion);
            Assert.False(saved.Fullscreen);
            Assert.True(saved.Fixed1080p);
        }

        [Fact]
        public void Fixed1368pIsSavedAndAnOlderFileLeavesItOff()
        {
            var settingsManager = new SettingsManager(_root);
            var settings = settingsManager.Load();
            Assert.False(settings.Fixed1368p);
            settings.Fixed1368p = true;
            settingsManager.Save(settings);
            Assert.True(new SettingsManager(_root).Load().Fixed1368p);

            // A settings file from before the profile existed has no fixed1368p key.
            string path = Path.Combine(_root, "Build", "astrohybrid-settings.json");
            File.WriteAllText(path, File.ReadAllText(path).Replace("\"fixed1368p\": true,", ""));
            Assert.DoesNotContain("fixed1368p", File.ReadAllText(path));
            Assert.False(new SettingsManager(_root).Load().Fixed1368p);
        }

        [Fact]
        public void SavingAfterBackupRecoveryPreservesValidBackup()
        {
            var initialManager = new SettingsManager(_root);
            var settingsPath = initialManager.GetSettingsPath();

            var first = initialManager.Load();
            first.Size = 3;
            first.Fullscreen = false;
            first.Fixed1080p = true;
            initialManager.Save(first);

            var second = new SettingsManager(_root).Load();
            second.Size = 4;
            second.Fullscreen = true;
            second.Fixed1080p = false;
            initialManager.Save(second);

            File.WriteAllText(settingsPath, "{corrupt json");

            var recoveredManager = new SettingsManager(_root);
            var recovered = recoveredManager.Load();
            Assert.Equal(3, recovered.Size);
            Assert.False(recovered.Fullscreen);
            Assert.True(recovered.Fixed1080p);

            recovered.Size = 5;
            recoveredManager.Save(recovered);

            var savedAfterRecovery = new SettingsManager(_root).Load();
            Assert.Equal(5, savedAfterRecovery.Size);
            Assert.False(savedAfterRecovery.Fullscreen);
            Assert.True(savedAfterRecovery.Fixed1080p);

            File.WriteAllText(settingsPath, "{corrupt again");

            var fallbackManager = new SettingsManager(_root);
            var fallback = fallbackManager.Load();
            Assert.Equal(3, fallback.Size);
            Assert.False(fallback.Fullscreen);
            Assert.True(fallback.Fixed1080p);

            // Once the primary file is valid again, subsequent saves resume normal backup rotation.
            fallback.Size = 6;
            fallbackManager.Save(fallback);
            fallback.Size = 7;
            fallbackManager.Save(fallback);

            File.WriteAllText(settingsPath, "{corrupt after rotation");

            var rotatedBackup = new SettingsManager(_root).Load();
            Assert.Equal(6, rotatedBackup.Size);
            Assert.False(rotatedBackup.Fullscreen);
            Assert.True(rotatedBackup.Fixed1080p);
        }

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }

        private sealed class DelayedReleases : HttpMessageHandler
        {
            private readonly TaskCompletionSource<HttpResponseMessage> _response =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
                CancellationToken cancellationToken) => _response.Task;

            public void Respond() =>
                _response.SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        }
    }
}
