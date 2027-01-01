using System;
using System.Collections.Generic;
using System.Linq;

namespace AstroHybrid.App.Models
{
    public enum CheatKind
    {
        Toggle,
        Multiplier
    }

    public enum CheatId
    {
        JumpHeight,
        InfiniteGlide,
        InfiniteHealth,
        MovementSpeed,
        CoinMultiplier,
        InfiniteAirJumps,
        NoClip,
        CoinMagnet,
        UnlockAllLevels,
        InfiniteTime,
        TimerMultiplier,
        OneHitKill
    }

    public sealed class CheatChoice
    {
        public CheatChoice(int value, string saved, string label)
        {
            Value = value;
            Saved = saved;
            Label = label;
        }

        public int Value { get; }
        public string Saved { get; }
        public string Label { get; }
    }

    public sealed class CheatDefinition
    {
        public CheatDefinition(CheatId id, string key, string label, string help, CheatKind kind,
            CheatChoice[] choices, string environmentVariable, bool startupOnly = false, string note = "")
        {
            Id = id;
            Key = key;
            Label = label;
            Help = help;
            Kind = kind;
            Choices = choices;
            EnvironmentVariable = environmentVariable;
            StartupOnly = startupOnly;
            Note = note;
        }

        public CheatId Id { get; }
        public string Key { get; }
        public string Label { get; }
        public string Help { get; }
        public CheatKind Kind { get; }
        public CheatChoice[] Choices { get; }
        public string EnvironmentVariable { get; }
        public bool StartupOnly { get; }
        public string Note { get; }
    }

    // The launcher-side copy of the native registry in Source/hybrid/cheats/astro_cheats.h.
    // Tests/cheats compare the labels, values and keys in both files.
    public static class CheatCatalog
    {
        public const int MaxCoins = 99999;
        public const string MenuKey = "F10";

        public static readonly CheatDefinition[] All =
        {
            new CheatDefinition(CheatId.JumpHeight, "cheatJumpHeight", "Jump Height",
                "Jump higher. Gravity stays the same, so 2x reaches about twice the normal height.",
                CheatKind.Multiplier,
                new[]
                {
                    new CheatChoice(0, "0", "Off"),
                    new CheatChoice(15, "1.5", "1.5x"),
                    new CheatChoice(20, "2", "2x"),
                    new CheatChoice(30, "3", "3x"),
                    new CheatChoice(40, "4", "4x"),
                    new CheatChoice(60, "6", "6x"),
                    new CheatChoice(100, "10", "10x")
                },
                "ASTROHYBRID_CHEAT_JUMP_HEIGHT"),
            new CheatDefinition(CheatId.InfiniteGlide, "cheatInfiniteGlide", "Infinite Glide",
                "Keep hovering or gliding while the button is held. Releasing it still drops Astro.",
                CheatKind.Toggle,
                new[]
                {
                    new CheatChoice(0, "0", "Off"),
                    new CheatChoice(1, "1", "On")
                },
                "ASTROHYBRID_CHEAT_INFINITE_GLIDE"),
            new CheatDefinition(CheatId.InfiniteHealth, "cheatInfiniteHealth", "Invincibility",
                "Become invulnerable to normal enemy damage.",
                CheatKind.Toggle,
                new[]
                {
                    new CheatChoice(0, "0", "Off"),
                    new CheatChoice(1, "1", "On")
                },
                "ASTROHYBRID_CHEAT_INFINITE_HEALTH"),
            new CheatDefinition(CheatId.MovementSpeed, "cheatMovementSpeed", "Movement Speed",
                "Move faster on the ground and in the air. Vertical speed, gravity and enemies are unchanged.",
                CheatKind.Multiplier,
                new[]
                {
                    new CheatChoice(0, "0", "Off"),
                    new CheatChoice(15, "1.5", "1.5x"),
                    new CheatChoice(20, "2", "2x"),
                    new CheatChoice(30, "3", "3x"),
                    new CheatChoice(40, "4", "4x")
                },
                "ASTROHYBRID_CHEAT_MOVEMENT_SPEED"),
            new CheatDefinition(CheatId.CoinMultiplier, "cheatCoinMultiplier", "Coin Multiplier",
                "Multiply coins gained from legitimate pickups. Existing balances, spending and saves are untouched.",
                CheatKind.Multiplier,
                new[]
                {
                    new CheatChoice(0, "0", "Off"),
                    new CheatChoice(2, "2", "2x"),
                    new CheatChoice(5, "5", "5x"),
                    new CheatChoice(10, "10", "10x"),
                    new CheatChoice(50, "50", "50x"),
                    new CheatChoice(100, "100", "100x")
                },
                "ASTROHYBRID_CHEAT_COIN_MULTIPLIER"),
            new CheatDefinition(CheatId.InfiniteAirJumps, "cheatInfiniteAirJumps", "Infinite Air Jumps",
                "Jump again in mid-air with every new press. Keep holding the button to hover or glide as usual.",
                CheatKind.Toggle,
                new[]
                {
                    new CheatChoice(0, "0", "Off"),
                    new CheatChoice(1, "1", "On")
                },
                "ASTROHYBRID_CHEAT_INFINITE_AIR_JUMPS"),
            new CheatDefinition(CheatId.NoClip, "cheatNoClip", "No Clip",
                "Walk through walls, closed doors and side obstacles. Floors, slopes, gravity and jumps stay normal; Off restores the game's collision.",
                CheatKind.Toggle,
                new[]
                {
                    new CheatChoice(0, "0", "Off"),
                    new CheatChoice(1, "1", "On")
                },
                "ASTROHYBRID_CHEAT_NO_CLIP"),
            new CheatDefinition(CheatId.CoinMagnet, "cheatCoinMagnet", "Coin Magnet",
                "Nearby coins fly to Astro and are collected by the game's own pickup. Each coin still counts once.",
                CheatKind.Toggle,
                new[]
                {
                    new CheatChoice(0, "0", "Off"),
                    new CheatChoice(1, "1", "On")
                },
                "ASTROHYBRID_CHEAT_COIN_MAGNET"),
            new CheatDefinition(CheatId.UnlockAllLevels, "cheatUnlockAllLevels", "Unlock All Planets & Levels",
                "Temporarily unlock all available planets and levels without modifying your save game. Only applies during gameplay while enabled.",
                CheatKind.Toggle,
                new[]
                {
                    new CheatChoice(0, "0", "Off"),
                    new CheatChoice(1, "1", "On")
                },
                "ASTROHYBRID_CHEAT_UNLOCK_ALL_LEVELS",
                startupOnly: true,
                note: "Requires restarting the game to apply changes."),
            new CheatDefinition(CheatId.InfiniteTime, "cheatInfiniteTime", "Infinite Time",
                "Take as long as you want to finish speedrun challenges. The timer and racing birds will stop, allowing you to finish with zero time on the clock.",
                CheatKind.Toggle,
                new[]
                {
                    new CheatChoice(0, "0", "Off"),
                    new CheatChoice(1, "1", "On")
                },
                "ASTROHYBRID_CHEAT_INFINITE_TIME"),
            new CheatDefinition(CheatId.TimerMultiplier, "cheatTimerMultiplier", "Extra Time",
                "Get more time to complete speedrun challenges and rescue the Bots without rushing.",
                CheatKind.Multiplier,
                new[]
                {
                    new CheatChoice(1, "1", "1x - Normal Time"),
                    new CheatChoice(2, "2", "2x - Double Time"),
                    new CheatChoice(5, "5", "5x - 5x More Time"),
                    new CheatChoice(10, "10", "10x - 10x More Time")
                },
                "ASTROHYBRID_CHEAT_TIMER_MULTIPLIER"),
            new CheatDefinition(CheatId.OneHitKill, "cheatOneHitKill", "One Hit Kill",
                "Defeat enemies with a single hit. Bosses still require their normal weak points and battle stages.",
                CheatKind.Toggle,
                new[]
                {
                    new CheatChoice(0, "0", "Off"),
                    new CheatChoice(1, "1", "On")
                },
                "ASTROHYBRID_CHEAT_ONE_HIT_KILL")
        };

        public static readonly CheatId[] DisplayOrder =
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
        };

        public static readonly CheatId[] StartupOrder =
        {
            CheatId.UnlockAllLevels
        };

        public static IEnumerable<CheatDefinition> Ordered => DisplayOrder.Select(Get);
        public static IEnumerable<CheatDefinition> StartupOrdered => StartupOrder.Select(Get);

        public static CheatDefinition Get(CheatId id) => All[(int)id];

        public static int OffValue(CheatId id) => Get(id).Choices[0].Value;

        public static bool IsListed(CheatId id, int value)
        {
            foreach (var choice in Get(id).Choices)
            {
                if (choice.Value == value) return true;
            }
            return false;
        }

        public static int Sanitize(CheatId id, int value) => IsListed(id, value) ? value : OffValue(id);

        public static int Next(CheatId id, int value)
        {
            var choices = Get(id).Choices;
            int index = Array.FindIndex(choices, c => c.Value == value);
            if (index < 0) index = 0;
            return choices[(index + 1) % choices.Length].Value;
        }

        public static string Label(CheatId id, int value)
        {
            var choices = Get(id).Choices;
            foreach (var choice in choices)
            {
                if (choice.Value == value) return choice.Label;
            }
            return choices[0].Label;
        }

        public static string SavedText(CheatId id, int value)
        {
            var choices = Get(id).Choices;
            foreach (var choice in choices)
            {
                if (choice.Value == value) return choice.Saved;
            }
            return choices[0].Saved;
        }

        public static bool IsOff(CheatId id, int value) => Sanitize(id, value) == OffValue(id);

        public static string[] Labels(CheatId id) => Get(id).Choices.Select(c => c.Label).ToArray();

        public static int IndexOf(CheatId id, int value)
        {
            var choices = Get(id).Choices;
            for (int i = 0; i < choices.Length; i++)
            {
                if (choices[i].Value == value) return i;
            }
            return 0;
        }

        public static int ValueAt(CheatId id, int index)
        {
            var choices = Get(id).Choices;
            return index >= 0 && index < choices.Length ? choices[index].Value : OffValue(id);
        }

        private static uint Bit(CheatId id) => 1u << (int)id;
        private static readonly uint AllCheatsMask = (1u << All.Length) - 1u;
        private static readonly uint Ppsa21564Mask =
            AllCheatsMask & ~(Bit(CheatId.InfiniteTime) | Bit(CheatId.TimerMultiplier) | Bit(CheatId.OneHitKill));

        // The builds the native runtime has a verified profile for (astro_cheats.h kBuilds); the runtime
        // still checks the executable itself at launch.
        private static readonly (string TitleId, string VersionPrefix, uint Mask)[] Builds =
        {
            ("PPSA21567", "01.019", AllCheatsMask),
            ("PPSA21564", "01.007", Ppsa21564Mask),
        };

        public static uint SupportedMask(string? titleId, string? version)
        {
            foreach (var (title, prefix, mask) in Builds)
            {
                if (string.Equals(titleId, title, StringComparison.OrdinalIgnoreCase) &&
                    (version ?? "").StartsWith(prefix, StringComparison.Ordinal))
                {
                    return mask;
                }
            }
            return 0;
        }

        public static string UnavailableReason(string? titleId) =>
            Builds.Any(b => string.Equals(titleId, b.TitleId, StringComparison.OrdinalIgnoreCase))
                ? "Not verified for this game version. Cheats support PPSA21567 01.019.000 and PPSA21564 01.007.000."
                : "Not available in this build.";

        public static bool IsSupported(CheatId id, string? titleId, string? version) =>
            (SupportedMask(titleId, version) & (1u << (int)id)) != 0;
    }
}
