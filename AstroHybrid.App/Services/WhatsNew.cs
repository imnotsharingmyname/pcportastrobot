using System;
using System.Collections.Generic;
using System.IO;

namespace AstroHybrid.App.Services
{
    /// <summary>
    /// What the installed version fixed, shown once on the first start after an update (Views/WhatsNewWindow, and its
    /// twin in the Linux launcher). The version last shown is kept in its own file, as DeveloperMessage does.
    /// </summary>
    public sealed class WhatsNew
    {
        /// <summary>The release the list below belongs to. Change both together for every release.</summary>
        public const string Version = "1.2.43";

        public static readonly IReadOnlyList<KeyValuePair<string, string>> Items = new[]
        {
            Item("The final level can be finished",
                 "Dying while the last boss loads no longer leaves the reload screen spinning, and the boss no longer fails to appear if the ship gets there first. (#561, #644)"),
            Item("Physics that hold up at 30 FPS and above 85",
                 "Volcanoes, ball launchers, jumps and the prize box at the end of a level now behave as they do at 60 FPS, and Going Loco no longer closes on its last jump. Your installed game is updated the next time you press Play. (#553, #344, #646)"),
            Item("Fewer crashes",
                 "A busy scene could fill the game's draw buffers and close it. Fixed 1080p no longer loses the graphics device in Mana Tree. The GPU diagnostics no longer cause a crash of their own. (#622, #620, #273)"),
            Item("Controllers without a gyro",
                 "Tilt with the right stick works again with Xbox controllers, and cleaning a console part no longer gets stuck when the game runs below 60 FPS. (#584, #590, #631)"),
            Item("A stuck game no longer blocks Play",
                 "If Astro Bot is still closing or was left running, the launcher now tells you and can end it, instead of saying it exited normally. (#567, #629)"),
            Item("Text that shows up, and Arabic that reads correctly",
                 "Missing system fonts no longer leave empty text, and Arabic letters now join and run from right to left. (#507, #509, #18)"),
            Item("Skip to the title screen",
                 "A new option under Intro goes straight to the title screen. (#632)"),
        };

        private static KeyValuePair<string, string> Item(string title, string text) => new KeyValuePair<string, string>(title, text);

        private readonly string _path;
        private readonly string _game;

        public WhatsNew(string rootDirectory)
        {
            _path = Path.Combine(rootDirectory, "Build", "whats-new.txt");
            _game = Path.Combine(rootDirectory, "Build", "RunHybrid");
        }

        /// <summary>True once per version, and only after an update: a new player has nothing to compare it with.</summary>
        public bool ShouldShow
        {
            get
            {
                try
                {
                    if (File.Exists(_path)) return File.ReadAllText(_path).Trim() != Version;
                    // Versions before 1.2.42 left no file; an installed game tells an update from a first install.
                    return File.Exists(Path.Combine(_game, "AstroBot.exe")) || File.Exists(Path.Combine(_game, "AstroBot"));
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
            }
        }

        /// <summary>Before the first setup: once the game is installed it would look like an update.</summary>
        public void SkipOnFirstInstall()
        {
            if (!ShouldShow) MarkSeen();
        }

        /// <summary>False when the folder is not writable: the list then comes again on the next start.</summary>
        public bool MarkSeen()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.WriteAllText(_path, Version);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }
    }
}
