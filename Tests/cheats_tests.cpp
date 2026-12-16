#include "hybrid/cheats/astro_cheat_menu_logic.h"
#include "hybrid/cheats/astro_cheats.h"
#include "hybrid/cheats/astro_param_tree.h"
#include "fake_game.h"
#include "fake_image.h"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <fstream>
#include <initializer_list>
#include <limits>
#include <span>
#include <string>
#include <string_view>
#include <tuple>
#include <type_traits>
#include <vector>

using namespace astro::cheats;
namespace menu = astro::cheats::menu;

namespace {

int g_failures = 0;

void Check(bool condition, const char* name) {
    if (!condition) {
        std::fprintf(stderr, "FAIL: %s\n", name);
        ++g_failures;
    }
}

template <typename T>
void Same(T expected, T actual, const char* name) {
    if (expected != actual) {
        if constexpr (std::is_arithmetic_v<T>) {
            std::fprintf(stderr, "FAIL: %s (expected %lld, got %lld)\n", name,
                         static_cast<long long>(expected), static_cast<long long>(actual));
        } else {
            std::fprintf(stderr, "FAIL: %s (text mismatch)\n", name);
        }
        ++g_failures;
    }
}

void TestRegistry() {
    Check(std::size(kCheats) == kCheatCount, "registry count");
    Check(CheatsInOrder(), "registry order");
    Check(Info(Cheat::JumpHeight).cheat == Cheat::JumpHeight, "jump lookup");
    Check(Info(Cheat::CoinMultiplier).cheat == Cheat::CoinMultiplier, "coin lookup");
    for (const CheatInfo& info : kCheats) {
        const int expected_off = info.cheat == Cheat::TimerMultiplier ? 1 : 0;
        const std::string_view expected_saved = info.cheat == Cheat::TimerMultiplier ? "1" : "0";
        const std::string_view expected_label = info.cheat == Cheat::TimerMultiplier ? "1x - Normal Time" : "Off";
        Check(info.choices.size() >= 2, "at least Off and one value");
        Same(expected_off, info.choices[0].value, "first choice default");
        Same(expected_saved, std::string_view(info.choices[0].saved), "default saved");
        Same(expected_label, std::string_view(info.choices[0].label), "default label");
        Check(std::string_view(info.environment).starts_with("ASTROHYBRID_CHEAT_"), "env name");
        Check(std::string_view(info.key).size() > 0, "key");
        Check(std::string_view(info.label).size() > 0, "label");
        Check(std::string_view(info.help).size() > 0, "help");
        Same(expected_off, OffValue(info.cheat), "default OffValue");
        Check(IsOff(info.cheat, expected_off), "IsOff");
        Check(!IsListed(info.cheat, 12345), "invalid not listed");
        Same(expected_off, Listed(info.cheat, 12345), "invalid listed as default");
        Same(expected_off, ValueFromSaved(info.cheat, "12345"), "invalid saved as default");
        Same(info.choices[0].value, NextValue(info.cheat, info.choices[info.choices.size() - 1].value, 0),
             "next wraps");
        for (size_t i = 0; i < info.choices.size(); ++i) {
            Same(static_cast<int>(i), ChoiceIndex(info.cheat, info.choices[i].value), "choice index");
            Same(info.choices[i].value, Listed(info.cheat, info.choices[i].value), "listed value");
            Same(std::string_view(info.choices[i].label),
                 std::string_view(Label(info.cheat, info.choices[i].value)), "label text");
            Same(std::string_view(info.choices[i].saved),
                 std::string_view(SavedText(info.cheat, info.choices[i].value)), "saved text");
        }
    }
    Same(std::string_view("Invincibility"), std::string_view(Info(Cheat::InfiniteHealth).label), "Invincibility label");
    Same(std::string_view("cheatInfiniteHealth"), std::string_view(Info(Cheat::InfiniteHealth).key), "Invincibility key preserved");
    Same(std::string_view("ASTROHYBRID_CHEAT_INFINITE_HEALTH"), std::string_view(Info(Cheat::InfiniteHealth).environment),
         "Invincibility env preserved");
    Check(CheatAtRow(0) == Cheat::InfiniteHealth && CheatAtRow(1) == Cheat::InfiniteGlide &&
              CheatAtRow(2) == Cheat::JumpHeight && CheatAtRow(3) == Cheat::MovementSpeed &&
              CheatAtRow(4) == Cheat::CoinMultiplier && CheatAtRow(5) == Cheat::InfiniteAirJumps &&
              CheatAtRow(6) == Cheat::NoClip && CheatAtRow(7) == Cheat::CoinMagnet &&
              CheatAtRow(8) == Cheat::InfiniteTime && CheatAtRow(9) == Cheat::TimerMultiplier &&
              CheatAtRow(10) == Cheat::OneHitKill,
          "F10 display order: eleven conventional gameplay cheats");
    Same(size_t{12}, kCheatCount, "twelve cheats in the registry");
    Same(size_t{11}, kMenuCheatCount, "eleven cheats in the F10 menu");
    Same(size_t{11}, menu::kRowCount, "eleven F10 menu rows");
    Same(uint32_t{0xfff}, kAllCheats, "the full mask has twelve bits");
    Same(uint32_t{0xeff}, kMenuCheats, "the F10 menu mask has eleven bits");
    Same(uint32_t{0x100}, Bit(Cheat::UnlockAllLevels), "Unlock All takes bit 8; the first eight keep theirs");
    Check(IsStartupOnly(Cheat::UnlockAllLevels), "Unlock All is startup-only");
    for (Cheat cheat : kDisplayOrder) Check(!IsStartupOnly(cheat) && cheat != Cheat::UnlockAllLevels, "F10 menu excludes Unlock All");
    Same(std::string_view("Unlock All Planets & Levels"), std::string_view(Info(Cheat::UnlockAllLevels).label), "Unlock All label");
    Same(std::string_view("cheatUnlockAllLevels"), std::string_view(Info(Cheat::UnlockAllLevels).key), "Unlock All key");
    Same(std::string_view("ASTROHYBRID_CHEAT_UNLOCK_ALL_LEVELS"), std::string_view(Info(Cheat::UnlockAllLevels).environment),
         "Unlock All env");
    Check(IsToggle(Cheat::UnlockAllLevels), "Unlock All is Off/On");
    Same(1, ValueFromSaved(Cheat::UnlockAllLevels, "1"), "Unlock All saved on");
    Same(0, ValueFromSaved(Cheat::UnlockAllLevels, "2"), "Unlock All saved invalid is Off");
    Same(340.0f, menu::kMenuWidth, "F10 menu width is restored to 340px");
    size_t longest = 0;
    for (Cheat cheat : kDisplayOrder) longest = std::max(longest, std::string_view(Info(cheat).label).size());
    Check((static_cast<float>(longest + std::string_view(kUnavailable).size()) + 4.0f) * 8.6f + 20.0f <= menu::kMenuWidth,
          "the longest F10 label fits beside its value in the 340px menu");
    Same(1, ValueFromSaved(Cheat::InfiniteGlide, "1"), "glide saved on");
    Same(1, ValueFromSaved(Cheat::InfiniteGlide, "true"), "glide saved true");
    Same(0, ValueFromSaved(Cheat::InfiniteGlide, "yes?"), "glide saved invalid");
    Same(15, ValueFromSaved(Cheat::JumpHeight, "1.5"), "jump saved 1.5");
    Same(20, ValueFromSaved(Cheat::MovementSpeed, "2"), "speed saved 2");
}

void TestJumpChoices() {
    const std::array<int, 7> expected = {0, 15, 20, 30, 40, 60, 100};
    const auto choices = Info(Cheat::JumpHeight).choices;
    Same(expected.size(), choices.size(), "jump has seven choices");
    for (size_t i = 0; i < expected.size() && i < choices.size(); ++i) Same(expected[i], choices[i].value, "jump choice value");
    Same(std::string_view("6"), std::string_view(SavedText(Cheat::JumpHeight, 60)), "jump 6x saved text");
    Same(std::string_view("10x"), std::string_view(Label(Cheat::JumpHeight, 100)), "jump 10x label");
    Same(100, ValueFromSaved(Cheat::JumpHeight, "10"), "jump 10 loads as 10x");
    Same(0, Listed(Cheat::JumpHeight, 50), "an unlisted jump value is Off");
    Same(5, static_cast<int>(Info(Cheat::MovementSpeed).choices.size()), "speed keeps five choices");
    Session session;
    Same(60, session.Change(Cheat::JumpHeight, 40, 1), "right from 4x is 6x");
    Same(100, session.Change(Cheat::JumpHeight, 40, 1), "right from 6x is 10x");
    Same(100, session.Change(Cheat::JumpHeight, 40, 1), "right stops at 10x");
    Same(0, session.Change(Cheat::JumpHeight, 40, 0), "confirm wraps 10x to Off");
}

void TestSession() {
    Session session;
    Same(20, session.Effective(Cheat::JumpHeight, 20), "session follows saved");
    Check(!session.Overridden(Cheat::JumpHeight), "not overridden");
    Same(30, session.Change(Cheat::JumpHeight, 20, 1), "change to 3x");
    Same(30, session.Effective(Cheat::JumpHeight, 20), "effective override");
    Check(session.Overridden(Cheat::JumpHeight), "overridden");
    Same(20, session.Change(Cheat::JumpHeight, 20, -1), "change back");
    Check(!session.Overridden(Cheat::JumpHeight), "follows saved again");
    Same(1, session.Change(Cheat::InfiniteGlide, 0, 0), "toggle on");
    session.Reset();
    Same(0, session.Effective(Cheat::InfiniteGlide, 0), "reset follows saved");
    Check(!session.Overridden(Cheat::InfiniteGlide), "reset clears override");
    session.Set(Cheat::CoinMultiplier, 10, 50);
    Same(50, session.Effective(Cheat::CoinMultiplier, 10), "explicit session value");
    Same(0, session.Change(Cheat::UnlockAllLevels, 0, 0), "startup-only Unlock ignores Change from Off");
    Same(0, session.Effective(Cheat::UnlockAllLevels, 0), "startup-only Unlock stays Off");
    Check(!session.Overridden(Cheat::UnlockAllLevels), "startup-only Unlock is never overridden");
    session.Set(Cheat::UnlockAllLevels, 0, 1);
    Same(0, session.Effective(Cheat::UnlockAllLevels, 0), "startup-only Unlock ignores Set to On");
    Same(1, session.Change(Cheat::UnlockAllLevels, 1, 0), "startup-only Unlock ignores Change from On");
    session.Set(Cheat::UnlockAllLevels, 1, 0);
    Same(1, session.Effective(Cheat::UnlockAllLevels, 1), "startup-only Unlock ignores Set to Off");
}

void TestGating() {
    const uint32_t supported = Bit(Cheat::JumpHeight) | Bit(Cheat::MovementSpeed);
    Same(20, GatedValue(Cheat::JumpHeight, 20, false, supported), "gated supported");
    Same(0, GatedValue(Cheat::JumpHeight, 20, false, 0), "gated unsupported");
    Same(0, GatedValue(Cheat::JumpHeight, 20, true, supported), "gated online");
    Same(40, GatedValue(Cheat::MovementSpeed, 40, false, supported), "gated speed");
    Same(0, GatedValue(Cheat::CoinMultiplier, 10, false, supported), "gated coin unsupported");
}

void TestMath() {
    Same(15, static_cast<int>(std::lround(SpeedMultiplier(15) * 10.0f)), "speed 1.5x");
    Same(40, static_cast<int>(std::lround(SpeedMultiplier(40) * 10.0f)), "speed 4x");
    Check(std::fabs(JumpVelocityScale(20) - 1.41421356f) < 0.0001f, "jump velocity sqrt(2)");
    Check(std::fabs(JumpVelocityScale(40) - 2.0f) < 0.0001f, "jump velocity sqrt(4)");
    Check(std::fabs(JumpVelocityScale(60) - std::sqrt(6.0f)) < 0.0001f, "jump velocity sqrt(6)");
    Check(std::fabs(JumpVelocityScale(100) - std::sqrt(10.0f)) < 0.0001f, "jump velocity sqrt(10)");
    Same(60, ScaleSpeed(10.0f, 60), "scale jump 6x");
    Same(100, ScaleSpeed(10.0f, 100), "scale jump 10x");
    Same(20, ScaleSpeed(10.0f, 20), "scale speed 2x");
    Same(15, ScaleSpeed(10.0f, 15), "scale speed 1.5x");
    Same(10, ScaleSpeed(10.0f, 0), "scale speed Off restores");
}

void TestCoins() {
    Check(IsCoinPickup(46, 0, 46, 1), "a pickup raises temp");
    Check(IsCoinPickup(46, 3, 46, 8), "several coins in one poll");
    Check(!IsCoinPickup(46, 5, 51, 0), "banking moves temp into total");
    Check(!IsCoinPickup(46, 5, 46, 5), "nothing changed");
    Check(!IsCoinPickup(46, 5, 46, 4), "temp lost on death");
    Check(!IsCoinPickup(46, 0, 2046, 0), "a save load changes the balance");
    Check(!IsCoinPickup(46, 0, 46, 500), "a large temp jump is a restore");
    Check(!IsCoinPickup(46, 0, 47, 1), "total and temp both rising is not a pickup");
    Same(9, ExtraPendingCoins(100, 0, 1, 10), "10x adds nine");
    Same(1, ExtraPendingCoins(100, 0, 1, 2), "2x adds one");
    Same(495, ExtraPendingCoins(0, 5, 5, 100), "100x of a five-coin pickup");
    Same(0, ExtraPendingCoins(100, 0, 1, 1), "Off adds nothing");
    Same(0, ExtraPendingCoins(100, 0, 0, 10), "no pickup adds nothing");
    Same(0, ExtraPendingCoins(100, 0, -3, 10), "negative delta adds nothing");
    Same(4, ExtraPendingCoins(99990, 5, 5, 10), "the game's cap bounds total plus temp");
    Same(0, ExtraPendingCoins(99999, 0, 1, 10), "a full balance adds nothing");
    Same(0, ExtraPendingCoins(99990, 9, 1, 10), "no room left");
}

void TestBuilds() {
    Same(kAllCheats, SupportedForBuild("PPSA21567", "01.019.000"), "01.019 supports every cheat");
    Same(kPpsa21564Cheats, SupportedForBuild("PPSA21564", "01.007.000"), "01.007 supports its nine verified cheats");
    Same(0u, SupportedForBuild("UNKNOWN", "01.019.000"), "unknown title");
    Same(0u, SupportedForBuild("PPSA21567", "01.007.000"), "wrong version");
    Same(0u, SupportedForBuild("PPSA21564", "01.019.000"), "the other build's version");
    Same(0u, SupportedForBuild("PPSA21567", "01.01"), "short version");
    Same(0u, SupportedForBuild("PPSA21564", "01.00"), "short version of 01.007");
    Check(ProfileFor("PPSA21567", "01.019.000") == &kProfiles[0] && ProfileFor("PPSA21564", "01.007.000") == &kProfiles[1],
          "each supported build has its own profile");
    Check(ProfileFor("PPSA21567", "01.007.000") == nullptr && ProfileFor("PPSA21564", "01.019.000") == nullptr &&
              ProfileFor("UNKNOWN", "01.019.000") == nullptr && ProfileFor("PPSA21564", "") == nullptr,
          "any other build has none");
    for (const BuildProfile& profile : kProfiles) {
        const uint32_t expected = profile.title == "PPSA21564" ? kPpsa21564Cheats : kAllCheats;
        Same(expected, SupportedForBuild(profile.title, std::string(profile.version_prefix) + ".000"),
             "a profile's build offers its verified cheats to the launcher");
    }
    // The builds share the code: only addresses, vtable slots and struct offsets differ, never a check's name or size.
    for (size_t i = 0; i < std::size(kImageChecks); ++i) {
        Check(std::string_view(kImageChecks[i].name) == kImageChecks21564[i].name &&
                  kImageChecks[i].bytes.size() == kImageChecks21564[i].bytes.size() &&
                  (kImageChecks[i].global_rva == 0) == (kImageChecks21564[i].global_rva == 0),
              "the 01.007 image checks match the 01.019 ones row for row");
    }
    for (size_t i = 0; i < std::size(kHookChecks); ++i) {
        Check(Present(kHookChecks[i]), "every 01.019 detour check is present");
        if (!Present(kHookChecks21564[i])) {
            Check(MayBeAbsent(kHookChecks21564[i]), "01.007 lacks only the Winter Wonder checks");
            continue;
        }
        Check(std::string_view(kHookChecks[i].bytes.name) == kHookChecks21564[i].bytes.name &&
                  kHookChecks[i].bytes.bytes.size() == kHookChecks21564[i].bytes.bytes.size(),
              "the 01.007 detour checks match the 01.019 ones row for row");
    }
    for (size_t i = 0; i < kHookCount; ++i) {
        Check(Present(kHookSites[i].site), "every 01.019 site is present");
        if (!Present(kHookSites21564[i].site)) {
            Check(MayBeAbsent(static_cast<HookId>(i)), "01.007 lacks only the Winter Wonder sites");
            continue;
        }
        const UnlockSite kind = UnlockSiteOf(static_cast<HookId>(i));
        const bool moves = kHookSites[i].site.relative_branch != 0 || kind == UnlockSite::IdSetter || kind == UnlockSite::FinalFlag;
        const size_t same = !moves ? kHookSites[i].site.length : kHookSites[i].site.relative_branch != 0 ? 1 : 3;
        Check(std::memcmp(kHookSites[i].site.original.data(), kHookSites21564[i].site.original.data(), same) == 0 &&
                  kHookSites[i].site.length == kHookSites21564[i].site.length &&
                  kHookSites[i].site.skip_returns == kHookSites21564[i].site.skip_returns &&
                  std::string_view(kHookSites[i].name) == kHookSites21564[i].name,
              "each 01.007 site is the same instruction as in 01.019");
    }
}

void TestHashes() {
    Same(0x9b67a879u, ParamHash("Hero"), "hash Hero");
    Same(0x7f2c2a34u, ParamHash("Move"), "hash Move");
    Same(0x190485cdu, ParamHash("Hover"), "hash Hover");
    Same(0x7d73d539u, ParamHash("MaxDuration"), "hash MaxDuration");
    Same(0xdec1224cu, ParamHash("Invincible"), "hash Invincible");
    Same(0x2c55eb42u, ParamHash("Continuous"), "hash Continuous");
    Same(kSpeedHash, ParamHash("Speed"), "constant Speed");
    Same(kBaseSpeedHash, ParamHash("BaseSpeed"), "constant BaseSpeed");
    Same(kMaxSpeedHash, ParamHash("MaxSpeed"), "constant MaxSpeed");
    Same(kJumpHash, ParamHash("Jump"), "constant Jump");
    Same(kHeightMinHash, ParamHash("HeightMin"), "constant HeightMin");
    Same(kHeightMaxHash, ParamHash("HeightMax"), "constant HeightMax");
    Same(kMaxSpeedYHash, ParamHash("MaxSpeedY"), "constant MaxSpeedY");
    Same(kHoverHash, ParamHash("Hover"), "constant Hover");
    Same(kHeroHash, ParamHash("Hero"), "constant Hero");
    Same(0x811c9dc5u, ParamHash(""), "FNV-1a offset basis");
    Same(0xe40c292cu, ParamHash("a"), "FNV-1a reference value");
}

// A readable region that ends exactly where the last node ends, like a heap block.
struct FakeMemory {
    std::vector<unsigned char> bytes;
    uintptr_t base = 0x100000;

    explicit FakeMemory(size_t size = 0x20000) : bytes(size) {}

    unsigned char* At(uintptr_t address) { return bytes.data() + (address - base); }
    uintptr_t End() const { return base + bytes.size(); }

    bool Contains(uintptr_t address, size_t size) const {
        return address >= base && address - base <= bytes.size() && size <= bytes.size() - (address - base);
    }
};

bool FakeReadable(void* user, uintptr_t address, size_t size) {
    return static_cast<FakeMemory*>(user)->Contains(address, size);
}

bool FakeRead(void* user, uintptr_t address, void* destination, size_t size) {
    auto* fake = static_cast<FakeMemory*>(user);
    if (!fake->Contains(address, size)) return false;
    std::memcpy(destination, fake->At(address), size);
    return true;
}

bool FakeWrite(void* user, uintptr_t address, const void* source, size_t size) {
    auto* fake = static_cast<FakeMemory*>(user);
    if (!fake->Contains(address, size)) return false;
    std::memcpy(fake->At(address), source, size);
    return true;
}

ParamMemory FakeView(FakeMemory& fake) {
    return ParamMemory{&fake, FakeReadable, FakeReadable, FakeRead, FakeWrite};
}

using fake_game::BuildGameTree;
using fake_game::MakeBool;
using fake_game::MakeFloat;
using fake_game::MakeGroup;
using fake_game::NodeSpec;
using fake_game::Put;
using fake_game::TreeAddresses;

struct GameTree : TreeAddresses {
    FakeMemory fake{0x4000};

    GameTree() { static_cast<TreeAddresses&>(*this) = BuildGameTree(fake, fake.base, fake.End()); }
};
void TestParamTree() {
    GameTree tree;
    const ParamMemory memory = FakeView(tree.fake);
    ParamWalk walk{memory};
    uintptr_t found = 0;

    ParamHeader header;
    Check(ReadParamHeader(memory, tree.speed, &header), "read a group header");
    Check(IsGroup(header), "a group is a group");
    Same(tree.speed_base, header.first, "group first child");
    Same(tree.speed_max, header.last, "group last child");
    Check(ReadParamHeader(memory, tree.speed_base, &header), "a float node header reads although +0x30 is not a pointer");
    Check(!IsGroup(header), "a float node is not a group");
    Check(ReadParamHeader(memory, tree.continuous, &header), "a bool node at the edge of readable memory reads");
    Same(static_cast<uint8_t>(ParamKind::Bool), header.kind, "bool node kind");

    Check(walk.Find(tree.speed, kBaseSpeedHash, &found), "find BaseSpeed past no leaf data");
    Same(tree.speed_base, found, "BaseSpeed node");
    walk.visits = 0;
    Check(walk.Find(tree.speed, kMaxSpeedHash, &found), "find MaxSpeed behind a float leaf");
    Same(tree.speed_max, found, "MaxSpeed node");
    walk.visits = 0;
    Check(walk.Find(tree.jump, kHeightMinHash, &found), "find HeightMin");
    Same(tree.jump_min, found, "HeightMin node");
    walk.visits = 0;
    Check(walk.Find(tree.jump, kHeightMaxHash, &found), "find HeightMax behind a float leaf");
    Same(tree.jump_max, found, "HeightMax node");
    walk.visits = 0;
    Check(walk.Find(tree.jump, kMaxSpeedYHash, &found), "find MaxSpeedY, the third child");
    Same(tree.jump_max_speed_y, found, "MaxSpeedY node");
    walk.visits = 0;
    Check(walk.Find(tree.hover, kContinuousHash, &found), "find Continuous, the 0x28-byte bool node");
    Same(tree.continuous, found, "Continuous node");
    walk.visits = 0;
    Check(walk.Find(tree.hover, kMaxDurationHash, &found), "find MaxDuration behind the bool node");
    Same(tree.duration, found, "MaxDuration node");
    walk.visits = 0;
    Check(walk.FindChild(tree.hero, kDebugHash, kInvincibleHash, &found), "find Hero.Debug.Invincible");
    Same(tree.invincible, found, "Invincible node");
    walk.visits = 0;
    Check(!walk.Find(tree.speed, kInvincibleHash, &found), "a missing name is not found");
    walk.visits = 0;
    Check(!walk.FindChild(tree.hero, kHoverHash, kMaxDurationHash, &found), "Hover is not under Hero");

    float value = 0.0f;
    Check(ReadParamFloat(memory, tree.duration, &value) && std::fabs(value - 1.5f) < 0.0001f, "read a float");
    Check(WriteParamFloat(memory, tree.duration, 3600.0f), "write a float");
    Check(ReadParamFloat(memory, tree.duration, &value) && value == 3600.0f, "the float reads back");
    int32_t flag = 7;
    Check(ReadParamBool(memory, tree.continuous, &flag) && flag == 0, "read a bool");
    Check(WriteParamBool(memory, tree.continuous, 1), "write a bool");
    Check(ReadParamBool(memory, tree.continuous, &flag) && flag == 1, "the bool reads back");
    Check(!WriteParamBool(memory, tree.continuous, 2), "a bool never takes another value");
    Put<uint8_t>(tree.fake, tree.continuous + kParamBoolValue, 9);
    Check(!ReadParamBool(memory, tree.continuous, &flag), "a bool byte other than 0 or 1 is rejected");

    GameTree broken;
    const ParamMemory broken_memory = FakeView(broken.fake);
    Put<uint64_t>(broken.fake, broken.speed + kParamFirstChild, broken.fake.base + 0x3fff0);
    ParamWalk broken_walk{broken_memory};
    Check(!broken_walk.Find(broken.speed, kBaseSpeedHash, &found), "an unreadable first child is rejected");
    Put<uint64_t>(broken.fake, broken.speed + kParamFirstChild, broken.speed_base + 1);
    broken_walk.visits = 0;
    Check(!broken_walk.Find(broken.speed, kBaseSpeedHash, &found), "a misaligned child is rejected");
    Put<uint64_t>(broken.fake, broken.speed + kParamFirstChild, broken.speed_base);
    Put<uint64_t>(broken.fake, broken.speed_base + kParamParent, broken.hover);
    broken_walk.visits = 0;
    Check(!broken_walk.Find(broken.speed, kMaxSpeedHash, &found), "a child that names another parent is rejected");
    Put<uint64_t>(broken.fake, broken.speed_base + kParamParent, broken.speed);
    Put<uint64_t>(broken.fake, broken.speed_base + kParamNext, broken.speed_base);
    broken_walk.visits = 0;
    Check(!broken_walk.Find(broken.speed, kInvincibleHash, &found), "a sibling cycle ends");
    Put<uint64_t>(broken.fake, broken.speed_base + kParamNext, broken.speed_max);
    Put<uint64_t>(broken.fake, broken.speed_max + kParamNext, broken.speed_base);
    broken_walk.visits = 0;
    Check(!broken_walk.Find(broken.speed, kInvincibleHash, &found), "a longer sibling cycle ends at the visit cap");
    Check(!ReadParamHeader(broken_memory, broken.speed + 4, &header), "a misaligned node is rejected");
    Check(!ReadParamHeader(broken_memory, 0, &header), "a null node is rejected");
}

void PutU8(FakeMemory& fake, uintptr_t address, uint8_t value) {
    Put<uint8_t>(fake, address, value);
}

void MakeOverrideNode(FakeMemory& fake, uintptr_t address, uintptr_t parent, uint32_t id, uint8_t kind, uint8_t flags,
                      uintptr_t next = 0) {
    Put<uint64_t>(fake, address + kParamParent, parent);
    Put<uint64_t>(fake, address + kParamNext, next);
    Put<uint32_t>(fake, address + kParamId, id);
    PutU8(fake, address + kParamKind, kind);
    PutU8(fake, address + kParamFlags, flags);
}

void TestEffectiveNode() {
    FakeMemory fake;
    const ParamMemory memory = FakeView(fake);
    const uintptr_t parent = fake.base + 0x1000;
    const uintptr_t node = fake.base + 0x1100;
    const uintptr_t group = fake.base + 0x2000;
    const uintptr_t other = fake.base + 0x2100;
    const uintptr_t override_node = fake.base + 0x2200;

    MakeOverrideNode(fake, node, parent, 7, 2, 0);
    MakeOverrideNode(fake, parent, 0, 1, 1, 0);
    Put<uint64_t>(fake, parent + kParamOverrideGroup, group);
    Put<uint64_t>(fake, group + kParamFirstChild, other);
    MakeOverrideNode(fake, other, group, 9, 2, 0, override_node);
    MakeOverrideNode(fake, override_node, group, 7, 2, 0);
    Same(override_node, EffectiveParamNode(memory, node), "override child with the same id and kind");

    PutU8(fake, node + kParamFlags, kParamPinned);
    Same(node, EffectiveParamNode(memory, node), "pinned node reads itself");
    PutU8(fake, node + kParamFlags, 0);

    PutU8(fake, override_node + kParamKind, 3);
    Same(node, EffectiveParamNode(memory, node), "kind mismatch keeps the node");
    PutU8(fake, override_node + kParamKind, 2);

    Put<uint32_t>(fake, override_node + kParamId, 8);
    Same(node, EffectiveParamNode(memory, node), "no matching id keeps the node");
    Put<uint32_t>(fake, override_node + kParamId, 7);

    PutU8(fake, parent + kParamKind, 0);
    Same(node, EffectiveParamNode(memory, node), "plain parent keeps the node");
    PutU8(fake, parent + kParamKind, 1);

    Put<uint64_t>(fake, parent + kParamOverrideGroup, 0);
    Same(node, EffectiveParamNode(memory, node), "no override group keeps the node");
    Put<uint64_t>(fake, parent + kParamOverrideGroup, group);

    Put<uint64_t>(fake, other + kParamNext, fake.base + 0x1fff8);
    Same(uintptr_t{0}, EffectiveParamNode(memory, node), "unreadable sibling rejected");
    Put<uint64_t>(fake, other + kParamNext, other);
    Put<uint32_t>(fake, other + kParamId, 9);
    Same(node, EffectiveParamNode(memory, node), "sibling cycle terminates");

    Same(uintptr_t{0}, EffectiveParamNode(memory, node + 1), "misaligned node rejected");
    Same(uintptr_t{0}, EffectiveParamNode(memory, fake.base + 0x40000), "unreadable node rejected");
}

// The slot lifecycle the runtime relies on, on the fake game tree: capture, scale, restore, and a
// value the game changed in the meantime.
void TestApplyAndRestore() {
    GameTree tree;
    const ParamMemory memory = FakeView(tree.fake);
    float original = 0.0f;
    Check(ReadParamFloat(memory, tree.jump_min, &original), "capture the original");
    const float scaled = original * SpeedMultiplier(40);
    Check(WriteParamFloat(memory, tree.jump_min, scaled), "apply 4x jump height");
    float readback = 0.0f;
    Check(ReadParamFloat(memory, tree.jump_min, &readback) && std::fabs(readback - original * 4.0f) < 0.0001f,
          "readback is four times the height");
    Check(WriteParamFloat(memory, tree.jump_min, original), "restore");
    Check(ReadParamFloat(memory, tree.jump_min, &readback) && readback == original, "restored value");

    int32_t flag = -1;
    Check(WriteParamBool(memory, tree.invincible, 1) && ReadParamBool(memory, tree.invincible, &flag) && flag == 1,
          "Invincible on");
    Check(WriteParamBool(memory, tree.invincible, 0) && ReadParamBool(memory, tree.invincible, &flag) && flag == 0,
          "Invincible restored");
    Check(WriteParamBool(memory, tree.continuous, 1) && ReadParamBool(memory, tree.continuous, &flag) && flag == 1,
          "Continuous on at the edge of memory");
}

// Availability is decided from what the tree resolves to; each cheat needs its own
// nodes, and a half-built tree enables only what it can prove.
uint32_t Resolve(const ParamMemory& memory, uintptr_t speed, uintptr_t jump, uintptr_t hover, uintptr_t hero) {
    uint32_t mask = 0;
    uintptr_t a_node = 0, b_node = 0;
    ParamWalk a{memory}, b{memory}, c{memory}, d{memory}, e{memory}, f{memory};
    if (speed != 0 && a.Find(speed, kBaseSpeedHash, &a_node) && b.Find(speed, kMaxSpeedHash, &b_node)) {
        mask |= Bit(Cheat::MovementSpeed);
    }
    if (jump != 0 && c.Find(jump, kHeightMinHash, &a_node) && d.Find(jump, kHeightMaxHash, &b_node)) {
        mask |= Bit(Cheat::JumpHeight);
    }
    if (hover != 0 && e.Find(hover, kMaxDurationHash, &a_node)) mask |= Bit(Cheat::InfiniteGlide);
    if (hero != 0 && f.FindChild(hero, kDebugHash, kInvincibleHash, &a_node)) mask |= Bit(Cheat::InfiniteHealth);
    return mask;
}

void TestAvailability() {
    GameTree tree;
    const ParamMemory memory = FakeView(tree.fake);
    Same(Bit(Cheat::JumpHeight) | Bit(Cheat::MovementSpeed) | Bit(Cheat::InfiniteGlide) | Bit(Cheat::InfiniteHealth),
         Resolve(memory, tree.speed, tree.jump, tree.hover, tree.hero), "the four tree cheats resolve on the full tree");
    Same(Bit(Cheat::InfiniteGlide) | Bit(Cheat::InfiniteHealth), Resolve(memory, 0, 0, tree.hover, tree.hero),
         "before Speed and Jump exist only the others are available");
    Same(Bit(Cheat::JumpHeight) | Bit(Cheat::MovementSpeed), Resolve(memory, tree.speed, tree.jump, 0, 0),
         "Hover and Hero not built yet");
    Same(uint32_t{0}, Resolve(memory, 0, 0, 0, 0), "nothing built");
    Put<uint32_t>(tree.fake, tree.hover + kParamHash, 0x12345678u);
    ParamHeader header;
    Check(ReadParamHeader(memory, tree.hover, &header) && header.hash != kHoverHash,
          "a root whose hash is not Hover's is told apart");
}

void TestAtomicParam() {
    alignas(8) unsigned char storage[0x80] = {};
    ParamMemory memory{nullptr,
                       [](void*, uintptr_t, size_t) { return true; },
                       [](void*, uintptr_t, size_t) { return true; },
                       [](void*, uintptr_t address, void* destination, size_t size) {
                           std::memcpy(destination, reinterpret_cast<const void*>(address), size);
                           return true;
                       },
                       [](void*, uintptr_t address, const void* source, size_t size) {
                           std::memcpy(reinterpret_cast<void*>(address), source, size);
                           return true;
                       }};
    const uintptr_t address = reinterpret_cast<uintptr_t>(storage);
    Check(WriteParamFloat(memory, address, 1.25f), "aligned float write");
    float value = 0.0f;
    Check(ReadParamFloat(memory, address, &value) && std::fabs(value - 1.25f) < 0.0001f, "aligned float read");
    Check(!WriteParamFloat(memory, address + 1, 2.0f), "unaligned float write rejected");
    Check(WriteParamBool(memory, address, 1), "bool write");
    int32_t flag = 0;
    Check(ReadParamBool(memory, address, &flag) && flag == 1, "bool read");
    Check(storage[kParamBoolValue] == 1, "the bool lives at +0x26");
}

void TestImageBytes() {
    const ImageBytes& store = kImageChecks[0];
    uint8_t code[7] = {store.bytes[0], store.bytes[1], store.bytes[2]};
    const int32_t displacement = static_cast<int32_t>(store.global_rva - (store.rva + 7));
    std::memcpy(code + 3, &displacement, sizeof(displacement));
    Check(ImageBytesMatch(store, code, sizeof(code)), "global store matches its target");
    code[3] ^= 1;
    Check(!ImageBytesMatch(store, code, sizeof(code)), "global store with another target rejected");
    code[3] ^= 1;
    code[0] ^= 1;
    Check(!ImageBytesMatch(store, code, sizeof(code)), "other opcode rejected");
    Check(!ImageBytesMatch(store, code, 6), "short read rejected");
    Check(!ImageBytesMatch(store, nullptr, 7), "null code rejected");
    for (const BuildProfile& profile : kProfiles) {
        for (const ImageBytes& check : profile.image_checks) {
            Check(check.global_rva == 0 || check.bytes.size() == 3, "global checks are 7-byte RIP forms");
            Check(check.bytes.size() <= 96, "check fits the runtime read buffer");
        }
    }
}

// The two layouts setup produces for PPSA21567 01.019.000: the relinker's host sections follow the
// game's, and .amdstub exists only after Intel conversion, so only SizeOfImage and the host RVAs move.
std::vector<ImageSection> RelinkedSections(bool intel_conversion) {
    std::vector<ImageSection> sections = {
        {0x00010000u, 0x074be000u, 0x60000020u}, {0x074ce000u, 0x00002000u, 0x00000040u},
        {0x074d0000u, 0x0141e000u, 0x40000040u}, {0x088ee000u, 0x00002000u, 0x00000040u},
        {0x088f0000u, 0x0057a000u, 0xc0000040u}, {0x08e6a000u, 0x00002000u, 0x00000040u},
        {0x08e6c000u, 0x06689000u, 0xc0000040u}, {0x0f4f5000u, 0x00001000u, 0xc0000040u},
        {0x0f4f6000u, 0x00d2d000u, 0x00000040u}, {0x10223000u, 0x00000008u, 0x40000040u},
        {0x10224000u, 0x00000004u, 0x40000040u}, {0x10225000u, 0x00000110u, 0xc0000040u},
        {0x10226000u, 0x0002b0c0u, 0x60000020u}};
    const uint32_t shift = intel_conversion ? 0x128000u : 0u;
    if (intel_conversion) sections.push_back({0x10252000u, 0x00127270u, 0x60000020u});
    sections.push_back({0x10252000u + shift, 0x00000475u, 0xc0000040u});
    sections.push_back({0x10253000u + shift, 0x0025ecadu, 0xc0000040u});
    sections.push_back({0x104b2000u + shift, 0x000bf665u, 0x60000020u});
    sections.push_back({0x10572000u + shift, 0x00118cc4u, 0x42000040u});
    return sections;
}

void TestImageLayout() {
    const std::vector<ImageSection> amd = RelinkedSections(false);
    const std::vector<ImageSection> intel = RelinkedSections(true);
    Check(ImageLayoutProblem(amd, 0x1068b000u).reason == nullptr, "an AMD setup (no Intel conversion) is accepted");
    Check(ImageLayoutProblem(intel, 0x107b3000u).reason == nullptr, "an Intel setup with .amdstub is accepted");
    Check(ImageLayoutProblem({}, 0x1068b000u).reason != nullptr, "no section table is rejected");
    Check(ImageLayoutProblem(amd, 0x0f000000u).reason != nullptr, "an image that ends before the globals is rejected");

    std::vector<ImageSection> code_not_executable = amd;
    code_not_executable[0].characteristics = 0x40000040u;
    const ImageProblem code = ImageLayoutProblem(code_not_executable, 0x1068b000u);
    Check(code.reason != nullptr && std::string_view(code.item) == kImageChecks[0].name,
          "code in a non-executable section names the first check");

    std::vector<ImageSection> globals_executable = amd;
    globals_executable[6].characteristics = 0xe0000020u;
    const ImageProblem data = ImageLayoutProblem(globals_executable, 0x1068b000u);
    Check(data.reason != nullptr && std::string_view(data.reason) == "global outside a writable data section",
          "globals in an executable section are rejected");

    std::vector<ImageSection> globals_read_only = amd;
    globals_read_only[6].characteristics = 0x40000040u;
    Check(ImageLayoutProblem(globals_read_only, 0x1068b000u).reason != nullptr, "read-only globals are rejected");

    std::vector<ImageSection> code_shrunk = amd;
    code_shrunk[0].size = 0x00200000u;
    Check(ImageLayoutProblem(code_shrunk, 0x1068b000u).reason != nullptr, "a check past its section is rejected");
}

void TestHookTables() {
    for (const BuildProfile& profile : kProfiles) {
        uint32_t features = 0;
        for (const HookCheck& check : profile.hook_checks) {
            features |= FeatureBit(check.feature);
            Check(check.bytes.bytes.size() + (check.bytes.global_rva != 0 ? 4 : 0) <= 96, "hook check fits the runtime read buffer");
        }
        Same((uint32_t{1} << kHookFeatureCount) - 1u, features, "every detour feature has its own checks");
        for (const HookSite& hook : profile.sites) {
            if (!Present(hook.site)) continue;
            Check(hook.site.length >= 5 && hook.site.rva % detour::kAtomicBlock + hook.site.length <= detour::kAtomicBlock,
                  "each site is one jump inside one aligned block");
            Check(hook.site.relative_branch == 0 || hook.site.original[0] == (hook.site.skip_returns ? 0xe9 : 0xe8),
                  "a moved branch is a call rel32, or a tail jmp rel32 the stub can return from");
        }
        for (size_t i = 0; i < kHookCount; ++i) {
            for (size_t j = i + 1; j < kHookCount; ++j) {
                if (!Present(profile.sites[i].site) || !Present(profile.sites[j].site)) continue;
                Check(profile.sites[i].site.rva / detour::kAtomicBlock != profile.sites[j].site.rva / detour::kAtomicBlock,
                      "no two sites share an aligned block");
            }
        }
        // The air-jump type call keeps calling the build's own SecondJump.Type() from its stub.
        const detour::Site& type = Site(profile, HookId::AirJumpType).site;
        int32_t displacement = 0;
        std::memcpy(&displacement, type.original.data() + 1, 4);
        const uint32_t target = static_cast<uint32_t>(type.rva + type.length + displacement);
        bool getter_follows = false;
        for (const ImageBytes& check : profile.image_checks) {
            getter_follows |= std::string_view(check.name) == "SecondJump.Type getter" && check.rva > target && check.rva - target < 0x40;
        }
        Check(getter_follows, "the type call reaches the SecondJump.Type getter of the same build");
    }
}

void TestUnlockGuard() {
    using W = GuardWrite;
    const auto verdict = [](bool on, bool practice, W write, bool unlocked, bool from_map) {
        const GuardVerdict v = DecideGuard(on, practice, write, unlocked, from_map);
        return (v.block ? 2 : 0) | (v.practice ? 1 : 0);
    };
    for (W write : {W::Unlock, W::Progress, W::Entry, W::Collect}) {
        for (bool unlocked : {false, true}) {
            Same(0, verdict(false, false, write, unlocked, false), "with the cheat Off and no practice the game saves as usual");
            Same(3, verdict(false, true, write, unlocked, false), "a cheat-reached level records nothing, even after Off");
            Same(3, verdict(true, true, write, unlocked, false), "practice with cheat On records nothing");
        }
    }
    Same(3, verdict(true, false, W::Entry, false, true), "entering a locked planet from the map starts practice and blocks");
    Same(3, verdict(true, false, W::Progress, false, false), "clearing a locked level is blocked");
    Same(3, verdict(true, false, W::Entry, false, false), "an entry flag of a locked level is blocked");
    Same(0, verdict(true, false, W::Progress, true, false), "progress in a legitimately unlocked level is kept with cheat On");
    Same(0, verdict(true, false, W::Unlock, false, false), "a legitimate unlock earned with cheat On is kept");
    Same(0, verdict(true, false, W::Collect, true, false), "collectibles from a legitimate level are kept with cheat On");
    Same(0, verdict(true, true, W::Entry, true, true), "entering an unlocked planet from the map ends practice");
    Same(0, verdict(false, true, W::Entry, true, true), "entering an unlocked planet from the map with cheat Off ends practice");
    Same(0, verdict(false, true, W::Entry, false, true), "with cheat Off a map entry ends practice");
    Same(3, verdict(true, true, W::Entry, false, true), "entering another locked planet keeps practice");
    Check(PracticeOnLoad(true, false, true) && !PracticeOnLoad(true, false, false) && !PracticeOnLoad(false, false, true) &&
              PracticeOnLoad(false, true, false) && PracticeOnLoad(true, true, false),
          "loading a cheat-unlocked level starts practice before any write");
    Check(GrantQuery(true, true) && !GrantQuery(true, false) && !GrantQuery(false, true),
          "a query is granted only when On and the save has a record");

    Same(FeatureBit(HookFeature::UnlockQueries) | FeatureBit(HookFeature::UnlockGuard), HookFeaturesOf(Cheat::UnlockAllLevels),
         "Unlock All needs queries and save guard");
    Same(FeatureBit(HookFeature::NoClip), HookFeaturesOf(Cheat::NoClip), "No Clip needs only its own feature");
    Same(0u, HookFeaturesOf(Cheat::JumpHeight), "a tree cheat needs no detour");
    size_t queries = 0;
    size_t guards = 0;
    for (size_t i = 0; i < kHookCount; ++i) {
        const HookId id = static_cast<HookId>(i);
        const HookFeature feature = kHookSites[i].feature;
        const UnlockSite site = UnlockSiteOf(id);
        const bool query = site == UnlockSite::LevelQuery || site == UnlockSite::WorldQuery || site == UnlockSite::ClearedRequirement;
        Check((feature == HookFeature::UnlockQueries) == query, "every query site has a query handler");
        Check((feature == HookFeature::UnlockGuard) == (site != UnlockSite::None && !query), "every guard site has a guard handler");
        queries += query ? 1 : 0;
        guards += feature == HookFeature::UnlockGuard ? 1 : 0;
    }
    Same(size_t{12}, queries, "12 unlock query sites including Winter Wonder event and select trigger");
    Check(UnlockSiteOf(HookId::UnlockXmasEvent) == UnlockSite::LevelQuery, "Winter Wonder event is a level query");
    Check(UnlockSiteOf(HookId::UnlockXmasSelect) == UnlockSite::ClearedRequirement, "Winter Wonder select is a cleared requirement");
    Check(Present(Site(kProfiles[0], HookId::UnlockXmasEvent).site) && !Present(Site(kProfiles[1], HookId::UnlockXmasEvent).site) &&
              Present(Site(kProfiles[0], HookId::UnlockXmasSelect).site) && !Present(Site(kProfiles[1], HookId::UnlockXmasSelect).site),
          "only PPSA21567 has Winter Wonder sites");
    Same(size_t{29}, guards, "29 save guard sites");
    Check(Site(kProfiles[0], HookId::UnlockPlanetSequence).site.skip_returns &&
              Site(kProfiles[0], HookId::UnlockSequencePlayedTail).site.skip_returns &&
              !Site(kProfiles[0], HookId::UnlockPlanet).site.skip_returns,
          "only tail-jump query sites return from their stub");
}

// The engine on a private executable page: refusals write nothing and an installed site restores exactly.
void TestDetourEngine() {
    auto* page = fake_image::Reserve(0, 0x2000);
    if (page == nullptr || !fake_image::Protect(reinterpret_cast<uintptr_t>(page), 0x2000, fake_image::Access::ReadWriteExecute)) {
        Check(false, "engine test page");
        return;
    }
    uint8_t* stub = page + 0x1000;
    const detour::Handler handler = [](detour::Context*, detour::Vector*) ASTRO_SYSV -> int { return 0; };
    const detour::Site site{0x40, 5, -1, 1, {0xe8, 0x10, 0x00, 0x00, 0x00}};
    std::memcpy(page + site.rva, site.original.data(), site.length);

    Check(detour::BuildStub(stub, 32, page, site, handler) == 0, "a stub that does not fit is refused");
    const size_t size = detour::BuildStub(stub, detour::kStubSize, page, site, handler);
    Check(size > 0 && size <= detour::kStubSize, "a stub fits its slot");
    detour::Detour hook;
    detour::Site crossing = site;
    crossing.rva = 0x4c;
    Check(!detour::Prepare(&hook, page, crossing, stub), "a site crossing an aligned block is refused");
    Check(!detour::Prepare(&hook, page - 0x100000000ll, site, stub), "a stub out of rel32 reach is refused");
    Check(detour::BuildStub(stub, detour::kStubSize, page - 0x100000000ll, site, handler) == 0,
          "a relocation out of rel32 reach is refused");
    detour::Site returning = site;
    returning.skip_returns = true;
    Check(detour::BuildStub(stub, detour::kStubSize, page, returning, handler) == 0, "only a tail jmp can return from its stub");
    returning.original[0] = 0xe9;
    Check(detour::BuildStub(stub, detour::kStubSize, page, returning, handler) > 0, "a tail jmp can return from its stub");
    returning.relative_branch = 0;
    Check(detour::BuildStub(stub, detour::kStubSize, page, returning, handler) == 0, "tail jmp requires relative_branch");

    Check(detour::Prepare(&hook, page, site, stub), "prepare");
    Same(0, detour::State(hook), "original before install");
    Check(detour::Write(hook, false) == detour::WriteResult::Mismatch, "removing what was never installed writes nothing");
    Check(detour::Write(hook, true) == detour::WriteResult::Done && detour::State(hook) == 1, "install");
    Check(page[site.rva] == 0xe9, "the site jumps to its stub");
    Check(detour::Write(hook, true) == detour::WriteResult::Mismatch, "installing twice writes nothing");
    Check(detour::Write(hook, false) == detour::WriteResult::Done && detour::State(hook) == 0, "restore");
    Check(std::memcmp(page + site.rva, site.original.data(), site.length) == 0, "the original bytes are back");

    page[site.rva + 1] ^= 0xff;
    Same(-1, detour::State(hook), "foreign bytes are neither state");
    Check(detour::Write(hook, true) == detour::WriteResult::Mismatch && page[site.rva] == 0xe8,
          "foreign bytes are never overwritten");
    page[site.rva + 1] ^= 0xff;
    // A write opens the page and puts its own protection back afterwards: here read-write-execute.
    Check(detour::Write(hook, true) == detour::WriteResult::Done &&
              fake_image::AccessOf(reinterpret_cast<uintptr_t>(page)) == fake_image::Access::ReadWriteExecute,
          "a write keeps the page's own protection");
    Check(detour::Write(hook, false) == detour::WriteResult::Done, "and restores the site");
    fake_image::Protect(reinterpret_cast<uintptr_t>(page), 0x1000, fake_image::Access::ReadExecute);
    Check(detour::Write(hook, true) == detour::WriteResult::Done &&
              fake_image::AccessOf(reinterpret_cast<uintptr_t>(page)) == fake_image::Access::ReadExecute,
          "a read-execute code page is read-execute again after the write, never left writable");
    Check(detour::Write(hook, false) == detour::WriteResult::Done, "the read-execute site is restored");
    fake_image::Release(page, 0x2000);
}

void TestAirJumpTracker() {
    AirJumpTracker air;
    Check(air.Decide(1, true, true, 0, 250) == AirJumpAction::DoubleJump, "a press is a double jump");
    Check(air.Decide(1, false, true, 100, 250) == AirJumpAction::None, "holding does not jump again");
    Check(air.Decide(1, false, true, 250, 250) == AirJumpAction::Hover, "holding on hands over to the hover");
    Check(air.Decide(1, false, true, 900, 250) == AirJumpAction::None, "the hover starts once per press");
    Check(air.Decide(1, false, false, 950, 250) == AirJumpAction::None, "release");
    Check(air.Decide(1, false, true, 2000, 250) == AirJumpAction::None, "held without a new press does nothing");
    Check(air.Decide(1, true, true, 2100, 250) == AirJumpAction::DoubleJump, "each new press jumps");
    Check(air.Decide(1, false, false, 2150, 250) == AirJumpAction::None &&
              air.Decide(1, false, true, 2500, 250) == AirJumpAction::None,
          "a tap never hovers");
    air.Decide(1, true, true, 3000, 250);
    Check(air.Decide(2, false, true, 3300, 250) == AirJumpAction::None, "another hero starts from nothing");
}

void TestMagnetTable() {
    MagnetTable table;
    const MagnetTuning tuning;
    const Vec4 hero{0, 0, 0, 1};
    const float reach_sq = 1.0f;
    Vec4 out{};
    Check(table.Step(1, 9, {20, 0, 0, 1}, hero, reach_sq, true, 0, tuning, &out) == MagnetResult::None && table.Count() == 0,
          "a coin out of range is not tracked");
    Vec4 at{8, 0, 0, 1};
    Check(table.Step(1, 9, at, hero, reach_sq, true, 0, tuning, &out) == MagnetResult::Moved && out.x < at.x && out.w == 1,
          "a coin in range moves toward the hero");
    int checks = 0;
    while (out.x * out.x >= reach_sq && checks < 50) {
        at = out;
        table.Step(1, 9, at, hero, reach_sq, true, static_cast<uint64_t>(++checks), tuning, &out);
    }
    Check(out.x * out.x < reach_sq && out.x >= 0.5f, "it ends inside the reach without reaching the centre");
    Check(checks < 12, "and gets there in a few checks");
    Check(table.Step(1, 9, out, hero, reach_sq, true, 20, tuning, &out) == MagnetResult::None, "inside reach it stays put");
    Check(table.Step(1, 9, out, hero, reach_sq, false, 21, tuning, &out) == MagnetResult::Restored && out.x == 8.0f,
          "Off puts an unclaimed coin back where the game had it");
    Same(size_t{0}, table.Count(), "and forgets it");

    table.Step(2, 9, {5, 0, 0, 1}, hero, reach_sq, true, 30, tuning, &out);
    Check(table.Step(2, 9, {6, 6, 0, 1}, hero, reach_sq, false, 31, tuning, &out) == MagnetResult::None &&
              table.Count() == 0,
          "a coin the game moved itself is left where it is");
    table.Step(3, 9, {5, 0, 0, 1}, hero, reach_sq, true, 40, tuning, &out);
    Check(table.Step(3, 7, out, hero, reach_sq, false, 41, tuning, &out) == MagnetResult::None,
          "a reused address with another vtable is a new object");
    table.Step(4, 9, {5, 0, 0, 1}, hero, reach_sq, true, 50, tuning, &out);
    table.Purge(100, 200);
    Same(size_t{1}, table.Count(), "a recent coin is kept");
    table.Purge(251, 200);
    Same(size_t{0}, table.Count(), "a coin the game stopped checking is forgotten");
    Check(table.Step(5, 9, {5, 0, 0, 1}, hero, -1.0f, true, 60, tuning, &out) == MagnetResult::None &&
              table.Step(5, 9, {NAN, 0, 0, 1}, hero, reach_sq, true, 60, tuning, &out) == MagnetResult::None,
          "a bad reach or position is ignored");
}

// No Clip keeps the horizontal lanes of the target and of the velocity the resolver slid, never the vertical one.
void TestNoClipMath() {
    const auto same = [](const Vec4& a, const Vec4& b) { return std::memcmp(&a, &b, sizeof(a)) == 0; };
    const float nan = std::numeric_limits<float>::quiet_NaN();
    Check(Finite({1, 2, 3, nan}) && !Finite({nan, 2, 3, 0}) && !Finite({1, nan, 3, 0}) && !Finite({1, 2, nan, 0}),
          "only the three spatial lanes are validated; padding bits are ignored");
    NoClipStep step = NoClipResolve({1, -0.5f, 0, 0}, {0, 0, 0, 0});
    Check(step.lateral_ignored && same(step.value, {1, 0, 0, 0}), "a wall is ignored and the floor's lane kept");
    step = NoClipResolve({1, -0.5f, 2, nan}, {0, 0.4f, 0, 7});
    Check(step.lateral_ignored && step.value.x == 1 && step.value.y == 0.4f && step.value.z == 2 && step.value.w == 7,
          "spatial lanes come from the request and the resolver; the padding lane stays the resolver's");
    step = NoClipResolve({0, 5, 0, 0}, {0, 0, 0, 0});
    Check(!step.lateral_ignored, "a ceiling alone is not a wall");
    step = NoClipVelocity({3, 0, 3, 0}, {3, 0, 0, 0});
    Check(step.lateral_ignored && same(step.value, {3, 0, 3, 0}), "a slide along a wall gets its velocity back");
    step = NoClipVelocity({2, 0, 0, nan}, {1.8f, 0.4f, 0, 5});
    Check(step.lateral_ignored && step.value.x == 2 && step.value.y == 0.4f && step.value.z == 0 && step.value.w == 5,
          "a velocity slide ignores the padding lane");
    step = NoClipVelocity({2, 0, 0, 0}, {1.8f, 0.4f, 0, 0});
    Check(step.lateral_ignored && same(step.value, {2, 0.4f, 0, 0}), "a ramp keeps the resolver's lift");
    step = NoClipVelocity({2, -5, 0, 0}, {2, 0, 0, 0});
    Check(!step.lateral_ignored, "a landing only changes the vertical lane");
    step = NoClipVelocity({1, 0, 0, 0}, {-6, 3, 0, 0});
    Check(!step.lateral_ignored && same(step.value, {-6, 3, 0, 0}), "a longer velocity is not a slide");

    NoClipFrames frames;
    Vec4 velocity{};
    frames.Save(0x1000, 0x2000, {4, 0, 0, 0}, {1, 0, 0, nan});
    Check(frames.Take(0x1000, 0x2000, {1, 0, 0, 9}, &velocity) == NoClipFrame::Found && same(velocity, {4, 0, 0, 0}),
          "a captured step matches on spatial lanes even when padding differs");
    Check(frames.Take(0x1000, 0x2000, {1, 0, 0, 0}, &velocity) == NoClipFrame::Missing, "once");
    frames.Save(0x1000, 0x2000, {4, 0, 0, 0}, {1, 0, 0, 0});
    Check(frames.Take(0x1000, 0x2008, {1, 0, 0, 0}, &velocity) == NoClipFrame::Missing, "another controller is another step");
    Check(frames.Take(0x1000, 0x2000, {2, 0, 0, 0}, &velocity) == NoClipFrame::Changed && frames.Count() == 0,
          "another target is another step, and the stale capture is dropped");
    frames.Save(0x1000, 0x2000, {4, 0, 0, 0}, {1, 0, 0, 0});
    frames.Drop(0x1000, 0x2008);
    Same(size_t{1}, frames.Count(), "Drop ignores another controller's capture");
    frames.Drop(0x1000, 0x2000);
    Check(frames.Take(0x1000, 0x2000, {1, 0, 0, 0}, &velocity) == NoClipFrame::Missing, "Drop forgets the capture");
    frames.Save(0x1000, 0x2000, {4, 0, 0, 0}, {1, 0, 0, 0});
    frames.Save(0x1000, 0x2008, {5, 0, 0, 0}, {1, 0, 0, 0});
    frames.DropFrame(0x1000);
    Same(size_t{0}, frames.Count(), "DropFrame forgets every controller on that frame");
    for (uintptr_t frame = 1; frame <= NoClipFrames::kCapacity + 3; ++frame) frames.Save(frame * 16, 0x2000, {1, 0, 0, 0}, {});
    Same(NoClipFrames::kCapacity, frames.Count(), "captures never outgrow the table");
    Check(frames.Take(16, 0x2000, {}, &velocity) == NoClipFrame::Missing &&
              frames.Take((NoClipFrames::kCapacity + 3) * 16, 0x2000, {}, &velocity) == NoClipFrame::Found,
          "the oldest capture gives way to the newest");
    frames.Clear();
    Same(size_t{0}, frames.Count(), "Clear forgets every capture");
    frames.Save(0, 0x2000, {1, 0, 0, 0}, {});
    Check(frames.Take(0, 0x2000, {}, &velocity) == NoClipFrame::Missing, "a null frame is never matched");
}

void TestAvailabilityReasons() {
    Check(AvailabilityFor(0) == Availability::TreeNotReady, "no resolved cheat is a tree not ready");
    Check(AvailabilityFor(Bit(Cheat::CoinMultiplier)) == Availability::Partial, "the title screen is partial");
    Check(AvailabilityFor(kAllCheats) == Availability::Ready, "every cheat ready");
    Check(AvailabilityFor(kAllCheats & ~Bit(Cheat::CoinMagnet)) == Availability::Partial,
          "a withdrawn detour cheat leaves the others available");
    const std::string_view names[] = {
        AvailabilityName(Availability::UnsupportedPlatform), AvailabilityName(Availability::UnsupportedBuild),
        AvailabilityName(Availability::ExecutableRejected), AvailabilityName(Availability::TreeNotReady),
        AvailabilityName(Availability::NotStarted), AvailabilityName(Availability::NotChecked)};
    Check(names[0] == "unsupported platform" && names[1] == "unsupported game build" &&
              names[2] == "executable verification failed" && names[3] == "parameter tree not ready" &&
              names[4].starts_with("runtime initialization failed") && names[5] == "parameter tree not checked yet",
          "each unavailability has its own name");
    Check(AvailabilityFor(0) != Availability::NotChecked, "a checked tree is never reported as unchecked");
}

void TestMenuList() {
    Same(kMenuCheatCount, menu::kRowCount, "F10 menu has one row per gameplay cheat (11 rows, no Unlock All)");
    const uint32_t all = kAllCheats;
    menu::MenuList list;
    list.Open(all);
    Same(0, list.selected, "opens on the first row (Invincibility)");
    list.Step(1, all);
    Same(1, list.selected, "down moves to Infinite Glide");
    list.Step(-1, all);
    Same(0, list.selected, "up returns to first row");
    list.Step(-1, all);
    Same(static_cast<int>(kMenuCheatCount - 1), list.selected, "up wraps to last F10 row (One Hit Kill)");
    Same(static_cast<int>(Cheat::OneHitKill), static_cast<int>(CheatAtRow(static_cast<size_t>(list.selected))),
         "wrapped last F10 row is One Hit Kill");
    list.Step(1, all);
    Same(0, list.selected, "down wraps back to first row (Invincibility)");
    list.Open(Bit(Cheat::UnlockAllLevels));
    Same(-1, list.selected, "Unlock All alone does not open any F10 row");

    const uint32_t only_coin = Bit(Cheat::CoinMultiplier);
    list.Open(only_coin);
    Same(4, list.selected, "unavailable rows are skipped on open");
    list.Step(-1, only_coin);
    Same(4, list.selected, "single usable row wraps to itself going up");
    list.Step(1, only_coin);
    Same(4, list.selected, "single usable row wraps to itself going down");

    const uint32_t pair = Bit(Cheat::InfiniteHealth) | Bit(Cheat::MovementSpeed);
    list.Open(pair);
    Same(0, list.selected, "pair opens on Invincibility (row 0)");
    list.Step(1, pair);
    Same(3, list.selected, "skips unavailable rows to Movement Speed (row 3)");
    list.Step(1, pair);
    Same(0, list.selected, "wraps from row 3 back to row 0");

    list.Open(0);
    Same(-1, list.selected, "with nothing available no row is selected");
    list.Hover(0, 0);
    Same(-1, list.selected, "the mouse does not select an unavailable row");
    list.selected = 2;
    list.Clamp(Bit(Cheat::InfiniteGlide));
    Same(1, list.selected, "a row that turned unavailable clamps to the first usable row (Infinite Glide at row 1)");
    list.Hover(1, Bit(Cheat::InfiniteGlide));
    Same(1, list.selected, "the mouse selects a usable row");
}

void TestControllerPrompts() {
    using menu::ParsePreferredStyle;
    using menu::PromptActionLine;
    using menu::PromptStyle;
    using menu::ResolvePromptStyle;

    Same(PromptStyle::PlayStation, ParsePreferredStyle("ps"), "prefer ps");
    Same(PromptStyle::PlayStation, ParsePreferredStyle("ps5"), "prefer ps5");
    Same(PromptStyle::Xbox, ParsePreferredStyle("xbox"), "prefer xbox");
    Same(PromptStyle::Switch, ParsePreferredStyle("switch"), "prefer switch");
    Same(PromptStyle::Generic, ParsePreferredStyle("generic"), "prefer generic");
    Same(PromptStyle::Auto, ParsePreferredStyle("auto"), "prefer auto");
    Same(PromptStyle::Auto, ParsePreferredStyle(""), "prefer empty is auto");

    Same(PromptStyle::Xbox, ResolvePromptStyle(PromptStyle::Xbox, PromptStyle::Auto), "auto follows active Xbox");
    Same(PromptStyle::PlayStation, ResolvePromptStyle(PromptStyle::PlayStation, PromptStyle::Auto),
         "auto follows active PlayStation");
    Same(PromptStyle::Switch, ResolvePromptStyle(PromptStyle::Switch, PromptStyle::Auto),
         "auto follows active Switch");
    Same(PromptStyle::PlayStation, ResolvePromptStyle(PromptStyle::Keyboard, PromptStyle::PlayStation),
         "explicit PS preference applies when no pad active");
    Same(PromptStyle::Xbox, ResolvePromptStyle(PromptStyle::Keyboard, PromptStyle::Xbox),
         "explicit Xbox preference applies when no pad active");
    Same(PromptStyle::Keyboard, ResolvePromptStyle(PromptStyle::Keyboard, PromptStyle::Auto),
         "keyboard fallback when auto and no pad active");
    Same(PromptStyle::PlayStation, ResolvePromptStyle(PromptStyle::PlayStation, PromptStyle::Xbox),
         "switching active pad updates prompt immediately");

    using menu::FaceLabel;
    using menu::PromptButtons;
    using menu::ResolvePromptButtons;
    const auto footer = [](PromptStyle active, PromptButtons device, PromptStyle preferred, bool symbols) {
        return std::string(PromptActionLine(ResolvePromptButtons(active, device, preferred), symbols).data());
    };
    const PromptButtons unknown{};
    const PromptButtons xbox{FaceLabel::A, FaceLabel::B};
    const PromptButtons sony{FaceLabel::Cross, FaceLabel::Circle};
    const PromptButtons nintendo{FaceLabel::B, FaceLabel::A};

    Same(std::string("A confirm   B / F10 close"), footer(PromptStyle::Xbox, xbox, PromptStyle::Auto, true), "Xbox footer");
    Same(std::string("\xC3\x97 confirm   \xE2\x97\x8B / F10 close"),
         footer(PromptStyle::PlayStation, sony, PromptStyle::Auto, true), "PlayStation symbols footer");
    Same(std::string("Cross confirm   Circle / F10 close"),
         footer(PromptStyle::PlayStation, sony, PromptStyle::Auto, false), "PlayStation text footer without the glyphs");
    Same(std::string("B confirm   A / F10 close"), footer(PromptStyle::Switch, nintendo, PromptStyle::Auto, true),
         "Switch Pro: SOUTH is printed B, EAST is printed A");
    Same(std::string("A confirm   B / F10 close"), footer(PromptStyle::Generic, xbox, PromptStyle::Auto, true),
         "Generic footer");
    Same(std::string("B confirm   A / F10 close"), footer(PromptStyle::Generic, nintendo, PromptStyle::Auto, true),
         "a generic pad mapped with the Nintendo face style shows its own labels");
    Same(std::string("A confirm   X / F10 close"),
         footer(PromptStyle::Generic, {FaceLabel::A, FaceLabel::X}, PromptStyle::Auto, true),
         "a GameCube-style pad shows its own labels");
    Same(std::string("\xC3\x97 confirm   \xE2\x97\x8B / F10 close"),
         footer(PromptStyle::PlayStation, unknown, PromptStyle::Auto, true),
         "a pad SDL cannot label falls back to its family");
    Same(std::string("B confirm   A / F10 close"), footer(PromptStyle::Switch, unknown, PromptStyle::Auto, true),
         "Switch family fallback keeps the physical labels");
    Same(std::string("Enter confirm   Esc / F10 close"), footer(PromptStyle::Keyboard, unknown, PromptStyle::Auto, true),
         "Keyboard footer");
    Same(std::string("Enter confirm   Esc / F10 close"), footer(PromptStyle::Auto, unknown, PromptStyle::Auto, true),
         "no player yet: keyboard footer");
    Same(std::string("\xC3\x97 confirm   \xE2\x97\x8B / F10 close"),
         footer(PromptStyle::Keyboard, unknown, PromptStyle::PlayStation, true),
         "explicit PlayStation preference covers the keyboard player");
    Same(std::string("A confirm   B / F10 close"), footer(PromptStyle::PlayStation, xbox, PromptStyle::PlayStation, true),
         "the active pad's own labels win over the preference");

    // Auto: the pad last pressed becomes the active one; the footer follows each switch.
    std::string previous = footer(PromptStyle::Xbox, xbox, PromptStyle::Auto, true);
    for (const auto& [active, device, expected] :
         {std::tuple{PromptStyle::PlayStation, sony, "\xC3\x97 confirm   \xE2\x97\x8B / F10 close"},
          std::tuple{PromptStyle::Xbox, xbox, "A confirm   B / F10 close"},
          std::tuple{PromptStyle::Switch, nintendo, "B confirm   A / F10 close"},
          std::tuple{PromptStyle::Keyboard, unknown, "Enter confirm   Esc / F10 close"}}) {
        const std::string line = footer(active, device, PromptStyle::Auto, true);
        Same(std::string(expected), line, "device switch updates the footer");
        Check(line != previous, "each switch changes the footer");
        previous = line;
    }

    for (PromptStyle style : {PromptStyle::PlayStation, PromptStyle::Xbox, PromptStyle::Switch, PromptStyle::Generic}) {
        const PromptButtons buttons = menu::FamilyButtons(style);
        Check(buttons.Known() && buttons.confirm != buttons.close, "confirm and close are different buttons");
    }
    Same(FaceLabel::Cross, menu::FamilyButtons(PromptStyle::PlayStation).confirm, "PlayStation confirm is Cross (SOUTH)");
    Same(FaceLabel::Circle, menu::FamilyButtons(PromptStyle::PlayStation).close, "PlayStation close is Circle (EAST)");
    Same(FaceLabel::A, menu::FamilyButtons(PromptStyle::Xbox).confirm, "Xbox confirm is A (SOUTH)");
    Same(FaceLabel::B, menu::FamilyButtons(PromptStyle::Xbox).close, "Xbox close is B (EAST)");
}

std::vector<menu::Command> Collect(menu::NavInput& nav, double now) {
    std::array<menu::Command, 8> out{};
    const size_t count = nav.Poll(now, &out);
    return std::vector<menu::Command>(out.begin(), out.begin() + static_cast<std::ptrdiff_t>(count));
}

void TestNavigation() {
    using menu::Command;
    using menu::Input;
    menu::NavInput nav;
    nav.Press(Input::Down, false, 0.0);
    auto commands = Collect(nav, 0.0);
    Check(commands.size() == 1 && commands[0] == Command::Down, "a D-pad press is one command");
    Check(Collect(nav, 0.10).empty(), "no repeat before the delay");
    Check(Collect(nav, 0.30).empty(), "still held, still no repeat");
    commands = Collect(nav, 0.46);
    Check(commands.size() == 1 && commands[0] == Command::Down, "the first repeat follows the delay");
    Check(Collect(nav, 0.50).empty(), "repeats are spaced");
    commands = Collect(nav, 0.61);
    Check(commands.size() == 1, "the next repeat");
    nav.Release(Input::Down, false);
    Check(Collect(nav, 5.0).empty(), "released: nothing more");
    Check(!nav.AnyHeld(), "nothing held after release");

    nav.Press(Input::Right, false, 10.0);
    Check(Collect(nav, 10.0).size() == 1, "Right changes once");
    Check(Collect(nav, 10.5).empty(), "a held Right does not change again within half a second");
    nav.Release(Input::Right, false);

    nav.Press(Input::Confirm, false, 20.0);
    Check(Collect(nav, 20.0).size() == 1, "Confirm once");
    Check(Collect(nav, 30.0).empty(), "Confirm never repeats");
    nav.Press(Input::Confirm, false, 31.0);
    Check(Collect(nav, 31.0).empty(), "a repeated key-down of a held Confirm is not another press");
    nav.Release(Input::Confirm, false);
    nav.Press(Input::Close, false, 40.0);
    commands = Collect(nav, 40.0);
    Check(commands.size() == 1 && commands[0] == Command::Close, "Close");
    nav.Release(Input::Close, false);

    nav.Clear();
    nav.Stick(0.2f, 0.0f, 50.0);
    Check(Collect(nav, 50.0).empty(), "the left stick inside the deadzone does nothing");
    nav.Stick(0.0f, 0.6f, 50.1);
    commands = Collect(nav, 50.1);
    Check(commands.size() == 1 && commands[0] == Command::Down, "the left stick pushed down selects the next row");
    nav.Stick(0.0f, 0.45f, 50.2);
    Check(Collect(nav, 50.2).empty(), "a stick easing off between the thresholds does not chatter");
    nav.Stick(0.0f, 0.3f, 50.3);
    nav.Stick(0.0f, 0.6f, 50.4);
    Check(Collect(nav, 50.4).size() == 1, "releasing below the threshold and pushing again is a new press");
    nav.Stick(0.0f, 0.0f, 50.5);
    Check(!nav.AnyHeld(), "the stick at rest holds nothing");
    nav.Stick(-0.9f, 0.0f, 51.0);
    commands = Collect(nav, 51.0);
    Check(commands.size() == 1 && commands[0] == Command::Left, "the left stick pushed left lowers the value");
    nav.Stick(0.0f, 0.0f, 51.1);

    nav.Press(Input::Down, false, 60.0);
    nav.Stick(0.0f, 0.9f, 60.0);
    Check(Collect(nav, 60.0).size() == 1, "the D-pad and the stick together are one press");
    nav.Release(Input::Down, false);
    Check(nav.AnyHeld(), "the stick still holds the direction");
    nav.Stick(0.0f, 0.0f, 60.5);
    Check(!nav.AnyHeld(), "both released");
}

void TestLifecycle() {
    menu::Lifecycle life;
    Check(!life.Captures() && !life.Visible(), "closed at the start");
    Check(life.Open() && life.Visible() && life.Captures(), "F10 opens");
    Check(!life.Open(), "opening twice does nothing");
    Check(life.RequestClose(), "B starts closing");
    Check(!life.Visible() && life.Captures(), "closing: hidden but still capturing input");
    Check(!life.Step(true, 1.0), "a held button keeps the game out");
    Check(!life.Step(true, 1.5), "still held");
    Check(life.Step(false, 1.6) && !life.Captures(), "released: the game gets its input back");
    Check(!life.Step(false, 2.0), "stepping while closed does nothing");

    life.Open();
    life.RequestClose();
    Check(!life.Step(true, 10.0), "closing waits");
    Check(life.Step(true, 11.1), "a button that is never reported released times out");
    Check(life.Open() && life.Toggle() && life.state() == menu::MenuState::Closing, "F10 closes an open menu");
    Check(!life.Toggle(), "F10 while closing does nothing");
    life.Step(false, 20.0);
    Check(life.Toggle() && life.Visible(), "F10 reopens after the close completed");
    Check(life.ForceClose() && !life.Captures(), "a lost window focus closes at once");
    Check(!life.ForceClose(), "force close of a closed menu does nothing");
}

void TestHeldInputs() {
    menu::HeldInputs held;
    Check(!held.Any(), "nothing held");
    held.PadButton(3, 1, true);
    held.KeyboardKey(41, true);
    held.MouseButton(1, true);
    held.PadAxis(3, 0, 0.9f);
    Check(held.Any(), "buttons, keys, mouse and stick are tracked");
    held.PadButton(3, 1, false);
    held.KeyboardKey(41, false);
    held.MouseButton(1, false);
    Check(held.Any(), "the stick is still out");
    held.PadAxis(3, 0, 0.1f);
    Check(!held.Any(), "everything released");
    held.PadButton(4, 0, true);
    held.PadAxis(4, 1, -0.8f);
    held.PadButton(5, 0, true);
    held.ForgetPad(4);
    Check(held.Any(), "another pad is still held");
    held.PadButton(5, 0, false);
    Check(!held.Any(), "an unplugged pad cannot block the game");
    held.PadButton(1, 1, true);
    held.Clear();
    Check(!held.Any(), "clear");
    Check(!menu::InputReleased(true, 0.5) && menu::InputReleased(true, menu::kReleaseTimeoutSeconds) &&
              menu::InputReleased(false, 0.0),
          "release rule");
}

void TestLayout() {
    using menu::ComputeLayout;
    const float h1080 = 1080.0f;
    const auto hidden = ComputeLayout(1920.0f, h1080, 0.0f);
    Same(12.0f, hidden.top, "FPS hidden: the same top margin as the overlay");
    Same(1920.0f - 12.0f, hidden.x + hidden.width, "FPS hidden: the right edges align at the overlay margin");

    const float compact_bottom = 12.0f + 118.0f;
    const auto compact = ComputeLayout(1920.0f, h1080, compact_bottom);
    Check(compact.top >= compact_bottom + compact.gap - 0.001f, "below the compact overlay");
    Check(compact.top < compact_bottom + 2.0f * compact.gap, "and immediately below it");
    Same(hidden.x, compact.x, "same right edge with and without the overlay");

    const float detailed_bottom = 12.0f + 560.0f;
    const auto detailed = ComputeLayout(1920.0f, h1080, detailed_bottom);
    Check(detailed.top >= detailed_bottom + detailed.gap - 0.001f, "below the detailed overlay");
    Check(detailed.top + 120.0f <= h1080, "the detailed overlay still leaves room");
    Check(detailed.max_height <= h1080 - detailed.top - detailed.margin + 0.001f, "the menu never leaves the screen");

    const auto low = ComputeLayout(1920.0f, 720.0f, 700.0f);
    Check(low.top + low.max_height <= 720.0f - low.margin + 0.001f || low.max_height == menu::kMenuMinHeight * low.scale,
          "when the overlay leaves no room the menu keeps a minimum and stays on screen");
    Check(low.top <= 720.0f - low.margin - menu::kMenuMinHeight * low.scale + 0.001f, "the top is pulled up to fit the minimum");

    const auto resized = ComputeLayout(1280.0f, 720.0f, 0.0f);
    Check(resized.scale < hidden.scale, "the scale follows the resolution");
    Same(1280.0f - resized.margin, resized.x + resized.width, "a new resolution realigns the right edge");
    const auto big = ComputeLayout(3840.0f, 2160.0f, 0.0f);
    Same(1.5f, big.scale, "the scale is capped like the overlay's");
    const auto tiny = ComputeLayout(200.0f, 300.0f, 0.0f);
    Check(tiny.width <= 200.0f - 2.0f * tiny.margin + 0.001f, "a narrow window shrinks the menu");
    Check(tiny.x >= 0.0f, "and keeps it on screen");

    Same(0.0f, menu::ScrollToShowRow(10.0f, 30.0f, 0.0f, 100.0f), "a visible row does not scroll");
    Same(-5.0f, menu::ScrollToShowRow(-5.0f, 15.0f, 0.0f, 100.0f), "a row above scrolls up");
    Same(20.0f, menu::ScrollToShowRow(90.0f, 120.0f, 0.0f, 100.0f), "a row below scrolls down");

    // Static layout and 11-row navigation validation for 100%, 150%, and 225% display scales.
    struct ScaleCase {
        const char* name;
        float width;
        float height;
        float overlay_bottom;
    };
    const ScaleCase cases[] = {
        {"100%", 1920.0f, 1080.0f, 130.0f},
        {"150%", 2880.0f, 1620.0f, 195.0f},
        {"225%", 4320.0f, 2430.0f, 292.5f},
    };
    for (const ScaleCase& sc : cases) {
        const auto l = ComputeLayout(sc.width, sc.height, sc.overlay_bottom);
        Check(l.x >= l.margin && l.x + l.width <= sc.width - l.margin + 0.001f, sc.name);
        Check(l.top >= sc.overlay_bottom + l.gap - 0.001f && l.top + l.max_height <= sc.height - l.margin + 0.001f, sc.name);
        const float estimated_rows_height = (static_cast<float>(menu::kRowCount) * 26.0f + 120.0f) * l.scale;
        Check(estimated_rows_height <= l.max_height, sc.name);
    }
    menu::MenuList nav_list;
    nav_list.Open(kAllCheats);
    Same(0, nav_list.selected, "11-row F10 navigation starts at row 0");
    for (size_t i = 1; i < menu::kRowCount; ++i) {
        nav_list.Step(1, kAllCheats);
        Same(static_cast<int>(i), nav_list.selected, "11-row F10 navigation steps through every row");
    }
    Same(static_cast<int>(Cheat::OneHitKill), static_cast<int>(CheatAtRow(static_cast<size_t>(nav_list.selected))),
         "last F10 row is One Hit Kill");
    nav_list.Step(1, kAllCheats);
    Same(0, nav_list.selected, "11-row F10 navigation wraps back to row 0");
}

bool ReadFile(const std::string& path, std::vector<unsigned char>* data) {
    std::ifstream file(path, std::ios::binary);
    if (!file) return false;
    file.seekg(0, std::ios::end);
    const auto size = file.tellg();
    if (size <= 0) return false;
    data->resize(static_cast<size_t>(size));
    file.seekg(0, std::ios::beg);
    file.read(reinterpret_cast<char*>(data->data()), static_cast<std::streamsize>(size));
    return file.good() || file.eof();
}

uint16_t U16(const std::vector<unsigned char>& data, size_t offset) {
    return static_cast<uint16_t>(data[offset] | (data[offset + 1] << 8));
}

uint32_t U32(const std::vector<unsigned char>& data, size_t offset) {
    return static_cast<uint32_t>(data[offset]) | (static_cast<uint32_t>(data[offset + 1]) << 8) |
           (static_cast<uint32_t>(data[offset + 2]) << 16) | (static_cast<uint32_t>(data[offset + 3]) << 24);
}

uint64_t U64(const std::vector<unsigned char>& data, size_t offset) {
    uint64_t value = 0;
    std::memcpy(&value, data.data() + offset, sizeof(value));
    return value;
}

struct Section {
    std::string name;
    uint32_t virtual_address = 0;
    uint32_t virtual_size = 0;
    uint32_t raw_size = 0;
    uint32_t raw_pointer = 0;
    uint32_t characteristics = 0;
};

// A relinked executable as the loader maps it: a PE's sections or an ELF's PT_LOAD segments, both
// addressed from the same image base (0x3f0000; the guest code starts 0x10000 above it).
struct ImageFile {
    std::vector<unsigned char> data;
    bool elf = false;
    uint64_t image_base = 0;
    uint32_t size_of_image = 0;
    std::vector<Section> sections;
    std::vector<uint64_t> symbolic;  // RVAs ld.so fills from symbols; their file bytes are not what runs

    bool Load(const std::string& path) {
        if (!ReadFile(path, &data) || data.size() < 0x200) return false;
        if (data[0] == 'M' && data[1] == 'Z') return LoadPe();
        if (std::memcmp(data.data(), "\x7f" "ELF", 4) == 0) return LoadElf();
        return false;
    }

    bool LoadPe() {
        const size_t pe = U32(data, 0x3c);
        if (pe + 24 > data.size() || std::memcmp(data.data() + pe, "PE\0\0", 4) != 0) return false;
        const size_t coff = pe + 4;
        const uint16_t section_count = U16(data, coff + 2);
        const uint16_t optional_size = U16(data, coff + 16);
        const size_t optional = coff + 20;
        if (optional + optional_size > data.size() || U16(data, optional) != 0x20b) return false;
        image_base = U64(data, optional + 24);
        size_of_image = U32(data, optional + 56);
        const size_t section_table = optional + optional_size;
        sections.clear();
        for (uint16_t i = 0; i < section_count; ++i) {
            const size_t entry = section_table + i * 40;
            if (entry + 40 > data.size()) return false;
            Section section;
            section.name.assign(reinterpret_cast<const char*>(data.data() + entry), strnlen(reinterpret_cast<const char*>(data.data() + entry), 8));
            section.virtual_size = U32(data, entry + 8);
            section.virtual_address = U32(data, entry + 12);
            section.raw_size = U32(data, entry + 16);
            section.raw_pointer = U32(data, entry + 20);
            section.characteristics = U32(data, entry + 36);
            sections.push_back(section);
        }
        return true;
    }

    // ET_EXEC x86-64 without relocations; the base is derived the way the runtime derives it.
    bool LoadElf() {
        if (data[4] != 2 || data[5] != 1 || U16(data, 0x10) != 2 || U16(data, 0x12) != 62) return false;
        const uint64_t phoff = U64(data, 0x20);
        const uint16_t phentsize = U16(data, 0x36);
        const uint16_t phnum = U16(data, 0x38);
        if (phentsize != 56 || phoff + uint64_t{phnum} * 56 > data.size()) return false;
        elf = true;
        uint64_t code = 0;
        struct Segment {
            uint32_t flags;
            uint64_t offset, vaddr, filesz, memsz;
        };
        std::vector<Segment> loads;
        for (uint16_t i = 0; i < phnum; ++i) {
            const size_t entry = static_cast<size_t>(phoff) + i * 56u;
            if (U32(data, entry) != 1 || U64(data, entry + 40) == 0) continue;
            const Segment segment{U32(data, entry + 4), U64(data, entry + 8), U64(data, entry + 16), U64(data, entry + 32),
                                  U64(data, entry + 40)};
            loads.push_back(segment);
            if ((segment.flags & 1u) != 0 && (code == 0 || segment.vaddr < code)) code = segment.vaddr;
        }
        if (code < 0x20000 || (code & 0xffff) != 0) return false;
        image_base = code - 0x10000;
        uint64_t end = 0;
        sections.clear();
        for (const Segment& segment : loads) {
            if (segment.vaddr < image_base) return false;
            Section section;
            section.name = "PT_LOAD";
            section.virtual_address = static_cast<uint32_t>(segment.vaddr - image_base);
            section.virtual_size = static_cast<uint32_t>(segment.memsz);
            section.raw_size = static_cast<uint32_t>(segment.filesz);
            section.raw_pointer = static_cast<uint32_t>(segment.offset);
            section.characteristics = ((segment.flags & 1u) != 0 ? kSectionExecute : 0u) |
                                      ((segment.flags & 4u) != 0 ? kSectionRead : 0u) |
                                      ((segment.flags & 2u) != 0 ? kSectionWrite : 0u);
            sections.push_back(section);
            end = std::max(end, segment.vaddr + segment.memsz - image_base);
        }
        size_of_image = static_cast<uint32_t>(end);
        return ApplyRelativeRelocations(phoff, phnum);
    }

    // The vtables are zero in the ELF file: ld.so fills them from R_X86_64_RELATIVE entries before the
    // game runs, so the runtime sees what this writes.
    bool ApplyRelativeRelocations(uint64_t phoff, uint16_t phnum) {
        uint64_t dynamic = 0, dynamic_size = 0;
        for (uint16_t i = 0; i < phnum; ++i) {
            const size_t entry = static_cast<size_t>(phoff) + i * 56u;
            if (U32(data, entry) != 2) continue;
            dynamic = U64(data, entry + 8);
            dynamic_size = U64(data, entry + 32);
        }
        if (dynamic == 0) return true;
        if (dynamic + dynamic_size > data.size()) return false;
        uint64_t rela = 0, rela_size = 0, rela_entry = 24;
        for (uint64_t at = dynamic; at + 16 <= dynamic + dynamic_size; at += 16) {
            const uint64_t tag = U64(data, static_cast<size_t>(at));
            const uint64_t value = U64(data, static_cast<size_t>(at) + 8);
            if (tag == 0) break;
            if (tag == 7) rela = value;
            if (tag == 8) rela_size = value;
            if (tag == 9) rela_entry = value;
        }
        if (rela == 0 || rela_size == 0) return true;
        const int64_t table = rela >= image_base ? Offset(static_cast<uint32_t>(rela - image_base)) : -1;
        if (table < 0 || rela_entry != 24 || static_cast<uint64_t>(table) + rela_size > data.size()) return false;
        for (uint64_t at = static_cast<uint64_t>(table); at < static_cast<uint64_t>(table) + rela_size; at += 24) {
            const uint64_t where = U64(data, static_cast<size_t>(at));
            if (where < image_base) continue;
            if ((U64(data, static_cast<size_t>(at) + 8) & 0xffffffffu) != 8) {
                symbolic.push_back(where - image_base);
                continue;
            }
            const int64_t target = Offset(static_cast<uint32_t>(where - image_base));
            if (target < 0 || static_cast<size_t>(target) + 8 > data.size()) continue;
            std::memcpy(data.data() + target, data.data() + at + 16, 8);
        }
        return true;
    }

    int64_t Offset(uint32_t rva) const {
        for (const Section& section : sections) {
            const uint32_t size = std::max(section.virtual_size, section.raw_size);
            if (rva < section.virtual_address || rva >= section.virtual_address + size) continue;
            const uint32_t delta = rva - section.virtual_address;
            if (delta >= section.raw_size) return -1;
            const uint64_t offset = static_cast<uint64_t>(section.raw_pointer) + delta;
            return offset < data.size() ? static_cast<int64_t>(offset) : -1;
        }
        return -1;
    }

    bool FindString(const std::string& needle) const {
        return std::search(data.begin(), data.end(), needle.begin(), needle.end()) != data.end();
    }

    std::vector<ImageSection> Layout() const {
        std::vector<ImageSection> layout;
        for (const Section& section : sections) layout.push_back({section.virtual_address, section.virtual_size, section.characteristics});
        return layout;
    }

    bool Relocated(uint32_t rva, size_t length) const {
        for (const uint64_t at : symbolic) {
            if (at + 8 > rva && at < uint64_t{rva} + length) return true;
        }
        return false;
    }

    bool Matches(const ImageBytes& check) const {
        const int64_t offset = Offset(check.rva);
        const size_t length = CheckLength(check);
        return offset >= 0 && !Relocated(check.rva, length) && static_cast<size_t>(offset) + length <= data.size() &&
               ImageBytesMatch(check, data.data() + offset, length);
    }
};

void CheckSignature(const ImageFile& image, uint32_t rva, std::initializer_list<unsigned char> bytes, const char* name) {
    const std::vector<unsigned char> expected(bytes);
    const int64_t offset = image.Offset(rva);
    Check(offset >= 0 && static_cast<size_t>(offset) + expected.size() <= image.data.size() &&
              std::memcmp(image.data.data() + offset, expected.data(), expected.size()) == 0,
          name);
}

// A little-endian disp32 at `offset` of an instruction at `rva`, as the RVA it addresses.
uint32_t RipTarget(const ImageFile& image, uint32_t rva, size_t instruction_length, size_t disp_offset) {
    const int64_t offset = image.Offset(rva);
    if (offset < 0) return 0;
    int32_t displacement = 0;
    std::memcpy(&displacement, image.data.data() + offset + disp_offset, sizeof(displacement));
    return static_cast<uint32_t>(rva + instruction_length + static_cast<int64_t>(displacement));
}

uint32_t CallTarget(const ImageFile& image, uint32_t rva) {
    const int64_t offset = image.Offset(rva);
    if (offset < 0 || image.data[static_cast<size_t>(offset)] != 0xe8) return 0;
    return RipTarget(image, rva, 5, 1);
}

// The string a `lea rsi, [rip+disp32]` at `rva` points to.
std::string LeaString(const ImageFile& image, uint32_t rva) {
    const int64_t offset = image.Offset(rva);
    if (offset < 0 || std::memcmp(image.data.data() + offset, "\x48\x8d\x35", 3) != 0) return {};
    const int64_t text = image.Offset(RipTarget(image, rva, 7, 3));
    if (text < 0) return {};
    const char* begin = reinterpret_cast<const char*>(image.data.data() + text);
    return std::string(begin, strnlen(begin, image.data.size() - static_cast<size_t>(text)));
}

struct Call {
    uint32_t site;
    uint32_t target;
};

struct Lea {
    uint32_t site;
    const char* text;
    const char* meaning;
};

// What each build's code says about the objects the runtime touches, found by reading the constructors,
// the getters and their callers. Only addresses and struct offsets differ between the builds.
struct BuildFacts {
    std::string_view title;
    Call hero_ctor, move_ctor, speed_ctor, jump_ctor, second_jump_ctor, collision_ctor;
    std::array<Lea, 17> names;
    Call jump_min_read, jump_max_read, max_speed_read, max_speed_y_read;
    uint32_t jump_sqrt;
    uint32_t max_speed_store;
    uint8_t max_speed_store_offset;  // the low byte of the controller offset 0xdXX
    uint32_t coin_clamp, coin_total_clamp, coin_flush;
    Call dispatcher_only_once, dispatcher_type, dispatcher_double_jump;
    Call double_jump_velocity;
    Call collision_step;
    std::array<uint32_t, 3> resolver_calls;
    uint32_t resolver;
    std::array<uint32_t, 4> coin_vtables;
    std::array<uint32_t, 2> lazy_blocks;  // globals of blocks only an unused path builds; 0 when none is known
};

constexpr BuildFacts kFacts[] = {
    {"PPSA21567",
     {0x01d14e1au, 0x01d21480u}, {0x01d233aau, 0x01d34850u}, {0x01d35224u, 0x01d36b10u}, {0x01d233ebu, 0x01d43c70u},
     {0x01d2346du, 0x01d48430u}, {0x060f834fu, 0x01d35670u},
     {{{0x01d21498u, "Hero", "Hero constructor names its group"},
       {0x01d34868u, "Move", "Move constructor names its group"},
       {0x01d36b28u, "Speed", "Speed constructor names its group"},
       {0x01d36b74u, "BaseSpeed", "Speed+0x50 is BaseSpeed"},
       {0x01d36bfeu, "MaxSpeed", "Speed+0x60 is MaxSpeed"},
       {0x01d43c88u, "Jump", "Jump constructor names its group"},
       {0x01d43d53u, "HeightMin", "Jump+0x60 is HeightMin"},
       {0x01d43dd9u, "HeightMax", "Jump+0x70 is HeightMax"},
       {0x01d43e54u, "MaxSpeedY", "Jump+0x80 is MaxSpeedY"},
       {0x01d4844bu, "SecondJump", "SecondJump constructor names its group"},
       {0x01d48475u, "Type", "SecondJump+0x50 is Type"},
       {0x01d484f0u, "HeroSecondJumpType::kNone, HeroSecondJumpType::kHover, HeroSecondJumpType::kDoubleJump, HeroSecondJumpType::kFlipJump",
        "kDoubleJump is enumerator 2"},
       {0x01d486dfu, "OnlyOnce", "SecondJump+0x60 is OnlyOnce"},
       {0x01d48913u, "DoubleJump", "DoubleJump constructor names its group"},
       {0x01d48958u, "VelocityY", "DoubleJump+0x50 is VelocityY"},
       {0x01d35688u, "Collision", "Move.Collision constructor names its group"},
       {0x01d356d4u, "CastCount", "Move.Collision+0x50 is CastCount"}}},
     {0x04493d7eu, 0x044963e0u}, {0x04493da8u, 0x044964d0u}, {0x060e8b48u, 0x060f39b0u}, {0x061a4c0cu, 0x06189670u},
     0x04493d94u, 0x060e8b4du, 0x28,
     0x05971c4cu, 0x05971c58u, 0x05971be0u,
     {0x06144e22u, 0x044d6ec0u}, {0x06144e71u, 0x061451f0u}, {0x06144ec9u, 0x06145630u},
     {0x0616aa74u, 0x0436c7a0u},
     {0x060f7a75u, 0x060f8490u},
     {0x060f8c77u, 0x060f8c8fu, 0x060f8ca7u}, 0x03044d30u,
     {0x08c4af28u, 0x08c4b1e0u, 0x08c4b498u, 0x08c4b750u},
     {0x0f35fce0u, 0x0f360250u}},
    {"PPSA21564",
     {0x0211443du, 0x02121210u}, {0x0212313au, 0x021331f0u}, {0x02133bc4u, 0x021354b0u}, {0x0212317bu, 0x02142610u},
     {0x021231fdu, 0x021468c0u}, {0x06127bbfu, 0x02134010u},
     {{{0x02121228u, "Hero", "Hero constructor names its group"},
       {0x02133208u, "Move", "Move constructor names its group"},
       {0x021354c8u, "Speed", "Speed constructor names its group"},
       {0x02135514u, "BaseSpeed", "Speed+0x50 is BaseSpeed"},
       {0x0213559eu, "MaxSpeed", "Speed+0x60 is MaxSpeed"},
       {0x02142628u, "Jump", "Jump constructor names its group"},
       {0x021426f3u, "HeightMin", "Jump+0x60 is HeightMin"},
       {0x02142779u, "HeightMax", "Jump+0x70 is HeightMax"},
       {0x021427f4u, "MaxSpeedY", "Jump+0x80 is MaxSpeedY"},
       {0x021468dbu, "SecondJump", "SecondJump constructor names its group"},
       {0x02146905u, "Type", "SecondJump+0x50 is Type"},
       {0x02146980u, "HeroSecondJumpType::kNone, HeroSecondJumpType::kHover, HeroSecondJumpType::kDoubleJump, HeroSecondJumpType::kFlipJump",
        "kDoubleJump is enumerator 2"},
       {0x02146b6fu, "OnlyOnce", "SecondJump+0x60 is OnlyOnce"},
       {0x02146da3u, "DoubleJump", "DoubleJump constructor names its group"},
       {0x02146de8u, "VelocityY", "DoubleJump+0x50 is VelocityY"},
       {0x02134028u, "Collision", "Move.Collision constructor names its group"},
       {0x02134074u, "CastCount", "Move.Collision+0x50 is CastCount"}}},
     {0x04480eceu, 0x04483520u}, {0x04480ef8u, 0x04483610u}, {0x06118648u, 0x06123220u}, {0x061d17fcu, 0x061b61f0u},
     0x04480ee4u, 0x0611864du, 0x18,
     0x05988eecu, 0x05988ef8u, 0x05988e80u,
     {0x06171c52u, 0x044c3e70u}, {0x06171ca1u, 0x06172020u}, {0x06171cf9u, 0x06172460u},
     {0x06197484u, 0x04366440u},
     {0x061272e5u, 0x06127d00u},
     {0x061284e7u, 0x061284ffu, 0x06128517u}, 0x02fec440u,
     {0x08c31c60u, 0x08c31f08u, 0x08c321b0u, 0x08c32458u},
     {0u, 0u}},
};

const BuildFacts* FactsFor(const BuildProfile& profile) {
    for (const BuildFacts& facts : kFacts) {
        if (facts.title == profile.title) return &facts;
    }
    return nullptr;
}

const ImageBytes* CheckNamed(std::span<const ImageBytes> checks, std::string_view name) {
    for (const ImageBytes& check : checks) {
        if (name == check.name) return &check;
    }
    return nullptr;
}

const ImageBytes* HookCheckNamed(const BuildProfile& profile, std::string_view name) {
    for (const HookCheck& check : profile.hook_checks) {
        if (name == check.bytes.name) return &check.bytes;
    }
    return nullptr;
}

// The profile whose every image check this file holds; the runtime picks it the same way.
const BuildProfile* MatchingProfile(const ImageFile& image) {
    for (const BuildProfile& profile : kProfiles) {
        bool all = true;
        for (const ImageBytes& check : profile.image_checks) all = all && image.Matches(check);
        if (all) return &profile;
    }
    return nullptr;
}

// Everything the runtime assumes about the game, read back from the real executable: the same tables
// it checks in memory, the lazily built roots, and the layout facts the constructors encode.
void TestStaticImage(const std::string& path) {
    ImageFile image;
    if (!image.Load(path)) {
        std::printf("SKIP static image: %s not found or not a relinked executable\n", path.c_str());
        return;
    }
    Same(uint64_t{0x3f0000}, image.image_base, "image base");
    const std::vector<ImageSection> layout = image.Layout();
    bool has_amdstub = false;
    for (const Section& section : image.sections) has_amdstub = has_amdstub || section.name == ".amdstub";
    const BuildProfile* profile = MatchingProfile(image);
    Check(profile != nullptr, "the executable is one supported build, every image check included");
    if (profile == nullptr) {
        for (const BuildProfile& candidate : kProfiles) {
            for (const ImageBytes& check : candidate.image_checks) {
                if (!image.Matches(check)) std::fprintf(stderr, "  %.*s: %s does not match\n", static_cast<int>(candidate.title.size()),
                                                         candidate.title.data(), check.name);
            }
        }
        std::printf("MATRIX|unknown|%s|%s|FAIL\n", image.elf ? "ELF" : "PE", path.c_str());
        return;
    }
    for (const BuildProfile& other : kProfiles) {
        if (&other == profile) continue;
        int other_matches = 0;
        for (const ImageBytes& check : other.image_checks) other_matches += image.Matches(check) ? 1 : 0;
        Check(other_matches < static_cast<int>(other.image_checks.size()), "no executable passes another build's checks");
    }
    const BuildFacts* facts = FactsFor(*profile);
    Check(facts != nullptr, "every profile has its static facts");
    if (facts == nullptr) return;
    const BuildGlobals& globals = profile->globals;
    const ImageProblem placement = ImageLayoutProblem(layout, image.size_of_image, profile->image_checks);
    Check(placement.reason == nullptr, "the code and globals sit in sections with the protection they need");
    int matched = 0;
    for (const ImageBytes& check : profile->image_checks) {
        const bool match = image.Matches(check);
        Check(match, check.name);
        matched += match ? 1 : 0;
    }
    std::printf("IMAGE|%s|build=%.*s|format=%s|SizeOfImage=0x%x|sections=%zu|amdstub=%s|layout=%s|signatures=%d/%zu\n", path.c_str(),
                static_cast<int>(profile->title.size()), profile->title.data(), image.elf ? "ELF" : "PE", image.size_of_image,
                image.sections.size(), has_amdstub ? "yes" : "no", placement.reason == nullptr ? "ok" : placement.item, matched,
                profile->image_checks.size());

    // Each root is a global pointer that the game's Hero constructors and lazy accessors fill.
    const std::pair<const char*, uint32_t> roots[] = {
        {"Hero global store", globals.hero}, {"Hero Move global store", globals.move}, {"Hero Speed global store", globals.speed},
        {"Hero Jump global store", globals.jump}, {"Hover global store", globals.hover},
        {"GameManager global load", globals.game_manager}, {"SecondJump global store", globals.second_jump}};
    for (const auto& [name, global] : roots) {
        const ImageBytes* check = CheckNamed(profile->image_checks, name);
        Check(check != nullptr && RipTarget(image, check->rva, 7, 3) == global, name);
    }

    // The float getters read the global, a member pointer, then the node: the same member offsets
    // the constructors store (Speed +0x50 / +0x60, Jump +0x60 / +0x70 / +0x80, Hover +0x70 / +0x50).
    const std::pair<const char*, uint32_t> getters[] = {
        {"Speed.BaseSpeed getter", globals.speed}, {"Speed.MaxSpeed getter", globals.speed},
        {"Jump.HeightMin getter", globals.jump},   {"Jump.HeightMax getter", globals.jump},
        {"Jump.MaxSpeedY getter", globals.jump},   {"Hover.MaxDuration getter", globals.hover},
        {"Hover.Continuous getter", globals.hover}, {"SecondJump.OnlyOnce getter", globals.second_jump},
        {"SecondJump.Type getter", globals.second_jump}};
    for (const auto& [name, global] : getters) {
        const ImageBytes* check = CheckNamed(profile->image_checks, name);
        Check(check != nullptr && RipTarget(image, check->rva, 7, 3) == global, name);
    }

    // Each Hero global is published right after its constructor returns, and each constructor names its
    // node and members.
    Same(facts->hero_ctor.target, CallTarget(image, facts->hero_ctor.site), "Hero global holds the Hero constructor's object");
    Same(facts->move_ctor.target, CallTarget(image, facts->move_ctor.site), "Hero Move global holds the Move constructor's object");
    Same(facts->speed_ctor.target, CallTarget(image, facts->speed_ctor.site), "Hero Speed global holds the Speed constructor's object");
    Same(facts->jump_ctor.target, CallTarget(image, facts->jump_ctor.site), "Hero Jump global holds the Jump constructor's object");
    Same(facts->second_jump_ctor.target, CallTarget(image, facts->second_jump_ctor.site),
         "SecondJump global holds the SecondJump constructor's object");
    Same(facts->collision_ctor.target, CallTarget(image, facts->collision_ctor.site),
         "Hero Move.Collision global holds its constructor's object");
    for (const Lea& lea : facts->names) {
        const std::string text = LeaString(image, lea.site);
        Check(std::string_view(lea.text).find("::") != std::string_view::npos ? text.starts_with(lea.text) : text == lea.text, lea.meaning);
    }
    for (const uint32_t lazy : facts->lazy_blocks) {
        if (lazy == 0) continue;
        for (const ImageBytes& check : profile->image_checks) {
            Check(check.global_rva != lazy, "the runtime never reads the lazily built Player.Move block");
        }
    }

    // Gameplay consumers: the jump launch turns the heights into a speed with a square root, and the
    // movement update copies MaxSpeed into the hero controller every step.
    Same(facts->jump_min_read.target, CallTarget(image, facts->jump_min_read.site), "the jump launch reads HeightMin");
    CheckSignature(image, facts->jump_sqrt, {0xc5, 0xfa, 0x51, 0xc0}, "the jump launch takes sqrt of the height term");
    Same(facts->jump_max_read.target, CallTarget(image, facts->jump_max_read.site), "the jump launch reads HeightMax");
    Same(facts->max_speed_read.target, CallTarget(image, facts->max_speed_read.site), "the movement update reads MaxSpeed");
    CheckSignature(image, facts->max_speed_store, {0xc5, 0xfa, 0x11, 0x83, facts->max_speed_store_offset, 0x0d, 0x00, 0x00},
                   "the movement update stores MaxSpeed into the controller");
    Same(facts->max_speed_y_read.target, CallTarget(image, facts->max_speed_y_read.site), "the hero air update reads MaxSpeedY");
    const ImageBytes* min_getter = CheckNamed(profile->image_checks, "Jump.HeightMin getter");
    Check(min_getter != nullptr && min_getter->rva - facts->jump_min_read.target == 0x15, "HeightMin is the checked getter");

    // CoinCounter: StoreCoins moves temp into total; the clamps are the game's own 99999.
    CheckSignature(image, facts->coin_clamp, {0xb8, 0x9f, 0x86, 0x01, 0x00}, "CoinCounter 99999 clamp");
    CheckSignature(image, facts->coin_total_clamp, {0x81, 0xfa, 0x9f, 0x86, 0x01, 0x00}, "CoinCounter total clamp");
    CheckSignature(image, facts->coin_flush, {0x8b, 0x4f, 0x04, 0x85, 0xc9}, "CoinCounter flush reads temp at +4");

    // The second-jump dispatcher: OnlyOnce, then Type; type 2 runs the double-jump action.
    Same(facts->dispatcher_only_once.target, CallTarget(image, facts->dispatcher_only_once.site),
         "the second-jump dispatcher asks OnlyOnce");
    Same(facts->dispatcher_type.target, CallTarget(image, facts->dispatcher_type.site), "the second-jump dispatcher reads Type");
    Same(facts->dispatcher_double_jump.target, CallTarget(image, facts->dispatcher_double_jump.site),
         "type 2 runs the double-jump action");
    Same(fake_image::BranchTarget(Site(*profile, HookId::AirJumpType).site), facts->dispatcher_type.target,
         "the air-jump type site is that Type call");
    const ImageBytes* only_once = CheckNamed(profile->image_checks, "SecondJump.OnlyOnce getter");
    Check(only_once != nullptr && only_once->rva - facts->dispatcher_only_once.target == 0x15, "OnlyOnce is the checked getter");

    // The detour cheats: each window is checked like the runtime checks it, per feature.
    int hooks_matched = 0;
    bool no_conversion_jump = true;
    const Section* code_segment = nullptr;
    const Section* amdstub = nullptr;
    for (const Section& section : image.sections) {
        if (section.name == ".amdstub") amdstub = &section;
        if (section.virtual_address == 0x10000u) code_segment = &section;
    }
    Check(code_segment != nullptr, "the guest code starts 0x10000 above the image base");
    size_t hooks_present = 0;
    size_t sites_present = 0;
    for (const HookCheck& hook : profile->hook_checks) {
        if (!Present(hook)) continue;
        ++hooks_present;
        const ImageBytes& check = hook.bytes;
        const size_t length = CheckLength(check);
        const ImageSection* code = SectionHolding(layout, check.rva, length, image.size_of_image);
        const int64_t offset = image.Offset(check.rva);
        const bool match = code != nullptr && (code->characteristics & kSectionExecute) != 0 && image.Matches(check);
        Check(match, check.name);
        hooks_matched += match ? 1 : 0;
        for (size_t i = 0; match && i + 5 <= length; ++i) {
            if (image.data[static_cast<size_t>(offset) + i] != 0xe9) continue;
            const uint32_t target = RipTarget(image, check.rva + static_cast<uint32_t>(i), 5, 1);
            const bool into_amdstub = amdstub != nullptr && target >= amdstub->virtual_address &&
                                      target < amdstub->virtual_address + amdstub->virtual_size;
            const bool out_of_code = image.elf && code_segment != nullptr &&
                                     (target < code_segment->virtual_address ||
                                      target >= code_segment->virtual_address + code_segment->virtual_size);
            if (into_amdstub || out_of_code) no_conversion_jump = false;
        }
    }
    Check(no_conversion_jump, "no detour window jumps into converted code");
    for (const HookSite& hook : profile->sites) {
        if (!Present(hook.site)) continue;
        ++sites_present;
        const ImageSection* code = SectionHolding(layout, hook.site.rva, hook.site.length, image.size_of_image);
        const int64_t offset = image.Offset(hook.site.rva);
        Check(code != nullptr && offset >= 0 &&
                  std::memcmp(image.data.data() + offset, hook.site.original.data(), hook.site.length) == 0,
              "each detour site holds its instruction");
    }
    std::printf("HOOKS|%s|signatures=%d/%zu|sites=%zu\n", path.c_str(), hooks_matched, hooks_present, sites_present);

    // DoubleJump{VelocityY (+0x50)}: the double-jump action reads its launch speed from this node only.
    const ImageBytes* velocity_getter = HookCheckNamed(*profile, "DoubleJump.VelocityY getter");
    Check(velocity_getter != nullptr && RipTarget(image, velocity_getter->rva, 7, 3) == profile->double_jump,
          "VelocityY getter reads the DoubleJump global");
    Same(facts->double_jump_velocity.target, CallTarget(image, facts->double_jump_velocity.site), "the double-jump action asks VelocityY");
    Check(velocity_getter != nullptr && velocity_getter->rva - facts->double_jump_velocity.target == 0x203,
          "VelocityY is the checked getter");

    // Hero.Move.Collision is the parameter set of the hero's collision step, which the hero update calls
    // with the velocity of the frame and which hands it to the resolver three times; No Clip sits after the last.
    Same(facts->collision_step.target, CallTarget(image, facts->collision_step.site), "the hero update calls the collision step");
    for (const uint32_t call : facts->resolver_calls) {
        Same(facts->resolver, CallTarget(image, call), "the collision step runs the resolver");
    }
    Same(facts->resolver_calls[2] + 10, Site(*profile, HookId::NoClipCollision).site.rva,
         "the No Clip site follows the last resolver call");
    Same(facts->resolver_calls[0] - 0x34, Site(*profile, HookId::NoClipVelocity).site.rva,
         "the No Clip capture site leads into the first resolver call");
    const ImageBytes* resolver_velocity = HookCheckNamed(*profile, "Collision resolver velocity");
    Check(resolver_velocity != nullptr && resolver_velocity->rva > facts->resolver && resolver_velocity->rva - facts->resolver < 0x1000,
          "the velocity pointer the resolver slides is set up inside the resolver");

    // PriCoin and the classes derived from it share GetPosition, SetPosition and CheckPlayerGot; the
    // magnet site is inside CheckPlayerGot.
    const CoinLayout& coin = profile->coin;
    for (const uint32_t vtable : facts->coin_vtables) {
        const int64_t base = image.Offset(vtable);
        const bool readable = base >= 0 && static_cast<size_t>(base) + coin.check_player_got_slot + 8 <= image.data.size();
        Check(readable && U64(image.data, static_cast<size_t>(base) + coin.get_position_slot) == image.image_base + coin.get_position_rva &&
                  U64(image.data, static_cast<size_t>(base) + coin.set_position_slot) == image.image_base + coin.set_position_rva &&
                  U64(image.data, static_cast<size_t>(base) + coin.check_player_got_slot) == image.image_base + coin.check_player_got_rva,
              "a PriCoin vtable holds the checked position and pickup functions");
    }
    const uint32_t magnet = Site(*profile, HookId::CoinMagnet).site.rva;
    Check(magnet > coin.check_player_got_rva && magnet - coin.check_player_got_rva < 0x200, "the magnet site is in CheckPlayerGot");

    const detour::Site& xmas = Site(*profile, HookId::UnlockXmasEvent).site;
    const detour::Site& xmas_select = Site(*profile, HookId::UnlockXmasSelect).site;
    if (profile->title == "PPSA21567") {
        Check(Present(xmas) && Present(xmas_select) && image.FindString("XmasStartEventFlag"),
              "PPSA21567 has Winter Wonder event and select trigger sites");
        Same(profile->unlock.level_unlocked, CallTarget(image, xmas.rva), "Winter Wonder event calls LevelUnlocked");
        Same(0x04d46af0u, CallTarget(image, xmas_select.rva - 7), "Winter Wonder select follows LevelCleared");
    } else {
        Check(!Present(xmas) && !Present(xmas_select) && !image.FindString("XmasStartEventFlag"),
              "PPSA21564 has no Winter Wonder sites or XmasStartEventFlag");
    }

    for (const char* name : {"Hero", "Move", "Speed", "BaseSpeed", "MaxSpeed", "Jump", "HeightMin", "HeightMax",
                             "MaxSpeedY", "Hover", "Debug", "Invincible", "Continuous", "MaxDuration",
                             "CoinCounter::StoreCoins", "SecondJump", "OnlyOnce", "DoubleJump", "VelocityY",
                             "CastCount"}) {
        Check(image.FindString(name), name);
    }
    std::printf("MATRIX|%.*s|%s|%s|%s|PASS_REAL_BINARY\n", static_cast<int>(profile->title.size()), profile->title.data(),
                image.elf ? "ELF" : "PE", has_amdstub ? "amdstub" : "no-amdstub", path.c_str());
    std::printf("STATIC %s\n", path.c_str());
}

void TestTimerAndCombat() {
    // Defaults and allowed values.
    Same(0, OffValue(Cheat::InfiniteTime), "Infinite Time defaults to Off");
    Same(1, OffValue(Cheat::TimerMultiplier), "Extra Time defaults to 1");
    Same(0, OffValue(Cheat::OneHitKill), "One Hit Kill defaults to Off");
    Same(std::string_view("Extra Time"), std::string_view(Info(Cheat::TimerMultiplier).label), "Extra Time visible label");
    Same(std::string_view("cheatTimerMultiplier"), std::string_view(Info(Cheat::TimerMultiplier).key), "Extra Time key preserved");
    Same(std::string_view("ASTROHYBRID_CHEAT_TIMER_MULTIPLIER"), std::string_view(Info(Cheat::TimerMultiplier).environment),
         "Extra Time env preserved");
    Same(std::string_view("1x - Normal Time"), std::string_view(Label(Cheat::TimerMultiplier, 1)), "Extra Time 1x label");
    Same(std::string_view("2x - Double Time"), std::string_view(Label(Cheat::TimerMultiplier, 2)), "Extra Time 2x label");
    Same(std::string_view("5x - 5x More Time"), std::string_view(Label(Cheat::TimerMultiplier, 5)), "Extra Time 5x label");
    Same(std::string_view("10x - 10x More Time"), std::string_view(Label(Cheat::TimerMultiplier, 10)), "Extra Time 10x label");
    Same(std::string_view("Get more time to complete speedrun challenges and rescue the Bots without rushing."),
         std::string_view(Info(Cheat::TimerMultiplier).help), "Extra Time description");
    Same(std::string_view("Take as long as you want to finish speedrun challenges. The timer and racing birds will stop, allowing you to finish with zero time on the clock."),
         std::string_view(Info(Cheat::InfiniteTime).help), "Infinite Time description");
    Same(std::string_view("Defeat enemies with a single hit. Bosses still require their normal weak points and battle stages."),
         std::string_view(Info(Cheat::OneHitKill).help), "One Hit Kill description");
    Same(1, ValueFromSaved(Cheat::TimerMultiplier, "0"), "Extra Time 0 sanitizes to 1");
    Same(2, ValueFromSaved(Cheat::TimerMultiplier, "2"), "Extra Time 2x");
    Same(5, ValueFromSaved(Cheat::TimerMultiplier, "5"), "Extra Time 5x");
    Same(10, ValueFromSaved(Cheat::TimerMultiplier, "10"), "Extra Time 10x");
    Same(FeatureBit(HookFeature::Timer), HookFeaturesOf(Cheat::InfiniteTime), "Infinite Time uses Timer feature");
    Same(FeatureBit(HookFeature::Timer), HookFeaturesOf(Cheat::TimerMultiplier), "Timer Multiplier uses Timer feature");
    Same(FeatureBit(HookFeature::OneHitKill), HookFeaturesOf(Cheat::OneHitKill), "One Hit Kill uses OneHitKill feature");
    Same(0u, HookFeaturesOf(Cheat::JumpHeight) | HookFeaturesOf(Cheat::InfiniteGlide) |
                 HookFeaturesOf(Cheat::InfiniteHealth) | HookFeaturesOf(Cheat::MovementSpeed) |
                 HookFeaturesOf(Cheat::CoinMultiplier),
         "parameter and coin cheats have no detour feature");

    // Timer scale: 1x, 2x, 5x, 10x and Infinite Time priority.
    Check(std::fabs(TimerDeltaScale(false, 1) - 1.0f) < 1e-6f, "1x timer scale is 1.0");
    Check(std::fabs(TimerDeltaScale(false, 2) - 0.5f) < 1e-6f, "2x timer scale is 0.5");
    Check(std::fabs(TimerDeltaScale(false, 5) - 0.2f) < 1e-6f, "5x timer scale is 0.2");
    Check(std::fabs(TimerDeltaScale(false, 10) - 0.1f) < 1e-6f, "10x timer scale is 0.1");
    Check(TimerDeltaScale(true, 1) == 0.0f && TimerDeltaScale(true, 10) == 0.0f, "Infinite Time overrides Timer Multiplier");

    // Effective challenge time for a 30s challenge: 30s, 60s, 150s, 300s.
    const float dt = 1.0f;
    float elapsed = 0.0f;
    for (int s = 0; s < 30; ++s) elapsed = AdvanceChallengeTimer(elapsed, dt, false, 1);
    Check(std::fabs(elapsed - 30.0f) < 1e-4f, "1x reaches 30s in 30 real seconds");
    elapsed = 0.0f;
    for (int s = 0; s < 60; ++s) elapsed = AdvanceChallengeTimer(elapsed, dt, false, 2);
    Check(std::fabs(elapsed - 30.0f) < 1e-4f, "2x reaches 30s in 60 real seconds");
    elapsed = 0.0f;
    for (int s = 0; s < 150; ++s) elapsed = AdvanceChallengeTimer(elapsed, dt, false, 5);
    Check(std::fabs(elapsed - 30.0f) < 1e-4f, "5x reaches 30s in 150 real seconds");
    elapsed = 0.0f;
    for (int s = 0; s < 300; ++s) elapsed = AdvanceChallengeTimer(elapsed, dt, false, 10);
    Check(std::fabs(elapsed - 30.0f) < 1e-4f, "10x reaches 30s in 300 real seconds");

    // Turning Infinite Time Off mid-run resumes at the selected multiplier with no instant jump.
    elapsed = 12.0f;
    for (int s = 0; s < 20; ++s) elapsed = AdvanceChallengeTimer(elapsed, dt, true, 5);
    Check(std::fabs(elapsed - 12.0f) < 1e-6f, "Infinite Time holds elapsed time steady");
    elapsed = AdvanceChallengeTimer(elapsed, 1.0f, false, 5);
    Check(std::fabs(elapsed - 12.2f) < 1e-5f, "disabling Infinite Time resumes at 5x without expiration jump");

    // Bird timer scaling is restricted strictly to active racing (state 1); landing (state 2) and
    // idle/finished states (0, 3) always run natively.
    Check(ShouldScaleBirdTimer(kTimeAttackBirdStateRacing, true, true, 1), "Infinite Time scales racing birds during active race");
    Check(ShouldScaleBirdTimer(kTimeAttackBirdStateRacing, true, false, 2), "Extra Time 2x scales racing birds during active race");
    Check(ShouldScaleBirdTimer(kTimeAttackBirdStateRacing, true, false, 5), "Extra Time 5x scales racing birds during active race");
    Check(ShouldScaleBirdTimer(kTimeAttackBirdStateRacing, true, false, 10), "Extra Time 10x scales racing birds during active race");
    Check(!ShouldScaleBirdTimer(kTimeAttackBirdStateRacing, true, false, 1), "1x leaves racing birds unscaled");
    Check(!ShouldScaleBirdTimer(kTimeAttackBirdStateRacing, false, true, 1), "post-finish race_active=false leaves birds unscaled");
    Check(!ShouldScaleBirdTimer(kTimeAttackBirdStateWaiting, true, true, 1), "bird state 0 (waiting) is never scaled");
    Check(!ShouldScaleBirdTimer(kTimeAttackBirdStateLanding, true, true, 1), "bird state 2 (post-race landing) is never scaled");
    Check(!ShouldScaleBirdTimer(kTimeAttackBirdStateLanding, true, false, 10), "bird state 2 is never scaled by Extra Time 10x");
    Check(!ShouldScaleBirdTimer(kTimeAttackBirdStateFinished, true, true, 1), "bird state 3 (finished) is never scaled");

    // Leaderboard guard persists across mid-run disable at 0.0s, post-finish disable before RecordScore,
    // and resets cleanly on race restart, RecordScore completion, or return to map.
    LeaderboardGuard guard{};
    constexpr uintptr_t kMgrA = 0x100000u;
    constexpr uintptr_t kMgrB = 0x200000u;

    guard.OnRaceStart(kMgrA, TimerCheatActive(false, 1));
    guard.OnTimerTick(kMgrA, 0.0f, TimerCheatActive(false, 1));
    Check(guard.RaceActive() && !guard.ShouldBlock(kMgrA, TimerCheatActive(false, 1)), "clean run is not blocked");

    // Race started with Infinite Time, then disabled mid-run while elapsed is still 0.0s.
    guard.OnRaceStart(kMgrA, TimerCheatActive(true, 1));
    guard.OnTimerTick(kMgrA, 0.0f, TimerCheatActive(true, 1));
    guard.OnTimerTick(kMgrA, 0.0f, TimerCheatActive(false, 1));
    Check(guard.Dirty() && guard.ShouldBlock(kMgrA, TimerCheatActive(false, 1)),
          "disabling Infinite Time at 0.0s mid-run keeps leaderboard guard armed");
    guard.OnTimerTick(kMgrA, 0.016f, TimerCheatActive(false, 1));
    Check(guard.Dirty() && guard.ShouldBlock(kMgrA, TimerCheatActive(false, 1)),
          "continuing assisted run past 0.0s stays blocked");
    guard.OnRaceFinish(kMgrA, TimerCheatActive(false, 1));
    Check(!guard.RaceActive() && guard.Dirty(), "finish ends active race while preserving leaderboard guard");
    Check(guard.OnRecordScore(kMgrA, TimerCheatActive(false, 1)), "RecordScore blocks previously assisted run");
    Check(!guard.Dirty() && !guard.RaceActive(), "RecordScore clears dirty flag after blocking completed run");

    // Disabling cheats after finish line but before RecordScore still blocks.
    guard.OnRaceStart(kMgrA, TimerCheatActive(false, 5));
    guard.OnTimerTick(kMgrA, 3.0f, TimerCheatActive(false, 5));
    guard.OnRaceFinish(kMgrA, TimerCheatActive(false, 5));
    Check(guard.OnRecordScore(kMgrA, TimerCheatActive(false, 1)), "disabling Extra Time after finish still blocks RecordScore");

    // Level restart (Retry) clears dirty flag for a fresh unassisted run.
    guard.OnRaceStart(kMgrA, TimerCheatActive(true, 1));
    guard.OnTimerTick(kMgrA, 0.0f, TimerCheatActive(true, 1));
    guard.OnRaceStart(kMgrA, TimerCheatActive(false, 1));
    Check(!guard.Dirty() && guard.RaceActive() && !guard.ShouldBlock(kMgrA, TimerCheatActive(false, 1)),
          "restarting race cleanly clears dirty flag for next unassisted attempt");

    // Returning to map cleans all timer guard state and next race initializes cleanly.
    guard.OnTimerTick(kMgrA, 2.0f, TimerCheatActive(false, 2));
    Check(guard.Dirty(), "Timer Multiplier 2x marks run dirty");
    guard.OnLevelExit();
    Check(!guard.Dirty() && !guard.RaceActive() && guard.Manager() == 0, "OnLevelExit cleans timer guard state");
    guard.OnRaceStart(kMgrB, TimerCheatActive(false, 1));
    Check(guard.Manager() == kMgrB && !guard.OnRecordScore(kMgrB, TimerCheatActive(false, 1)),
          "next clean race after returning to map is not blocked");

    // Switching to a new manager instance without OnLevelExit does not carry stale taint.
    guard.OnTimerTick(kMgrA, 0.0f, TimerCheatActive(true, 1));
    guard.OnTimerTick(kMgrB, 0.0f, TimerCheatActive(false, 1));
    Check(!guard.Dirty(), "new manager instance clears stale taint when cheats are off");
    guard.Reset();
    Check(!guard.ShouldBlock(TimerCheatActive(false, 1)), "Reset clears dirty flag");

    // Finish timer never emits 0.0s under Infinite Time; preserves native frame delta or positive floor.
    Check(std::fabs(AdvanceFinishTimer(0.0f, 0.021f, true, 1) - 0.021f) < 1e-6f,
          "Infinite Time finish uses native final-frame delta when elapsed was held at 0.0s");
    Check(std::fabs(AdvanceFinishTimer(0.0f, 0.021f, true, 2) - 0.021f) < 1e-6f,
          "Infinite Time + Extra Time 2x simultaneously still yields positive finish time");
    Check(AdvanceFinishTimer(0.0f, 0.0f, true, 1) >= kMinPositiveFinishSeconds,
          "Infinite Time finish falls back to positive floor when dt is 0.0s");
    Check(std::fabs(AdvanceFinishTimer(12.5f, 0.021f, true, 1) - 12.5f) < 1e-6f,
          "Infinite Time finish preserves already-positive elapsed time");
    Check(std::fabs(AdvanceFinishTimer(10.0f, 1.0f, false, 5) - 10.2f) < 1e-5f,
          "Extra Time 5x finish applies scaled delta");

    // One Hit Kill actor classification: only player attacks on non-friendly enemies.
    const uint32_t hero_types[] = {kTypeHashHero, kTypeHashPlayer};
    const uint32_t enemy_types[] = {kTypeHashEnemy};
    const uint32_t bot_types[] = {kTypeHashEnemy, kTypeHashBot};
    const uint32_t lost_bot_types[] = {kTypeHashEnemy, kTypeHashLostBot};
    const uint32_t npc_types[] = {kTypeHashEnemy, kTypeHashNpc};
    const uint32_t puzzle_types[] = {kTypeHashEnemy, kTypeHashPhysicalObject};
    const auto count_of = [](const auto& arr) { return static_cast<int32_t>(std::size(arr)); };
    Check(IsPlayerAttacker(hero_types, count_of(hero_types)), "Hero/Player is recognized as player attacker");
    Check(!IsPlayerAttacker(enemy_types, count_of(enemy_types)), "Enemy is not a player attacker");
    Check(IsOneHitKillTarget(enemy_types, count_of(enemy_types)), "Enemy is a valid One Hit Kill target");
    Check(!IsOneHitKillTarget(hero_types, count_of(hero_types)), "Astro (Hero/Player) is never a One Hit Kill target");
    Check(!IsOneHitKillTarget(bot_types, count_of(bot_types)) && !IsOneHitKillTarget(lost_bot_types, count_of(lost_bot_types)),
          "Bots are never One Hit Kill targets");
    Check(!IsOneHitKillTarget(npc_types, count_of(npc_types)), "NPCs are never One Hit Kill targets");
    Check(!IsOneHitKillTarget(puzzle_types, count_of(puzzle_types)), "PhysicalObject/puzzle props are never One Hit Kill targets");

    // Damage boost and boss weak-point phase completion.
    Same(kOneHitKillDamage, OneHitKillDamageAmount(1, true, true, true), "valid enemy hit boosted to 9999");
    Same(1, OneHitKillDamageAmount(1, false, true, true), "Off leaves damage unchanged");
    Same(1, OneHitKillDamageAmount(1, true, false, true), "non-player attacker leaves damage unchanged");
    Same(1, OneHitKillDamageAmount(1, true, true, false), "excluded target leaves damage unchanged");
    Same(0, OneHitKillDamageAmount(0, true, true, true), "zero-damage probe stays zero");
    Same(0, OneHitKillBossPartHp(20, true), "boss weak point drops to 0 to trigger native phase transition");
    Same(20, OneHitKillBossPartHp(20, false), "boss weak point unchanged when Off");
    Same(-1, OneHitKillBossPartHp(-1, true), "already-depleted boss weak point stays unchanged");
}

void PrintParity() {
    for (const CheatInfo& info : kCheats) {
        std::printf("PARITY|%d|%s|%s|%s|", static_cast<int>(info.cheat), info.key, info.label, info.environment);
        for (size_t i = 0; i < info.choices.size(); ++i) {
            if (i != 0) std::printf(";");
            std::printf("%d:%s:%s", info.choices[i].value, info.choices[i].saved, info.choices[i].label);
        }
        std::printf("\n");
    }
}

} // namespace

int main(int argc, char** argv) {
    TestRegistry();
    TestJumpChoices();
    TestSession();
    TestGating();
    TestMath();
    TestCoins();
    TestBuilds();
    TestHashes();
    TestParamTree();
    TestEffectiveNode();
    TestApplyAndRestore();
    TestAvailability();
    TestAtomicParam();
    TestImageBytes();
    TestImageLayout();
    TestHookTables();
    TestUnlockGuard();
    TestDetourEngine();
    TestAirJumpTracker();
    TestMagnetTable();
    TestNoClipMath();
    TestAvailabilityReasons();
    TestMenuList();
    TestControllerPrompts();
    TestNavigation();
    TestLifecycle();
    TestHeldInputs();
    TestLayout();
    TestTimerAndCombat();

    if (argc > 1) {
        for (int i = 1; i < argc; ++i) TestStaticImage(argv[i]);
    } else {
        TestStaticImage("work/dev/Build/RunHybrid/AstroBot.exe");
    }

    if (g_failures != 0) {
        std::fprintf(stderr, "%d cheat test(s) failed\n", g_failures);
        return 1;
    }
    PrintParity();
    std::printf("Cheat tests passed\n");
    return 0;
}
