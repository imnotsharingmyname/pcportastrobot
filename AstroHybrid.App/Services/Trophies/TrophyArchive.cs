namespace AstroHybrid.App.Services.Trophies
{
    public static class TrophyArchive
    {
        public static byte[]? ReadEntry(string archivePath, string entryName)
        {
            if (GameSource.IsImage(archivePath))
            {
                var bytes = PackageReader.ReadEntry(archivePath, entryName);
                return bytes != null && (ulong)bytes.Length <= (ulong)UcpReader.MaxPackageSize ? bytes : null;
            }
            using var archive = ZArchiveReader.Open(archivePath);
            if (!archive.Entries.TryGetValue(entryName, out var entry) || entry.IsDirectory ||
                entry.Size > (ulong)UcpReader.MaxPackageSize) return null;
            return archive.ReadEntry(entry, default);
        }
    }
}
