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
        public const string Version = "1.2.42";

        public static readonly IReadOnlyList<KeyValuePair<string, string>> Items = new[]
        {
            Item("Saves no longer look like a new game",
                 "A slot you played with Skip Intro showed NEW GAME on the title screen, and picking it started over. It now shows its save data. Your saves are also backed up before each start. (#526)"),
            Item("Ship shots reach their target",
                 "In Play Squadron Go!, shots could explode at the muzzle at some frame rates. Your installed game is fixed the next time you press Play. (#522, #527, #695)"),
            Item("L2 and R2 always reach the game",
                 "The setting that could switch the triggers off is gone. With it off, the ship could not shoot. (#522)"),
            Item("RecompLauncher knows both game IDs",
                 "PPSA21567 and PPSA21564 are both recognised when you choose your game folder. (#649)"),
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
