using System;
using System.IO;

namespace AstroHybrid.App.Services
{
    /// <summary>
    /// Remembers that the developer's message (Views/DeveloperMessageWindow) was read, in its own file: the settings
    /// file is saved by several view models, each from its own copy.
    /// </summary>
    public sealed class DeveloperMessage
    {
        // Change this with the text: everyone then sees the new message once. Later releases with the same text stay quiet.
        public const string CurrentId = "2027-01-sorry-for-the-silence";

        private readonly string _path;

        public DeveloperMessage(string rootDirectory)
        {
            _path = Path.Combine(rootDirectory, "Build", "developer-message.txt");
        }

        public bool ShouldShow
        {
            get
            {
                try { return !File.Exists(_path) || File.ReadAllText(_path).Trim() != CurrentId; }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
            }
        }

        /// <summary>False when the folder is not writable: the message then comes again on the next start.</summary>
        public bool MarkSeen()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.WriteAllText(_path, CurrentId);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }
    }
}
