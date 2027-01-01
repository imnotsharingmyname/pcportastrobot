using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace AstroHybrid.App.Services
{
    /// <summary>
    /// Keeps a played save slot from reading as "NEW GAME" on the title screen (#526), and keeps rotating copies of the
    /// save image so a lost slot can be restored.
    ///
    /// Astro Bot lists a memory card as "SAVE DATA n" (with START OVER and its overwrite warning) only when the slot's
    /// &lt;Progress&gt; records IsOpeningSequenceCompleted. The -skipIntro launch option drops the player on the world map
    /// without playing the opening, so a slot started or played that way never records it: the game loads it at boot
    /// (-skipIntro opens the playing slot directly), but after "Title" the card reads "NEW GAME n", with no warning,
    /// and choosing it starts the opening over that slot. Before each launch, a slot with real progress (coins, rescued
    /// bots, or a cleared level besides the starting hub) gets the flag, exactly as the game itself writes it, so its
    /// card shows its data and START OVER asks before replacing it. An unused slot's default block is left alone.
    ///
    /// The cards come from the game's memory, so nothing written to disk changes them while it runs: a slot created with
    /// -skipIntro still reads "NEW GAME" in that same session. <see cref="Watch"/> covers that session. It never writes
    /// to the image; when a slot loses its progress, it keeps the last image that still had it under backups\u&lt;user&gt;\replaced.
    ///
    /// Image layout (_sd_mem/u&lt;user&gt;/slot&lt;n&gt;.bin, 2 MiB): plain XML blocks, NUL-padded, User1 at 0x0, Common at
    /// 0x60000, User2 at 0xC0000, User3 at 0x120000, each 0x60000 bytes. Nothing else in the image is touched.
    /// </summary>
    public static class SaveGuard
    {
        public const int ImageSize = 0x200000;
        public const int BlockSize = 0x60000;
        public const int BackupsKept = 5;
        public const string BackupFolder = "backups";

        private static readonly KeyValuePair<string, int>[] UserBlocks =
        {
            new KeyValuePair<string, int>("User1", 0x0),
            new KeyValuePair<string, int>("User2", 0xC0000),
            new KeyValuePair<string, int>("User3", 0x120000),
        };

        public const string ReplacedFolder = "replaced";

        private const string Flag = "IsOpeningSequenceCompleted";
        private static readonly byte[] FlagTrue = Ascii("<" + Flag + ">true</" + Flag + ">");
        private static readonly byte[] FlagFalse = Ascii("<" + Flag + ">false</" + Flag + ">");
        private static readonly byte[] FlagOpen = Ascii("<" + Flag + ">");
        private static readonly byte[] Cleared = Ascii("<IsCleared>true</IsCleared>");
        // The game writes an unused slot's block with its starting hub already cleared.
        private const int ClearedInDefaultBlock = 1;
        private static readonly byte[] ProgressEmpty = Ascii("<Progress/>");
        private static readonly byte[] ProgressOpen = Ascii("<Progress>");

        /// <summary>
        /// Backs up and repairs every save image under &lt;runHybrid&gt;\_sd_mem. Never throws: problems are logged and the
        /// image is left as it was. Skips an image whose runtime journal is still pending (the runtime replays it first),
        /// and everything while a game process is running (it holds the save in memory and writes it back).
        /// </summary>
        public static void Protect(string runHybridPath, Action<string>? log = null, DateTime? nowUtc = null, Func<bool>? gameRunning = null)
        {
            try
            {
                var memory = Path.Combine(runHybridPath, "_sd_mem");
                if (!Directory.Exists(memory))
                    return;
                if ((gameRunning ?? GameIsRunning)())
                {
                    log?.Invoke("SaveGuard: Astro Bot is running; saves left unchanged");
                    return;
                }
                foreach (var user in Directory.GetDirectories(memory, "u*"))
                {
                    foreach (var image in Directory.GetFiles(user, "slot*.bin"))
                    {
                        try
                        {
                            ProtectImage(memory, user, image, log, nowUtc ?? DateTime.UtcNow);
                        }
                        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                        {
                            log?.Invoke($"SaveGuard: {image}: {e.Message} (left unchanged)");
                        }
                    }
                }
            }
            catch (Exception e)
            {
                log?.Invoke($"SaveGuard: {e.Message}");
            }
        }

        private static void ProtectImage(string memory, string user, string image, Action<string>? log, DateTime nowUtc)
        {
            if (File.Exists(Path.ChangeExtension(image, ".journal")))
            {
                log?.Invoke($"SaveGuard: {image} has a pending journal; left for the runtime to replay");
                return;
            }
            var bytes = File.ReadAllBytes(image);
            if (bytes.Length != ImageSize)
                return;

            var backup = Backup(memory, Path.GetFileName(user), image, bytes, nowUtc);
            if (backup != null)
                log?.Invoke($"SaveGuard: backup {backup}");

            var repaired = (byte[])bytes.Clone();
            var slots = Repair(repaired);
            if (slots.Count == 0)
                return;
            var temporary = image + ".guard";
            File.WriteAllBytes(temporary, repaired);
            File.Replace(temporary, image, null);
            log?.Invoke($"SaveGuard: {image}: marked the opening as played in {string.Join(", ", slots)} (#526)");
        }

        /// <summary>
        /// Follows the save images while the game runs, until disposed. Only reads them. Take it before the game starts,
        /// so the first image is the one the session began with.
        /// </summary>
        public static SaveWatch Watch(string runHybridPath, Action<string>? log = null, TimeSpan? interval = null) =>
            new SaveWatch(runHybridPath, log, interval ?? TimeSpan.FromSeconds(2));

        /// <summary>The user blocks with real progress in <paramref name="before"/> and none in <paramref name="after"/>.</summary>
        public static List<string> Lost(byte[] before, byte[] after)
        {
            var lost = new List<string>();
            if (before.Length != ImageSize || after.Length != ImageSize)
                return lost;
            foreach (var block in UserBlocks)
            {
                if (HasProgress(BlockText(before, block.Value)) && !HasProgress(BlockText(after, block.Value)))
                    lost.Add(block.Key);
            }
            return lost;
        }

        private static byte[] BlockText(byte[] image, int start)
        {
            var end = Array.IndexOf(image, (byte)0, start, BlockSize);
            var text = new byte[(end < 0 ? start + BlockSize : end) - start];
            Buffer.BlockCopy(image, start, text, 0, text.Length);
            return text;
        }

        public sealed class SaveWatch : IDisposable
        {
            private sealed class Seen
            {
                public byte[] Bytes = Array.Empty<byte>();
                public DateTime WrittenUtc;
            }

            private readonly string _memory;
            private readonly Action<string>? _log;
            private readonly Dictionary<string, Seen> _seen = new Dictionary<string, Seen>(StringComparer.OrdinalIgnoreCase);
            private readonly object _gate = new object();
            private readonly Timer _timer;
            private bool _disposed;

            internal SaveWatch(string runHybridPath, Action<string>? log, TimeSpan interval)
            {
                _memory = Path.Combine(runHybridPath, "_sd_mem");
                _log = log;
                Check();
                _timer = new Timer(_ => Tick(), null, interval, interval);
            }

            private void Tick()
            {
                // A check that is still running makes this one unnecessary.
                if (!Monitor.TryEnter(_gate)) return;
                try { if (!_disposed) Check(); }
                finally { Monitor.Exit(_gate); }
            }

            /// <summary>Looks at every image once. Never throws: a file in use is looked at again next time.</summary>
            internal void Check(DateTime? nowUtc = null)
            {
                lock (_gate)
                {
                    try
                    {
                        if (!Directory.Exists(_memory)) return;
                        foreach (var user in Directory.GetDirectories(_memory, "u*"))
                            foreach (var image in Directory.GetFiles(user, "slot*.bin"))
                                CheckImage(user, image, nowUtc ?? DateTime.UtcNow);
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
                    catch (Exception e) { _log?.Invoke($"SaveGuard: {e.Message}"); }
                }
            }

            private void CheckImage(string user, string image, DateTime nowUtc)
            {
                _seen.TryGetValue(image, out var last);
                var written = File.GetLastWriteTimeUtc(image);
                if (last != null && last.WrittenUtc == written) return;

                // The runtime writes its journal, then the image, then removes the journal: an image read while there is
                // one, or while it changes, may be half written.
                var journal = Path.ChangeExtension(image, ".journal");
                if (File.Exists(journal)) return;
                var bytes = ReadShared(image);
                if (File.Exists(journal) || File.GetLastWriteTimeUtc(image) != written || bytes.Length != ImageSize) return;

                if (last != null)
                {
                    var lost = Lost(last.Bytes, bytes);
                    if (lost.Count > 0)
                    {
                        // If this fails, the older image stays in _seen and the next check tries again.
                        var copy = Backup(_memory, Path.Combine(Path.GetFileName(user), ReplacedFolder), image, last.Bytes, nowUtc);
                        if (copy != null)
                            _log?.Invoke($"SaveGuard: {string.Join(", ", lost)} was started over; its earlier save is kept in {copy} (#526)");
                    }
                }
                _seen[image] = new Seen { Bytes = bytes, WrittenUtc = written };
            }

            // The game must still be able to write, replace and delete the file.
            private static byte[] ReadShared(string path)
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var copy = new MemoryStream())
                {
                    stream.CopyTo(copy);
                    return copy.ToArray();
                }
            }

            /// <summary>Stops, after one last look at what the game wrote while closing.</summary>
            public void Dispose()
            {
                lock (_gate)
                {
                    if (_disposed) return;
                    _disposed = true;
                    _timer.Dispose();
                    Check();
                }
            }
        }

        private static bool GameIsRunning()
        {
            var running = false;
            foreach (var process in Process.GetProcesses())
            {
                try { running |= process.ProcessName.StartsWith("AstroBot", StringComparison.OrdinalIgnoreCase); }
                catch (InvalidOperationException) { }
                finally { process.Dispose(); }
            }
            return running;
        }

        private const string StampFormat = "yyyyMMdd-HHmmss";

        private static string Name(string stem, DateTime stamp) => stem + "-" + stamp.ToString(StampFormat, CultureInfo.InvariantCulture);

        /// <summary>Writes a copy of the image unless the newest copy is identical; keeps the newest <see cref="BackupsKept"/>.</summary>
        public static string? Backup(string memory, string userFolder, string image, byte[] bytes, DateTime nowUtc)
        {
            var folder = Path.Combine(memory, BackupFolder, userFolder);
            var stem = Path.GetFileNameWithoutExtension(image);
            Directory.CreateDirectory(folder);
            var existing = Directory.GetFiles(folder, stem + "-*.bin").OrderBy(p => p, StringComparer.Ordinal).ToList();
            if (existing.Count > 0 && SameContent(existing[existing.Count - 1], bytes))
                return null;
            // Names sort by time: a copy within the same second takes the next free second, not a suffix.
            var stamp = nowUtc;
            if (existing.Count > 0)
            {
                var newest = Path.GetFileNameWithoutExtension(existing[existing.Count - 1]);
                if (string.CompareOrdinal(newest, Name(stem, stamp)) >= 0 &&
                    DateTime.TryParseExact(newest.Substring(stem.Length + 1), StampFormat, CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var last))
                    stamp = last.AddSeconds(1);
            }
            var name = Path.Combine(folder, Name(stem, stamp) + ".bin");
            while (File.Exists(name))
            {
                stamp = stamp.AddSeconds(1);
                name = Path.Combine(folder, Name(stem, stamp) + ".bin");
            }
            File.WriteAllBytes(name, bytes);
            existing.Add(name);
            foreach (var old in existing.OrderBy(p => p, StringComparer.Ordinal).Take(Math.Max(0, existing.Count - BackupsKept)))
                File.Delete(old);
            return name;
        }

        /// <summary>
        /// Marks the opening as played in each user block that has a cleared level but no IsOpeningSequenceCompleted=true.
        /// Returns the blocks changed. A block that does not look like the game's own XML is left alone.
        /// </summary>
        public static List<string> Repair(byte[] image)
        {
            var changed = new List<string>();
            if (image.Length != ImageSize)
                return changed;
            foreach (var block in UserBlocks)
            {
                var start = block.Value;
                var end = Array.IndexOf(image, (byte)0, start, BlockSize);
                if (end < 0)
                    continue;
                var text = new byte[end - start];
                Buffer.BlockCopy(image, start, text, 0, text.Length);
                var replaced = RepairBlock(text, block.Key);
                if (replaced == null || replaced.Length >= BlockSize)
                    continue;
                Buffer.BlockCopy(replaced, 0, image, start, replaced.Length);
                Array.Clear(image, start + replaced.Length, BlockSize - replaced.Length);
                changed.Add(block.Key);
            }
            return changed;
        }

        private static byte[]? RepairBlock(byte[] text, string name)
        {
            var open = IndexOf(text, Ascii("<" + name + ">"), 0);
            if (open < 0 || open > 16 || IndexOf(text, Ascii("</" + name + ">"), open) < 0)
                return null;
            if (IndexOf(text, FlagTrue, 0) >= 0 || !HasProgress(text))
                return null;
            var newline = IndexOf(text, Ascii("\r\n"), 0) >= 0 ? "\r\n" : "\n";
            if (Count(text, FlagFalse) == 1)
                return Replace(text, IndexOf(text, FlagFalse, 0), FlagFalse.Length, FlagTrue);
            if (IndexOf(text, FlagOpen, 0) >= 0)
                return null;
            if (Count(text, ProgressEmpty) == 1)
                return Replace(text, IndexOf(text, ProgressEmpty, 0), ProgressEmpty.Length,
                    Ascii("<Progress>" + newline + "\t\t" + "<" + Flag + ">true</" + Flag + ">" + newline + "\t</Progress>"));
            if (Count(text, ProgressOpen) == 1)
            {
                var at = IndexOf(text, ProgressOpen, 0) + ProgressOpen.Length;
                return Replace(text, at, 0, Ascii(newline + "\t\t" + "<" + Flag + ">true</" + Flag + ">"));
            }
            return null;
        }

        /// <summary>Coins, rescued bots or a cleared level besides the starting hub: what the player would lose.</summary>
        public static bool HasProgress(byte[] block) =>
            Count(block, Cleared) > ClearedInDefaultBlock || Number(block, "NumCoin") > 0 || Number(block, "COUNT__RESCUED_BOTS_IN_ALL_WORLDS") > 0;

        private static long Number(byte[] block, string element)
        {
            var open = Ascii("<" + element + ">");
            var at = IndexOf(block, open, 0);
            if (at < 0)
                return 0;
            long value = 0;
            for (var i = at + open.Length; i < block.Length && block[i] >= (byte)'0' && block[i] <= (byte)'9' && value < int.MaxValue; i++)
                value = value * 10 + (block[i] - '0');
            return value;
        }

        private static byte[] Ascii(string value) => Encoding.ASCII.GetBytes(value);

        private static byte[] Replace(byte[] text, int at, int length, byte[] with)
        {
            var result = new byte[text.Length - length + with.Length];
            Buffer.BlockCopy(text, 0, result, 0, at);
            Buffer.BlockCopy(with, 0, result, at, with.Length);
            Buffer.BlockCopy(text, at + length, result, at + with.Length, text.Length - at - length);
            return result;
        }

        private static int IndexOf(byte[] haystack, byte[] needle, int from)
        {
            for (var i = from; i <= haystack.Length - needle.Length; i++)
            {
                var j = 0;
                while (j < needle.Length && haystack[i + j] == needle[j])
                    j++;
                if (j == needle.Length)
                    return i;
            }
            return -1;
        }

        private static int Count(byte[] haystack, byte[] needle)
        {
            var count = 0;
            for (var at = IndexOf(haystack, needle, 0); at >= 0; at = IndexOf(haystack, needle, at + needle.Length))
                count++;
            return count;
        }

        private static bool SameContent(string path, byte[] bytes)
        {
            var info = new FileInfo(path);
            if (info.Length != bytes.Length)
                return false;
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(path))
                return sha.ComputeHash(stream).SequenceEqual(sha.ComputeHash(bytes));
        }
    }
}
