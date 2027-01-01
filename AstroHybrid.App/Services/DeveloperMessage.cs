using System;
using System.IO;

namespace AstroHybrid.App.Services
{
    /// <summary>
    /// Remembers that the developer's message (Views/DeveloperMessageWindow) was read in this release, in its own file: the settings
    /// file is saved by several view models, each from its own copy.
    /// </summary>
    public sealed class DeveloperMessage
    {
        // Change this with the text. The message comes once in every release, also for those who read it in an earlier one.
        public const string CurrentId = "2027-01-sorry-for-the-silence";

        private const string Seen = CurrentId + " " + WhatsNew.Version;

        private readonly string _path;

        public DeveloperMessage(string rootDirectory)
        {
            _path = Path.Combine(rootDirectory, "Build", "developer-message.txt");
        }

        public bool ShouldShow
        {
            get
            {
                try { return !File.Exists(_path) || File.ReadAllText(_path).Trim() != Seen; }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
            }
        }

        /// <summary>False when the folder is not writable: the message then comes again on the next start.</summary>
        public bool MarkSeen()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.WriteAllText(_path, Seen);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }
    }
}
