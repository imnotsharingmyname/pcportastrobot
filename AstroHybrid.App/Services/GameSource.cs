using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace AstroHybrid.App.Services
{
    public static class GameSource
    {
        // PS5 fake packages and the images far-ps5pkg reads (all read in place through tools\ps5pkgx.exe and,
        // while playing, the runtime's /app0 image backend).
        public static readonly string[] ImageExtensions = { ".pkg", ".ffpfsc", ".ffpfs", ".ffpkg", ".exfat" };

        // A standalone archive: a ZArchive (.zar), a PS5 fake package or an image.
        public static bool IsArchive(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            return string.Equals(Path.GetExtension(Normalize(path!)), ".zar", StringComparison.OrdinalIgnoreCase) || IsImage(path);
        }

        public static bool IsImage(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            var extension = Path.GetExtension(Normalize(path!));
            foreach (var image in ImageExtensions)
                if (string.Equals(extension, image, StringComparison.OrdinalIgnoreCase)) return true;
            return extension.Length == 0 && HasPackageHeader(Normalize(path!));
        }

        // A dump tool may save the package without an extension; the file's first bytes still say what it is.
        private static bool HasPackageHeader(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    return stream.ReadByte() == 0x7F && stream.ReadByte() == 'F' && stream.ReadByte() == 'I' && stream.ReadByte() == 'H';
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return false;
            }
        }

        public static bool IsArchiveFile(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            var source = Normalize(path!);
            return IsArchive(source) && File.Exists(source);
        }

        public static bool Exists(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            var source = Normalize(path!);
            if (Directory.Exists(source)) return File.Exists(Path.Combine(source, "eboot.bin"));
            return IsArchiveFile(source);
        }

        public static bool SamePath(string? left, string? right)
        {
            if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
            return string.Equals(NormalizeFullPath(left!), NormalizeFullPath(right!), StringComparison.OrdinalIgnoreCase);
        }

        // Materializes only what the relinker/startup requires. Optional data remains in the original archive.
        public static string MaterializeForSetup(string archivePath, string outputDirectory,
            IProgress<ArchiveProgress>? progress, CancellationToken cancellationToken = default, string? packageTool = null)
        {
            var output = Path.GetFullPath(outputDirectory);
            var source = Path.GetFullPath(archivePath);
            var outputPrefix = output.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (source.StartsWith(outputPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The source archive cannot be inside the generated setup directory.");
            if (IsImage(source))
                return MaterializePackage(source, output, progress, cancellationToken, packageTool);

            using (var archive = ZArchiveReader.Open(source))
            {
                if (archive.Entries.ContainsKey("app0/") && !archive.Entries.ContainsKey("eboot.bin"))
                    throw new InvalidDataException("The ZArchive has a wrapped app0/ root.");
                if (!archive.Entries.TryGetValue("eboot.bin", out var eboot) || eboot.IsDirectory)
                    throw new InvalidDataException("eboot.bin not found in the selected ZArchive.");
                if (!archive.Entries.ContainsKey("sce_module/") || !archive.Entries.ContainsKey("sce_sys/") || !archive.Entries.ContainsKey("data/"))
                    throw new InvalidDataException("The ZArchive is missing sce_module, sce_sys, or data.");

                var required = new List<ArchiveEntry> { eboot };
                var moduleCount = 0;
                foreach (var entry in archive.Entries.Values)
                {
                    if (entry.IsDirectory) continue;
                    if (entry.Path.StartsWith("sce_module/", StringComparison.OrdinalIgnoreCase) &&
                        entry.Path.EndsWith(".prx", StringComparison.OrdinalIgnoreCase))
                    {
                        if (entry.Path.EndsWith(".guest.prx", StringComparison.OrdinalIgnoreCase)) continue;
                        required.Add(entry);
                        moduleCount++;
                    }
                    else if (entry.Path.StartsWith("sce_sys/", StringComparison.OrdinalIgnoreCase) ||
                             entry.Path.Equals("args.txt", StringComparison.OrdinalIgnoreCase) ||
                             entry.Path.Equals("param.sfx", StringComparison.OrdinalIgnoreCase))
                    {
                        required.Add(entry);
                    }
                }
                if (moduleCount == 0) throw new InvalidDataException("No original .prx modules were found in sce_module.");

                long total = 0;
                foreach (var entry in required) total = checked(total + ToLong(entry.Size));
                long completed = 0;
                cancellationToken.ThrowIfCancellationRequested();
                if (Directory.Exists(output)) GameSetup.DeleteTree(output);
                Directory.CreateDirectory(output);
                progress?.Report(new ArchiveProgress(total == 0 ? 100 : 0, "Preparing archive setup files...", 0, total));
                foreach (var entry in required)
                {
                    var before = completed;
                    var entryProgress = progress == null ? null : new InlineProgress<ArchiveProgress>(p =>
                    {
                        var done = checked(before + p.ProcessedBytes);
                        var percent = total == 0 ? 100 : (int)Math.Min(99, done * 100 / total);
                        progress.Report(new ArchiveProgress(percent, "Extracting setup files from ZArchive", done, total));
                    });
                    archive.ExtractEntry(entry, output, entryProgress, cancellationToken);
                    completed = checked(completed + ToLong(entry.Size));
                }
                progress?.Report(new ArchiveProgress(100, "Archive setup files are ready.", total, total));
            }
            return output;
        }

        // The startup files of a package or image, checked the same way as a ZArchive's. In a PS5 package
        // sce_sys assets (param.json, artwork, icon0.png, trophy2/*, uds/*) live in outer CNT metadata
        // under pkg_metadata/ instead of the inner PFS sce_sys/ folder; copy all non-internal metadata
        // entries into sce_sys so .pkg installs match extracted folder installs (#555).
        public const string PackageMetadataPrefix = "pkg_metadata/";
        public const string PackageParamJson = "pkg_metadata/param.json";

        public static bool IsPackageSceSysMetadata(string entryPath)
        {
            if (string.IsNullOrEmpty(entryPath) ||
                !entryPath.StartsWith(PackageMetadataPrefix, StringComparison.OrdinalIgnoreCase))
                return false;
            var relative = entryPath.Substring(PackageMetadataPrefix.Length);
            if (relative.Length == 0 || relative[0] == '/' || relative[0] == '\\' || relative[0] == '.')
                return false;
            if (relative.IndexOf('\\') >= 0) return false;
            foreach (var segment in relative.Split('/'))
            {
                if (segment.Length == 0 || segment == "." || segment == "..") return false;
            }
            if (relative.Equals("fih_header.bin", StringComparison.OrdinalIgnoreCase) ||
                relative.Equals("cnt_header.bin", StringComparison.OrdinalIgnoreCase) ||
                relative.Equals("pfs_image_encrypted.bin", StringComparison.OrdinalIgnoreCase))
                return false;
            if (relative.IndexOf('/') < 0 &&
                relative.StartsWith("entry_", StringComparison.OrdinalIgnoreCase) &&
                relative.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }

        public static List<string> PackageSetupPaths(PackageReader.Listing listing)
        {
            if (!listing.HasGameFiles)
            {
                var why = listing.Notes.Count > 0 ? " (" + string.Join("; ", listing.Notes) + ")" : "";
                throw new InvalidDataException("The game files inside this package or image cannot be read" + why + ".");
            }
            if (listing.Entries["eboot.bin"].IsDirectory) throw new InvalidDataException("eboot.bin not found in the selected package or image.");
            foreach (var directory in new[] { "sce_module", "sce_sys", "data" })
            {
                if (!listing.Entries.TryGetValue(directory, out var entry) || !entry.IsDirectory)
                    throw new InvalidDataException($"The package or image is missing {directory}.");
            }
            var paths = new List<string> { "eboot.bin", "sce_sys" };
            foreach (var entry in listing.Entries.Values)
            {
                if (entry.IsDirectory || !entry.Path.StartsWith("sce_module/", StringComparison.OrdinalIgnoreCase)) continue;
                if (entry.Path.EndsWith(".prx", StringComparison.OrdinalIgnoreCase) &&
                    !entry.Path.EndsWith(".guest.prx", StringComparison.OrdinalIgnoreCase))
                    paths.Add(entry.Path);
            }
            if (paths.Count == 2) throw new InvalidDataException("No original .prx modules were found in sce_module.");
            foreach (var optional in new[] { "args.txt", "param.sfx" })
                if (listing.Entries.TryGetValue(optional, out var entry) && !entry.IsDirectory) paths.Add(optional);
            foreach (var entry in listing.Entries.Values)
            {
                if (entry.IsDirectory || !IsPackageSceSysMetadata(entry.Path)) continue;
                var relative = entry.Path.Substring(PackageMetadataPrefix.Length);
                if (!listing.Entries.ContainsKey("sce_sys/" + relative))
                    paths.Add(entry.Path);
            }
            return paths;
        }

        // Moves extracted pkg_metadata/* files into sce_sys/* (preserving subdirectories like trophy2/
        // and uds/) without overwriting files already present in the inner PFS sce_sys/.
        public static int MergePackageMetadata(string metadataRoot, string sceSysRoot)
        {
            if (!Directory.Exists(metadataRoot)) return 0;
            var metaFull = Path.GetFullPath(metadataRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var sceSysFull = Path.GetFullPath(sceSysRoot);
            var sceSysPrefix = sceSysFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(sceSysFull);
            int moved = 0;
            foreach (var file in Directory.GetFiles(metadataRoot, "*", SearchOption.AllDirectories))
            {
                var full = Path.GetFullPath(file);
                if (!full.StartsWith(metaFull, StringComparison.OrdinalIgnoreCase)) continue;
                var relative = full.Substring(metaFull.Length).Replace('\\', '/');
                if (!IsPackageSceSysMetadata(PackageMetadataPrefix + relative)) continue;
                var destination = Path.GetFullPath(Path.Combine(sceSysFull, relative.Replace('/', Path.DirectorySeparatorChar)));
                if (!destination.StartsWith(sceSysPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (File.Exists(destination)) continue;
                var parent = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                File.Move(full, destination);
                moved++;
            }
            return moved;
        }

        // Backfills missing sce_sys metadata (trophies, artwork, icon0.png) for existing .pkg installs
        // created before #555 without requiring the user to re-run Setup. Writes only into the launcher's
        // own Build\RunHybrid\app0\sce_sys (which points to Build\ZarSource\sce_sys for package installs).
        public static bool EnsurePackageMetadata(string rootDirectory, string? packageTool = null)
        {
            try
            {
                var runHybrid = Path.Combine(rootDirectory, "Build", "RunHybrid");
                var packagePath = GameSetup.ReadApp0Image(runHybrid);
                if (string.IsNullOrWhiteSpace(packagePath) || !File.Exists(packagePath)) return false;
                var sceSys = Path.Combine(runHybrid, "app0", "sce_sys");
                if (!Directory.Exists(sceSys)) return false;
                bool hasTrophy = File.Exists(Path.Combine(sceSys, "trophy2", "trophy00.ucp"));
                bool hasArt = File.Exists(Path.Combine(sceSys, "pic0.png")) ||
                              File.Exists(Path.Combine(sceSys, "pic1.png")) ||
                              File.Exists(Path.Combine(sceSys, "icon0.png"));
                if (hasTrophy && hasArt) return false;

                var tool = packageTool ?? PackageReader.ToolPath(rootDirectory);
                if (!File.Exists(tool)) return false;
                var listing = PackageReader.List(packagePath!, tool);
                var missing = new List<string>();
                foreach (var entry in listing.Entries.Values)
                {
                    if (entry.IsDirectory || !IsPackageSceSysMetadata(entry.Path)) continue;
                    var relative = entry.Path.Substring(PackageMetadataPrefix.Length);
                    var dest = Path.Combine(sceSys, relative.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(dest)) missing.Add(entry.Path);
                }
                if (missing.Count == 0) return false;

                var temp = Path.Combine(Path.GetTempPath(), "astrohybrid-pkgmeta-" + Guid.NewGuid().ToString("N"));
                try
                {
                    Directory.CreateDirectory(temp);
                    PackageReader.Extract(packagePath!, temp, missing, null, tool);
                    return MergePackageMetadata(Path.Combine(temp, "pkg_metadata"), sceSys) > 0;
                }
                finally
                {
                    if (Directory.Exists(temp)) try { GameSetup.DeleteTree(temp); } catch { }
                }
            }
            catch
            {
                return false;
            }
        }

        private static string MaterializePackage(string package, string output, IProgress<ArchiveProgress>? progress,
            CancellationToken cancellationToken, string? packageTool)
        {
            progress?.Report(new ArchiveProgress(0, "Reading the package or image...", 0, 0));
            var listing = PackageReader.List(package, packageTool, cancellationToken);
            var paths = PackageSetupPaths(listing);
            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(output)) GameSetup.DeleteTree(output);
            Directory.CreateDirectory(output);
            PackageReader.Extract(package, output, paths, progress, packageTool, cancellationToken);
            var metadata = Path.Combine(output, "pkg_metadata");
            MergePackageMetadata(metadata, Path.Combine(output, "sce_sys"));
            if (Directory.Exists(metadata)) GameSetup.DeleteTree(metadata);
            progress?.Report(new ArchiveProgress(100, "Package setup files are ready.", 0, 0));
            return output;
        }

        private static long ToLong(ulong size)
        {
            if (size > long.MaxValue) throw new InvalidDataException("An archive setup entry is too large.");
            return (long)size;
        }

        private static string Normalize(string path) => path.Trim().Trim('"').Trim();

        private static string NormalizeFullPath(string path)
        {
            var full = Path.GetFullPath(Normalize(path));
            var rootLength = Path.GetPathRoot(full)?.Length ?? 0;
            var length = full.Length;
            while (length > rootLength &&
                   (full[length - 1] == Path.DirectorySeparatorChar || full[length - 1] == Path.AltDirectorySeparatorChar))
            {
                length--;
            }
            return length == full.Length ? full : full.Substring(0, length);
        }
    }
}
