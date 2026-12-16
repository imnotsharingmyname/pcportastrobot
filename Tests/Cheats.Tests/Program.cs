using System.Text.Json;
using AstroHybrid.App.Models;

int failures = 0;

void Check(bool condition, string name)
{
    if (!condition)
    {
        Console.Error.WriteLine("FAIL: " + name);
        failures++;
    }
}

void Same<T>(T expected, T actual, string name)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        Console.Error.WriteLine($"FAIL: {name}: expected {expected}, got {actual}");
        failures++;
    }
}

Same(12, CheatCatalog.All.Length, "registry count");
Same(CheatId.JumpHeight, CheatCatalog.All[0].Id, "internal id: jump");
Same(CheatId.InfiniteGlide, CheatCatalog.All[1].Id, "internal id: glide");
Same(CheatId.InfiniteHealth, CheatCatalog.All[2].Id, "internal id: health");
Same(CheatId.MovementSpeed, CheatCatalog.All[3].Id, "internal id: speed");
Same(CheatId.CoinMultiplier, CheatCatalog.All[4].Id, "internal id: coins");
Same(CheatId.InfiniteAirJumps, CheatCatalog.All[5].Id, "internal id: air jumps");
Same(CheatId.NoClip, CheatCatalog.All[6].Id, "internal id: no clip");
Same(CheatId.CoinMagnet, CheatCatalog.All[7].Id, "internal id: coin magnet");
Same(CheatId.UnlockAllLevels, CheatCatalog.All[8].Id, "internal id: unlock all levels");
Same(CheatId.InfiniteTime, CheatCatalog.All[9].Id, "internal id: infinite time");
Same(CheatId.TimerMultiplier, CheatCatalog.All[10].Id, "internal id: timer multiplier");
Same(CheatId.OneHitKill, CheatCatalog.All[11].Id, "internal id: one hit kill");
Same("Invincibility", CheatCatalog.Get(CheatId.InfiniteHealth).Label, "Invincibility label");
Same("cheatInfiniteHealth", CheatCatalog.Get(CheatId.InfiniteHealth).Key, "Invincibility key preserved");
Same("ASTROHYBRID_CHEAT_INFINITE_HEALTH", CheatCatalog.Get(CheatId.InfiniteHealth).EnvironmentVariable,
    "Invincibility env preserved");
Check(CheatCatalog.DisplayOrder.SequenceEqual(new[]
{
    CheatId.InfiniteHealth,
    CheatId.InfiniteGlide,
    CheatId.JumpHeight,
    CheatId.MovementSpeed,
    CheatId.CoinMultiplier,
    CheatId.InfiniteAirJumps,
    CheatId.NoClip,
    CheatId.CoinMagnet,
    CheatId.InfiniteTime,
    CheatId.TimerMultiplier,
    CheatId.OneHitKill
}), "display order: eleven conventional gameplay cheats");
Check(CheatCatalog.Ordered.Select(c => c.Label).SequenceEqual(new[]
{
    "Invincibility",
    "Infinite Glide",
    "Jump Height",
    "Movement Speed",
    "Coin Multiplier",
    "Infinite Air Jumps",
    "No Clip",
    "Coin Magnet",
    "Infinite Time",
    "Extra Time",
    "One Hit Kill"
}), "ordered labels match the eleven conventional gameplay cheats");
Check(CheatCatalog.StartupOrder.SequenceEqual(new[] { CheatId.UnlockAllLevels }),
    "startup-only order holds Unlock All Planets & Levels");
Same(CheatCatalog.All.Length, CheatCatalog.DisplayOrder.Length + CheatCatalog.StartupOrder.Length,
    "launcher has 12 total options: 1 startup-only + 11 gameplay cheats");
var unlockInfo = CheatCatalog.Get(CheatId.UnlockAllLevels);
Check(unlockInfo.StartupOnly, "Unlock All is startup-only");
Same("Temporarily unlock all available planets and levels without modifying your save game. Only applies during gameplay while enabled.",
    unlockInfo.Help, "Unlock All description");
Same("Requires restarting the game to apply changes.", unlockInfo.Note, "Unlock All restart note");
foreach (var id in CheatCatalog.DisplayOrder)
{
    Check(!CheatCatalog.Get(id).StartupOnly && string.IsNullOrEmpty(CheatCatalog.Get(id).Note),
        id + ": conventional cheat is not startup-only");
}

foreach (var info in CheatCatalog.All)
{
    int expectedOff = info.Id == CheatId.TimerMultiplier ? 1 : 0;
    string expectedSaved = info.Id == CheatId.TimerMultiplier ? "1" : "0";
    string expectedLabel = info.Id == CheatId.TimerMultiplier ? "1x - Normal Time" : "Off";
    Check(info.Choices.Length >= 2, info.Id + ": at least Off and one value");
    Same(expectedOff, info.Choices[0].Value, info.Id + ": first choice is default");
    Same(expectedSaved, info.Choices[0].Saved, info.Id + ": default saved value");
    Same(expectedLabel, info.Choices[0].Label, info.Id + ": default label");
    Check(info.EnvironmentVariable.StartsWith("ASTROHYBRID_CHEAT_", StringComparison.Ordinal),
        info.Id + ": environment variable");
    Check(!string.IsNullOrWhiteSpace(info.Key) && !string.IsNullOrWhiteSpace(info.Label) &&
          !string.IsNullOrWhiteSpace(info.Help), info.Id + ": text");
    Same(expectedOff, CheatCatalog.OffValue(info.Id), info.Id + ": default OffValue");
    Check(CheatCatalog.IsOff(info.Id, CheatCatalog.OffValue(info.Id)), info.Id + ": IsOff");
    Check(!CheatCatalog.IsListed(info.Id, 12345), info.Id + ": invalid value is not listed");
    Same(CheatCatalog.OffValue(info.Id), CheatCatalog.Sanitize(info.Id, 12345), info.Id + ": invalid sanitizes Off");
    Same(CheatCatalog.OffValue(info.Id), CheatCatalog.Sanitize(info.Id, -1), info.Id + ": negative sanitizes Off");
    int next = CheatCatalog.Next(info.Id, info.Choices[^1].Value);
    Same(info.Choices[0].Value, next, info.Id + ": next wraps to default");
    for (int i = 0; i < info.Choices.Length; i++)
    {
        Same(i, CheatCatalog.IndexOf(info.Id, info.Choices[i].Value), info.Id + ": index " + i);
        Same(info.Choices[i].Value, CheatCatalog.ValueAt(info.Id, i), info.Id + ": value " + i);
        Same(info.Choices[i].Label, CheatCatalog.Label(info.Id, info.Choices[i].Value), info.Id + ": label " + i);
    }
}

Check(CheatCatalog.Labels(CheatId.JumpHeight).SequenceEqual(new[] { "Off", "1.5x", "2x", "3x", "4x", "6x", "10x" }), "jump labels");
Check(CheatCatalog.Labels(CheatId.CoinMultiplier).SequenceEqual(new[] { "Off", "2x", "5x", "10x", "50x", "100x" }), "coin labels");
Check(CheatCatalog.Labels(CheatId.TimerMultiplier).SequenceEqual(new[] { "1x - Normal Time", "2x - Double Time", "5x - 5x More Time", "10x - 10x More Time" }), "extra time labels");
Same("Extra Time", CheatCatalog.Get(CheatId.TimerMultiplier).Label, "Extra Time label");
Same("cheatTimerMultiplier", CheatCatalog.Get(CheatId.TimerMultiplier).Key, "Extra Time key preserved");
Same("ASTROHYBRID_CHEAT_TIMER_MULTIPLIER", CheatCatalog.Get(CheatId.TimerMultiplier).EnvironmentVariable, "Extra Time env preserved");
Same("Get more time to complete speedrun challenges and rescue the Bots without rushing.",
    CheatCatalog.Get(CheatId.TimerMultiplier).Help, "Extra Time description");
Same("Take as long as you want to finish speedrun challenges. The timer and racing birds will stop, allowing you to finish with zero time on the clock.",
    CheatCatalog.Get(CheatId.InfiniteTime).Help, "Infinite Time description");
Same("Defeat enemies with a single hit. Bosses still require their normal weak points and battle stages.",
    CheatCatalog.Get(CheatId.OneHitKill).Help, "One Hit Kill description");
Same(CheatKind.Multiplier, CheatCatalog.Get(CheatId.TimerMultiplier).Kind, "TimerMultiplier kind");
Check(CheatCatalog.Labels(CheatId.InfiniteGlide).SequenceEqual(new[] { "Off", "On" }), "glide labels");
foreach (var id in new[] { CheatId.InfiniteAirJumps, CheatId.NoClip, CheatId.CoinMagnet, CheatId.UnlockAllLevels, CheatId.InfiniteTime, CheatId.OneHitKill })
{
    Check(CheatCatalog.Labels(id).SequenceEqual(new[] { "Off", "On" }), id + ": Off/On labels");
    Same(CheatKind.Toggle, CheatCatalog.Get(id).Kind, id + ": toggle");
}

uint all = (1u << CheatCatalog.All.Length) - 1u;
uint ppsa21564 = all & ~((1u << (int)CheatId.InfiniteTime) | (1u << (int)CheatId.TimerMultiplier) | (1u << (int)CheatId.OneHitKill));
Same(all, CheatCatalog.SupportedMask("PPSA21567", "01.019.000"), "01.019 supports every cheat");
Check(CheatCatalog.IsSupported(CheatId.NoClip, "PPSA21567", "01.019.000"), "No Clip is offered on 01.019");
Check(CheatCatalog.IsSupported(CheatId.NoClip, "PPSA21564", "01.007.000"), "No Clip is offered on 01.007");
Check(CheatCatalog.IsSupported(CheatId.InfiniteAirJumps, "PPSA21567", "01.019.000") &&
      CheatCatalog.IsSupported(CheatId.CoinMagnet, "PPSA21567", "01.019.000"), "air jumps and coin magnet on 01.019");
Check(CheatCatalog.IsSupported(CheatId.InfiniteTime, "PPSA21567", "01.019.000") &&
      CheatCatalog.IsSupported(CheatId.TimerMultiplier, "PPSA21567", "01.019.000") &&
      CheatCatalog.IsSupported(CheatId.OneHitKill, "PPSA21567", "01.019.000"), "timer and one-hit-kill on 01.019");
Check(!CheatCatalog.IsSupported(CheatId.InfiniteTime, "PPSA21564", "01.007.000") &&
      !CheatCatalog.IsSupported(CheatId.TimerMultiplier, "PPSA21564", "01.007.000") &&
      !CheatCatalog.IsSupported(CheatId.OneHitKill, "PPSA21564", "01.007.000"), "timer and one-hit-kill unavailable on 01.007");
Check(CheatCatalog.IsSupported(CheatId.CoinMagnet, "PPSA21564", "01.007.000"), "coin magnet is offered on 01.007");
Same(ppsa21564, CheatCatalog.SupportedMask("PPSA21564", "01.007.000"), "01.007 supports its nine verified cheats");
Same(ppsa21564, CheatCatalog.SupportedMask("ppsa21564", "01.007.000"), "the title ID is matched without case");
Same(0u, CheatCatalog.SupportedMask("UNKNOWN", "01.019.000"), "unknown title unavailable");
Same(0u, CheatCatalog.SupportedMask("PPSA21567", "01.007.000"), "wrong version unavailable");
Same(0u, CheatCatalog.SupportedMask("PPSA21564", "01.019.000"), "a version without its own profile is unavailable");
Same(0u, CheatCatalog.SupportedMask("PPSA21567", "01.018.000"), "01.018 has no profile");
Same(0u, CheatCatalog.SupportedMask(null, null), "no build named, nothing claimed");
Check(CheatCatalog.IsSupported(CheatId.JumpHeight, "PPSA21567", "01.019.000"), "jump supported on 01.019");
Check(CheatCatalog.IsSupported(CheatId.JumpHeight, "PPSA21564", "01.007.000"), "jump supported on 01.007");
Check(CheatCatalog.UnavailableReason("PPSA21567").Contains("PPSA21564 01.007.000"), "a known title on another version names both builds");
Same("Not available in this build.", CheatCatalog.UnavailableReason("UNKNOWN"), "an unknown title gets the plain reason");

var jsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
var oldFile = JsonSerializer.Deserialize<AstroHybrid.App.Models.AppSettings>("{}", jsonOptions)!;
Same(0, oldFile.CheatJumpHeight, "old file jump default");
Same(0, oldFile.CheatInfiniteGlide, "old file glide default");
Same(0, oldFile.CheatInfiniteHealth, "old file health default");
Same(0, oldFile.CheatMovementSpeed, "old file speed default");
Same(0, oldFile.CheatCoinMultiplier, "old file coin default");
Same(0, oldFile.CheatInfiniteAirJumps, "old file air jumps default");
Same(0, oldFile.CheatNoClip, "old file no clip default");
Same(0, oldFile.CheatCoinMagnet, "old file coin magnet default");
Same(0, oldFile.CheatUnlockAllLevels, "old file unlock all levels default");
Same(0, oldFile.CheatInfiniteTime, "old file infinite time default");
Same(1, oldFile.CheatTimerMultiplier, "old file timer multiplier default");
Same(0, oldFile.CheatOneHitKill, "old file one hit kill default");
var fiveCheatFile = JsonSerializer.Deserialize<AstroHybrid.App.Models.AppSettings>(
    "{\"cheatJumpHeight\":20,\"cheatCoinMultiplier\":10}", jsonOptions)!;
fiveCheatFile.Sanitize();
Same(20, fiveCheatFile.CheatJumpHeight, "a settings file from before the new cheats keeps its values");
Check(fiveCheatFile.CheatInfiniteAirJumps == 0 && fiveCheatFile.CheatNoClip == 0 && fiveCheatFile.CheatCoinMagnet == 0 &&
      fiveCheatFile.CheatUnlockAllLevels == 0 && fiveCheatFile.CheatInfiniteTime == 0 &&
      fiveCheatFile.CheatTimerMultiplier == 1 && fiveCheatFile.CheatOneHitKill == 0,
    "a settings file from before the new cheats starts them at their defaults");

var invalid = JsonSerializer.Deserialize<AstroHybrid.App.Models.AppSettings>(
    "{\"cheatJumpHeight\":999,\"cheatInfiniteGlide\":7,\"cheatInfiniteHealth\":-4," +
    "\"cheatMovementSpeed\":31,\"cheatCoinMultiplier\":101,\"cheatInfiniteAirJumps\":2," +
    "\"cheatNoClip\":-1,\"cheatCoinMagnet\":5,\"cheatUnlockAllLevels\":3," +
    "\"cheatInfiniteTime\":2,\"cheatTimerMultiplier\":3,\"cheatOneHitKill\":9}", jsonOptions)!;
invalid.Sanitize();
Same(0, invalid.CheatJumpHeight, "invalid jump sanitized");
Same(0, invalid.CheatInfiniteGlide, "invalid glide sanitized");
Same(0, invalid.CheatInfiniteHealth, "invalid health sanitized");
Same(0, invalid.CheatMovementSpeed, "invalid speed sanitized");
Same(0, invalid.CheatCoinMultiplier, "invalid coin sanitized");
Same(0, invalid.CheatInfiniteAirJumps, "invalid air jumps sanitized");
Same(0, invalid.CheatNoClip, "invalid no clip sanitized");
Same(0, invalid.CheatCoinMagnet, "invalid coin magnet sanitized");
Same(0, invalid.CheatUnlockAllLevels, "invalid unlock all levels sanitized");
Same(0, invalid.CheatInfiniteTime, "invalid infinite time sanitized");
Same(1, invalid.CheatTimerMultiplier, "invalid timer multiplier sanitized to 1x");
Same(0, invalid.CheatOneHitKill, "invalid one hit kill sanitized");

var valid = new AstroHybrid.App.Models.AppSettings
{
    CheatJumpHeight = 20,
    CheatInfiniteGlide = 1,
    CheatInfiniteHealth = 1,
    CheatMovementSpeed = 30,
    CheatCoinMultiplier = 50,
    CheatInfiniteAirJumps = 1,
    CheatCoinMagnet = 1,
    CheatUnlockAllLevels = 1,
    CheatInfiniteTime = 1,
    CheatTimerMultiplier = 5,
    CheatOneHitKill = 1
};
valid.Sanitize();
Same(20, valid.CheatJumpHeight, "valid jump kept");
Same(1, valid.CheatInfiniteGlide, "valid glide kept");
Same(1, valid.CheatInfiniteHealth, "valid health kept");
Same(30, valid.CheatMovementSpeed, "valid speed kept");
Same(50, valid.CheatCoinMultiplier, "valid coin kept");
Same(1, valid.CheatInfiniteAirJumps, "valid air jumps kept");
Same(1, valid.CheatCoinMagnet, "valid coin magnet kept");
Same(1, valid.CheatUnlockAllLevels, "valid unlock all levels kept");
Same(1, valid.CheatInfiniteTime, "valid infinite time kept");
Same(5, valid.CheatTimerMultiplier, "valid timer multiplier kept");
Same(1, valid.CheatOneHitKill, "valid one hit kill kept");

string roundTripJson = JsonSerializer.Serialize(valid, new JsonSerializerOptions { WriteIndented = true });
var roundTrip = JsonSerializer.Deserialize<AstroHybrid.App.Models.AppSettings>(roundTripJson, jsonOptions)!;
roundTrip.Sanitize();
Same(valid.CheatJumpHeight, roundTrip.CheatJumpHeight, "round-trip jump");
Same(valid.CheatInfiniteGlide, roundTrip.CheatInfiniteGlide, "round-trip glide");
Same(valid.CheatInfiniteHealth, roundTrip.CheatInfiniteHealth, "round-trip health");
Same(valid.CheatMovementSpeed, roundTrip.CheatMovementSpeed, "round-trip speed");
Same(valid.CheatCoinMultiplier, roundTrip.CheatCoinMultiplier, "round-trip coin");
Same(valid.CheatInfiniteAirJumps, roundTrip.CheatInfiniteAirJumps, "round-trip air jumps");
Same(valid.CheatCoinMagnet, roundTrip.CheatCoinMagnet, "round-trip coin magnet");
Same(valid.CheatUnlockAllLevels, roundTrip.CheatUnlockAllLevels, "round-trip unlock all levels");
Same(valid.CheatInfiniteTime, roundTrip.CheatInfiniteTime, "round-trip infinite time");
Same(valid.CheatTimerMultiplier, roundTrip.CheatTimerMultiplier, "round-trip timer multiplier");
Same(valid.CheatOneHitKill, roundTrip.CheatOneHitKill, "round-trip one hit kill");

// Reset All returns every row to Off; the JSON names are the contract with the native header.
string resetJson = JsonSerializer.Serialize(new AstroHybrid.App.Models.AppSettings());
foreach (var info in CheatCatalog.All)
{
    Check(resetJson.Contains("\"" + info.Key + "\"", StringComparison.Ordinal), info.Key + ": saved in JSON");
}

// Each launcher option reads and writes only its own saved key, whatever its position.
foreach (var id in CheatCatalog.All.Select(c => c.Id))
{
    var info = CheatCatalog.Get(id);
    var single = new AstroHybrid.App.Models.AppSettings();
    int value = info.Choices[^1].Value;
    single.SetCheat(id, value);
    Same(value, single.GetCheat(id), info.Label + ": row reads back its value");
    using var saved = JsonDocument.Parse(JsonSerializer.Serialize(single));
    foreach (var other in CheatCatalog.All)
    {
        int expected = other.Id == id ? value : CheatCatalog.OffValue(other.Id);
        Same(expected, saved.RootElement.GetProperty(other.Key).GetInt32(), info.Label + " row -> " + other.Key);
    }
}

// The launcher's Reset All Cheats sets every saved key Off.
var launcherReset = new AstroHybrid.App.Models.AppSettings
{
    CheatJumpHeight = 100, CheatInfiniteGlide = 1, CheatInfiniteHealth = 1, CheatMovementSpeed = 40, CheatCoinMultiplier = 100,
    CheatInfiniteAirJumps = 1, CheatNoClip = 1, CheatCoinMagnet = 1, CheatUnlockAllLevels = 1,
    CheatInfiniteTime = 1, CheatTimerMultiplier = 10, CheatOneHitKill = 1
};
foreach (var info in CheatCatalog.All) launcherReset.SetCheat(info.Id, CheatCatalog.OffValue(info.Id));
foreach (var info in CheatCatalog.All)
{
    Check(CheatCatalog.IsOff(info.Id, launcherReset.GetCheat(info.Id)), info.Key + ": launcher reset turns it Off");
}

// Static layout, navigation, tab order and recomplauncher.json checks.
string? repoRoot = Directory.GetCurrentDirectory();
while (repoRoot != null && !File.Exists(Path.Combine(repoRoot, "recomplauncher.json")))
{
    repoRoot = Directory.GetParent(repoRoot)?.FullName;
}
Check(repoRoot != null, "located repository root for static launcher checks");
if (repoRoot != null)
{
    string wpfXaml = File.ReadAllText(Path.Combine(repoRoot, "AstroHybrid.App", "Views", "CheatsSettingsView.xaml"));
    int wpfIntro = wpfXaml.IndexOf("Text=\"Cheats\"", StringComparison.Ordinal);
    int wpfUnlock = wpfXaml.IndexOf("UnlockAll.Label", StringComparison.Ordinal);
    int wpfRows = wpfXaml.IndexOf("ItemsSource=\"{Binding Rows}\"", StringComparison.Ordinal);
    Check(wpfIntro >= 0 && wpfUnlock > wpfIntro && wpfRows > wpfUnlock,
        "WPF CheatsSettingsView places Unlock All block below intro and above conventional cheats");
    Check(wpfXaml.Contains("UnlockAll.Note", StringComparison.Ordinal) &&
          wpfXaml.Contains("HorizontalScrollBarVisibility=\"Disabled\"", StringComparison.Ordinal) &&
          wpfXaml.Contains("MinWidth=\"120\" MaxWidth=\"180\"", StringComparison.Ordinal),
        "WPF CheatsSettingsView preserves wrapping, scroll and combobox width constraints");

    string avaloniaAxaml = File.ReadAllText(Path.Combine(repoRoot, "AstroHybrid.App.Avalonia", "Views", "CheatsView.axaml"));
    int avIntro = avaloniaAxaml.IndexOf("Text=\"Cheats\"", StringComparison.Ordinal);
    int avUnlock = avaloniaAxaml.IndexOf("x:Name=\"UnlockAllPanel\"", StringComparison.Ordinal);
    int avRows = avaloniaAxaml.IndexOf("x:Name=\"RowsPanel\"", StringComparison.Ordinal);
    Check(avIntro >= 0 && avUnlock > avIntro && avRows > avUnlock,
        "Avalonia CheatsView places Unlock All block below intro and above conventional cheats");
    Check(avaloniaAxaml.Contains("HorizontalScrollBarVisibility=\"Disabled\"", StringComparison.Ordinal),
        "Avalonia CheatsView disables horizontal scrollbar for DPI scaling");

    using var recompDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(repoRoot, "recomplauncher.json")));
    var unlockEntry = recompDoc.RootElement.GetProperty("settings").EnumerateArray()
        .First(e => e.GetProperty("id").GetString() == "cheat-unlock-all-levels");
    string recompHelp = unlockEntry.GetProperty("help").GetString() ?? "";
    Check(recompHelp.Contains("Requires restarting the game to apply changes.", StringComparison.Ordinal) &&
          !recompHelp.Contains("F10", StringComparison.Ordinal),
        "recomplauncher.json describes Unlock All as startup-only without F10");
    var extraTimeEntry = recompDoc.RootElement.GetProperty("settings").EnumerateArray()
        .First(e => e.GetProperty("id").GetString() == "cheat-timer-multiplier");
    Same("Extra Time", extraTimeEntry.GetProperty("label").GetString(), "recomplauncher.json Extra Time label");
    Check(extraTimeEntry.GetProperty("choices").EnumerateArray().Select(c => c.GetProperty("label").GetString()).SequenceEqual(
        new[] { "1x - Normal Time", "2x - Double Time", "5x - 5x More Time", "10x - 10x More Time" }),
        "recomplauncher.json Extra Time choice labels");
}

foreach (var info in CheatCatalog.All)
{
    string choices = string.Join(";", info.Choices.Select(c => $"{c.Value}:{c.Saved}:{c.Label}"));
    Console.WriteLine($"PARITY|{(int)info.Id}|{info.Key}|{info.Label}|{info.EnvironmentVariable}|{choices}");
}

Console.WriteLine(failures == 0 ? "Launcher cheat tests passed" : $"{failures} launcher cheat test(s) failed");
return failures == 0 ? 0 : 1;
