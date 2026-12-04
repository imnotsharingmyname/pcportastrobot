// The runtime against a synthetic executable of one build (argument: PPSA21567 or PPSA21564), on
// Windows (PE) and Linux (ELF). Every handler runs through its real stub.
#include "hybrid/cheats/astroCheatRuntime.h"
#include "hybrid/cheats/astro_hooks.h"
#include "fake_game.h"
#include "fake_image.h"

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <limits>
#include <optional>
#include <string>
#include <string_view>
#include <thread>
#include <utility>

using astro::cheats::Cheat;
namespace cheats = astro::cheats;
namespace runtime = astro::cheats::runtime;
using fake_image::Access;
using fake_image::FakeImage;
using fake_image::kAmdImageSize;
using fake_image::kIntelImageSize;

namespace {

int g_failures = 0;
const cheats::BuildProfile* g_profile = &cheats::kProfiles[0];

const cheats::BuildProfile& P() {
    return *g_profile;
}

const cheats::BuildProfile& Other() {
    return &cheats::kProfiles[0] == g_profile ? cheats::kProfiles[1] : cheats::kProfiles[0];
}

void Check(bool condition, const char* name) {
    if (!condition) {
        std::fprintf(stdout, "FAIL: %s\n", name);
        ++g_failures;
    }
}

bool Near(float a, float b) {
    return std::fabs(a - b) < 0.001f;
}

// Real memory the nodes live in, addressed like the game's heap.
struct RealMemory {
    uint8_t* block = nullptr;
    size_t size = 0;

    explicit RealMemory(size_t bytes) : size(bytes) {
        block = fake_image::Reserve(0, bytes);
        fake_image::Protect(Base(), bytes, Access::ReadWrite);
    }
    ~RealMemory() { fake_image::Release(block, size); }
    uintptr_t Base() const { return reinterpret_cast<uintptr_t>(block); }
    uintptr_t End() const { return Base() + size; }
    unsigned char* At(uintptr_t address) { return reinterpret_cast<unsigned char*>(address); }
};

// The runtime resolves the tree again every 60 ticks.
constexpr int kRefreshTicks = 62;

void Pump(int ticks) {
    for (int i = 0; i < ticks; ++i) {
        std::this_thread::sleep_for(std::chrono::milliseconds(11));
        runtime::GameThreadTick();
    }
}

template <typename T>
T Read(uintptr_t address) {
    T value;
    std::memcpy(&value, reinterpret_cast<const void*>(address), sizeof(value));
    return value;
}

template <typename T>
void Write(uintptr_t address, T value) {
    std::memcpy(reinterpret_cast<void*>(address), &value, sizeof(value));
}

// Something other than the runtime rewrites game code (the page is opened for it as a patcher would).
void Overwrite(uintptr_t address, const uint8_t* bytes, size_t size) {
    fake_image::Protect(address, size, Access::ReadWriteExecute);
    std::memcpy(reinterpret_cast<void*>(address), bytes, size);
}

float FloatOf(uintptr_t node) { return Read<float>(node + cheats::kParamValue); }
uint8_t BoolOf(uintptr_t node) { return Read<uint8_t>(node + cheats::kParamBoolValue); }
int32_t EnumOf(uintptr_t node) { return Read<int32_t>(node + cheats::kParamValue); }

template <typename Done>
bool PumpUntil(Done done, int max_ticks = 200) {
    for (int i = 0; i < max_ticks && !done(); ++i) Pump(1);
    return done();
}

std::string StatusText() {
    char text[192] = {};
    runtime::StatusLine(text, sizeof(text));
    return text;
}

std::string CheatText(Cheat cheat) {
    char text[192] = {};
    runtime::CheatStatusLine(cheat, text, sizeof(text));
    return text;
}

bool Is(cheats::Availability availability) {
    return runtime::Status() == availability;
}

void SetBuild(const cheats::BuildProfile& profile) {
    fake_image::SetEnv("ASTROHYBRID_GAME_TITLE_ID", std::string(profile.title).c_str());
    fake_image::SetEnv("ASTROHYBRID_GAME_VERSION", fake_image::VersionOf(profile));
}

void PublishGameplayRoots(FakeImage& image, const fake_game::TreeAddresses& tree) {
    image.SetGlobal(P().globals.hero, tree.hero);
    image.SetGlobal(P().globals.hover, tree.hover);
    image.SetGlobal(P().globals.second_jump, tree.second_jump);
    image.SetGlobal(P().double_jump, tree.double_jump);
}

// A real executable has every page of its code mapped; the other build's windows read as other code.
void MapOtherBuildsCode(FakeImage& image) {
    for (const cheats::ImageBytes& check : Other().image_checks) image.Commit(check.rva, 16 + check.bytes.size());
}

// Every case where the runtime must refuse or wait, before the supported image is offered. The images
// stay reserved together: the runtime keeps one verdict per image base.
void TestUnavailability(const fake_game::TreeAddresses& tree) {
    FakeImage other(P());
    FakeImage misplaced(P());
    FakeImage late(P());
    FakeImage intel(P(), kIntelImageSize);
    Check(Is(cheats::Availability::NotStarted) && StatusText().starts_with("Runtime initialization failed"),
          "before the first game tick the menu names the runtime as not started");

    {
        PublishGameplayRoots(other, tree);
        const cheats::ImageBytes& getter = P().image_checks[8];
        other.base[getter.rva + 2] ^= 0xffu;
        runtime::UseImageForTesting(other.Base());
        Check(PumpUntil([] { return Is(cheats::Availability::ExecutableRejected); }), "a foreign executable is rejected");
        Check(runtime::SupportedMask() == 0, "a rejected executable offers no cheat");
        Check(StatusText().find("signature mismatch (Param getter)") != std::string::npos,
              "the menu names the signature that failed");
        Pump(5);
        Check(Near(FloatOf(tree.speed_base), 8.0f) && Near(FloatOf(tree.jump_min), 1.5f) &&
                  Near(FloatOf(tree.duration), 1.5f) && BoolOf(tree.invincible) == 0 &&
                  EnumOf(tree.second_jump_type) == 1 && BoolOf(tree.second_jump_once) == 1 &&
                  Near(FloatOf(tree.double_jump_velocity), fake_game::kDoubleJumpVelocity) && other.NoHook(),
              "nothing is written through a rejected executable even though its globals look valid");
        runtime::UseImageForTesting(0);
    }

    {
        PublishGameplayRoots(misplaced, tree);
        misplaced.MarkDataExecutable();
        runtime::UseImageForTesting(misplaced.Base());
        Check(PumpUntil([] { return StatusText().find("invalid memory layout: global outside a writable data section") != std::string::npos; }),
              "globals in an executable section are an invalid memory layout, rejected before any is read");
        Check(runtime::SupportedMask() == 0 && BoolOf(tree.invincible) == 0, "a misplaced layout offers and writes nothing");
        runtime::UseImageForTesting(0);
    }

    {
        const cheats::ImageBytes& hash = P().image_checks[9];
        late.Decommit(hash.rva);
        runtime::UseImageForTesting(late.Base());
        Check(PumpUntil([] { return StatusText().find("signature unreadable") != std::string::npos; }),
              "a signature page that is not mapped yet is reported");
        late.Commit(hash.rva, hash.bytes.size());
        std::memcpy(late.base + hash.rva, hash.bytes.data(), hash.bytes.size());
        Check(PumpUntil([] { return Is(cheats::Availability::TreeNotReady); }),
              "an unreadable page is retried instead of rejecting the image for the session");
        runtime::UseImageForTesting(0);
    }

    {
        fake_image::SetEnv("ASTROHYBRID_GAME_VERSION", "01.001.000");
        runtime::UseImageForTesting(intel.Base());
        Check(PumpUntil([] { return Is(cheats::Availability::UnsupportedBuild); }), "another game version is unsupported");
        Check(StatusText().find(std::string(P().title) + " 01.001.000") != std::string::npos, "the menu names the unsupported build");
        SetBuild(P());
        Check(PumpUntil([] { return Is(cheats::Availability::TreeNotReady); }),
              "the Intel-converted layout is verified like the AMD one");
        Check(StatusText().starts_with("Unavailable: Invincibility, Infinite Glide") &&
                  StatusText().find("(parameter tree not ready)") != std::string::npos,
              "the menu names each cheat still waiting for the tree");
        runtime::UseImageForTesting(0);
    }

    {
        // The launcher names the other build: this executable is checked against that build alone.
        FakeImage named_other(P());
        MapOtherBuildsCode(named_other);
        PublishGameplayRoots(named_other, tree);
        SetBuild(Other());
        runtime::UseImageForTesting(named_other.Base());
        Check(PumpUntil([] { return Is(cheats::Availability::ExecutableRejected); }),
              "an executable that is not the build the launcher named is rejected");
        Check(StatusText().find("signature mismatch (Hero global store)") != std::string::npos && runtime::SupportedMask() == 0 &&
                  named_other.NoHook(),
              "the other build's first signature fails and nothing is offered");
        // Without a name from the launcher the executable picks its own profile.
        fake_image::SetEnv("ASTROHYBRID_GAME_TITLE_ID", nullptr);
        fake_image::SetEnv("ASTROHYBRID_GAME_VERSION", nullptr);
        Check(PumpUntil([] { return Is(cheats::Availability::TreeNotReady) || Is(cheats::Availability::Partial); }),
              "an executable started without a build name is matched to its own profile");
        Check(runtime::HookFeatures() == 0xfu, "its detour windows are the ones of its own profile");
        SetBuild(P());
        runtime::UseImageForTesting(0);
        Pump(3);
    }

    {
        // One changed byte in the code No Clip relies on withdraws No Clip alone; nothing is written there.
        FakeImage no_clip_changed(P());
        const cheats::HookCheck& resolve = P().hook_checks[14];
        no_clip_changed.base[resolve.bytes.rva + 3] ^= 0x01u;
        PublishGameplayRoots(no_clip_changed, tree);
        runtime::UseImageForTesting(no_clip_changed.Base());
        Check(PumpUntil([] { return runtime::Usable(Cheat::InfiniteHealth); }), "the image with changed No Clip code is verified");
        Check(runtime::HookFeatures() == (0xfu & ~cheats::FeatureBit(cheats::HookFeature::NoClip)),
              "only the No Clip detour is refused");
        Check(!runtime::Usable(Cheat::NoClip) && runtime::Usable(Cheat::InfiniteAirJumps) && runtime::Usable(Cheat::CoinMagnet),
              "No Clip is unavailable while the other detour cheats are offered");
        Check(CheatText(Cheat::NoClip) == "No Clip: signature verification failed.", "No Clip names the signature failure");
        Check(no_clip_changed.Hook(cheats::HookId::NoClipCollision) == 0 && no_clip_changed.Hook(cheats::HookId::CoinMagnet) == 1,
              "the refused site is never written");
        Check(Is(cheats::Availability::Partial), "a refused detour cheat leaves the runtime partly available");
        runtime::UseImageForTesting(0);
        Pump(3);
        Check(no_clip_changed.NoHook() && BoolOf(tree.second_jump_once) == 1 && Near(FloatOf(tree.speed_base), 8.0f),
              "leaving that image removes its detours and restores the tree");
    }
}

// The real handlers, run through the real stubs from the synthetic image: each site keeps the game's
// instruction, and the code around it is replaced by a few stand-in instructions that return.
typedef float V4 __attribute__((vector_size(16)));
using Enter = uint64_t(__attribute__((sysv_abi))*)(uint64_t rbx, uint64_t rbp, uint64_t r15, uint64_t r14, uint64_t target, V4 xmm0);

struct Executor {
    FakeImage& image;
    uint8_t* code = nullptr;

    explicit Executor(FakeImage& owner) : image(owner) {
        // push rbp/rbx/r14/r15; load them from the arguments; zero eax (ZF=1); call the site; restore.
        static const uint8_t kEnter[] = {0x55, 0x53, 0x41, 0x56, 0x41, 0x57, 0x48, 0x89, 0xf5, 0x48, 0x89, 0xfb, 0x49, 0x89,
                                         0xd7, 0x49, 0x89, 0xce, 0x48, 0x8d, 0x64, 0x24, 0xf8, 0x31, 0xc0, 0x41, 0xff, 0xd0,
                                         0x48, 0x8d, 0x64, 0x24, 0x08, 0x41, 0x5f, 0x41, 0x5e, 0x5b, 0x5d, 0xc3};
        code = fake_image::Reserve(0, 0x1000);
        fake_image::Protect(reinterpret_cast<uintptr_t>(code), 0x1000, Access::ReadWrite);
        std::memcpy(code, kEnter, sizeof(kEnter));
        fake_image::Protect(reinterpret_cast<uintptr_t>(code), 0x1000, Access::ReadExecute);
    }
    ~Executor() { fake_image::Release(code, 0x1000); }

    void Put(uint32_t rva, std::initializer_list<uint8_t> bytes) {
        Executable(rva, bytes.size());
        std::copy(bytes.begin(), bytes.end(), image.base + rva);
    }

    void Executable(uint32_t rva, size_t size) {
        image.Commit(rva, size);
        fake_image::Protect(image.Base() + rva, size, Access::ReadWriteExecute);
    }

    uint64_t Run(cheats::HookId id, uint64_t rbx, uint64_t rbp, uint64_t r15, uint64_t r14, V4 xmm0 = V4{}) {
        const uint32_t rva = image.SiteOf(id).rva;
        return reinterpret_cast<Enter>(code)(rbx, rbp, r15, r14, image.Base() + rva, xmm0);
    }
};

// A coin laid out like PriCoin: its vtable lives in the image, the position at +0x170.
struct alignas(16) FakeCoin {
    uint8_t bytes[0x400] = {};
    uintptr_t Address() { return reinterpret_cast<uintptr_t>(bytes); }
    cheats::Vec4 Position() const {
        cheats::Vec4 v;
        std::memcpy(&v, bytes + 0x170, sizeof(v));
        return v;
    }
    void Place(cheats::Vec4 v) { std::memcpy(bytes + 0x170, &v, sizeof(v)); }
};

struct alignas(16) CoinFrame {
    uint8_t bytes[0x80] = {};
    // The rbp the coin check runs with: [rbp-0x60] position, [rbp-0x40] reach^2.
    uintptr_t Rbp() { return reinterpret_cast<uintptr_t>(bytes) + 0x70; }
    void Set(cheats::Vec4 position, float reach_sq) {
        std::memcpy(reinterpret_cast<void*>(Rbp() - cheats::kCoinPositionFrame), &position, sizeof(position));
        std::memcpy(reinterpret_cast<void*>(Rbp() - cheats::kCoinReachFrame), &reach_sq, sizeof(reach_sq));
    }
    cheats::Vec4 Position() {
        cheats::Vec4 v;
        std::memcpy(&v, reinterpret_cast<void*>(Rbp() - cheats::kCoinPositionFrame), sizeof(v));
        return v;
    }
};

float Distance(cheats::Vec4 a, cheats::Vec4 b) {
    return std::sqrt((a.x - b.x) * (a.x - b.x) + (a.y - b.y) * (a.y - b.y) + (a.z - b.z) * (a.z - b.z));
}

// A collision-step frame: the velocity the resolver returned at +0, the vsubps result at +0x20, and the velocity the
// step was given at [rbp-0x140].
struct alignas(16) NoClipFrame {
    uint8_t bytes[0x200] = {};
    uintptr_t Rbp() { return reinterpret_cast<uintptr_t>(bytes) + 0x180; }
    cheats::Vec4 Velocity() { return Read<cheats::Vec4>(reinterpret_cast<uintptr_t>(bytes)); }
    cheats::Vec4 Result() { return Read<cheats::Vec4>(reinterpret_cast<uintptr_t>(bytes) + 0x20); }
    // xmm0 holds the resolver's velocity unless `register_copy` says otherwise.
    void Run(Executor& run, cheats::Vec4 asked, cheats::Vec4 resolved, std::optional<cheats::Vec4> register_copy = {}) {
        std::memcpy(bytes, &resolved, sizeof(resolved));
        std::memcpy(bytes + 0x180 - 0x140, &asked, sizeof(asked));
        const cheats::Vec4 lanes = register_copy.value_or(resolved);
        V4 xmm0;
        std::memcpy(&xmm0, &lanes, sizeof(xmm0));
        run.Run(cheats::HookId::NoClipCollision, 0, Rbp(), reinterpret_cast<uintptr_t>(bytes), 0, xmm0);
    }
};

const cheats::ImageBytes& HookCheckNamed(std::string_view name) {
    for (const cheats::HookCheck& check : P().hook_checks) {
        if (name == check.bytes.name) return check.bytes;
    }
    return P().hook_checks[0].bytes;
}

// Runs with every detour cheat on, as the launcher chose.
void TestHandlers(FakeImage& image) {
    Executor run(image);
    for (const cheats::HookSite& hook : P().sites) run.Executable(hook.site.rva & ~0xfffu, 0x2000);
    const cheats::detour::Site& magnet_site = image.SiteOf(cheats::HookId::CoinMagnet);
    const cheats::detour::Site& gate_site = image.SiteOf(cheats::HookId::AirJumpGate);
    const cheats::detour::Site& type_site = image.SiteOf(cheats::HookId::AirJumpType);
    const cheats::detour::Site& no_clip_site = image.SiteOf(cheats::HookId::NoClipCollision);
    const cheats::CoinLayout& layout = P().coin;

    // Coin magnet: the game's own SetPosition bytes run, ending in its hierarchy update (a ret here).
    run.Put(magnet_site.rva + magnet_site.length, {0xc3});
    run.Put(fake_image::TailTarget(HookCheckNamed("Coin SetPosition")), {0xc3});
    run.Executable(layout.set_position_rva & ~0xfffu, 0x1000);
    constexpr uint32_t kVtableRva = 0x08f00000u;
    image.Commit(kVtableRva, 0x300);
    const uintptr_t vtable = image.Base() + kVtableRva;
    Write<uintptr_t>(vtable + layout.get_position_slot, image.Base() + layout.get_position_rva);
    Write<uintptr_t>(vtable + layout.set_position_slot, image.Base() + layout.set_position_rva);
    Write<uintptr_t>(vtable + layout.check_player_got_slot, image.Base() + layout.check_player_got_rva);
    FakeCoin coin;
    Write<uintptr_t>(coin.Address(), vtable);
    CoinFrame frame;
    const V4 hero_v = {0.0f, 0.0f, 0.0f, 1.0f};
    const cheats::Vec4 hero{0.0f, 0.0f, 0.0f, 1.0f};
    const cheats::Vec4 origin{3.0f, 0.0f, 0.0f, 1.0f};
    const float reach_sq = 0.25f;
    coin.Place(origin);
    frame.Set(origin, reach_sq);
    run.Run(cheats::HookId::CoinMagnet, coin.Address(), frame.Rbp(), 0, 0, hero_v);
    Check(Near(coin.Position().x, 2.25f) && coin.bytes[0x32f] == 1 && Near(frame.Position().x, 2.25f),
          "a coin within range moves toward the hero through its own SetPosition, and the reach test sees it");
    int checks = 1;
    while (Distance(coin.Position(), hero) >= 0.5f && checks < 30) {
        frame.Set(coin.Position(), reach_sq);
        run.Run(cheats::HookId::CoinMagnet, coin.Address(), frame.Rbp(), 0, 0, hero_v);
        ++checks;
    }
    Check(Distance(coin.Position(), hero) < 0.5f && checks <= 12,
          "the coin reaches the game's own pickup reach within a dozen checks");

    FakeCoin distant;
    Write<uintptr_t>(distant.Address(), vtable);
    const cheats::Vec4 far_away{10.0f, 0.0f, 0.0f, 1.0f};
    distant.Place(far_away);
    frame.Set(far_away, reach_sq);
    run.Run(cheats::HookId::CoinMagnet, distant.Address(), frame.Rbp(), 0, 0, hero_v);
    Check(Near(distant.Position().x, 10.0f) && distant.bytes[0x32f] == 0, "a coin out of range is left alone");

    FakeCoin other;
    uint8_t other_vtable[0x300] = {};
    Write<uintptr_t>(other.Address(), reinterpret_cast<uintptr_t>(other_vtable));
    other.Place(origin);
    frame.Set(origin, reach_sq);
    run.Run(cheats::HookId::CoinMagnet, other.Address(), frame.Rbp(), 0, 0, hero_v);
    Check(Near(other.Position().x, 3.0f) && Near(frame.Position().x, 3.0f),
          "an object whose vtable is not PriCoin's is never moved");

    // The other build's PriCoin slots are not this build's: such a vtable is never trusted.
    FakeCoin foreign_layout;
    const cheats::CoinLayout& other_layout = Other().coin;
    uint8_t* foreign_vtable = image.base + kVtableRva + 0x400;
    image.Commit(kVtableRva + 0x400, 0x300);
    Write<uintptr_t>(reinterpret_cast<uintptr_t>(foreign_vtable) + other_layout.get_position_slot, image.Base() + layout.get_position_rva);
    Write<uintptr_t>(reinterpret_cast<uintptr_t>(foreign_vtable) + other_layout.set_position_slot, image.Base() + layout.set_position_rva);
    Write<uintptr_t>(reinterpret_cast<uintptr_t>(foreign_vtable) + other_layout.check_player_got_slot,
                     image.Base() + layout.check_player_got_rva);
    Write<uintptr_t>(foreign_layout.Address(), reinterpret_cast<uintptr_t>(foreign_vtable));
    foreign_layout.Place(origin);
    frame.Set(origin, reach_sq);
    run.Run(cheats::HookId::CoinMagnet, foreign_layout.Address(), frame.Rbp(), 0, 0, hero_v);
    Check(Near(foreign_layout.Position().x, 3.0f), "a vtable laid out like the other build's PriCoin is never moved");

    // Off: a coin the magnet moved goes back to where the game had it, the next time it is checked.
    FakeCoin moved;
    Write<uintptr_t>(moved.Address(), vtable);
    moved.Place(origin);
    frame.Set(origin, reach_sq);
    run.Run(cheats::HookId::CoinMagnet, moved.Address(), frame.Rbp(), 0, 0, hero_v);
    FakeCoin taken;
    Write<uintptr_t>(taken.Address(), vtable);
    taken.Place(origin);
    frame.Set(origin, reach_sq);
    run.Run(cheats::HookId::CoinMagnet, taken.Address(), frame.Rbp(), 0, 0, hero_v);
    runtime::Change(Cheat::CoinMagnet, 0);
    Pump(2);
    Check(image.Hook(cheats::HookId::CoinMagnet) == 1, "the detour stays while moved coins wait to go back");
    frame.Set(moved.Position(), reach_sq);
    run.Run(cheats::HookId::CoinMagnet, moved.Address(), frame.Rbp(), 0, 0, hero_v);
    Check(Near(moved.Position().x, 3.0f) && Near(frame.Position().x, 3.0f), "Off puts a moved coin back");
    const cheats::Vec4 game_placed{5.0f, 1.0f, 0.0f, 1.0f};
    taken.Place(game_placed);
    frame.Set(game_placed, reach_sq);
    run.Run(cheats::HookId::CoinMagnet, taken.Address(), frame.Rbp(), 0, 0, hero_v);
    Check(Near(taken.Position().x, 5.0f) && Near(taken.Position().y, 1.0f), "a coin the game placed since is the game's");
    frame.Set(origin, reach_sq);
    run.Run(cheats::HookId::CoinMagnet, moved.Address(), frame.Rbp(), 0, 0, hero_v);
    Check(Near(moved.Position().x, 3.0f), "Off never pulls again");
    Pump(220);
    Check(image.Hook(cheats::HookId::CoinMagnet) == 0, "the detour goes once no moved coin is left to put back");
    runtime::Change(Cheat::CoinMagnet, 0);
    Pump(2);

    // Air jumps: a new press is a double jump; holding on hands over to the hover once; release re-arms.
    // After the gate: jne +5 (taken: the press path) and test r14b, r14b; jne +0x12 (no press needed).
    run.Put(gate_site.rva + gate_site.length + 7, {0xb8, 0x01, 0x00, 0x00, 0x00, 0xc3});
    run.Put(gate_site.rva + gate_site.length + 7 + 0x12, {0x31, 0xc0, 0xc3});
    run.Put(type_site.rva + type_site.length, {0xc3});
    run.Put(fake_image::BranchTarget(type_site), {0xb8, 0x01, 0x00, 0x00, 0x00, 0xc3});
    alignas(16) uint8_t hero_object[0x800] = {};
    alignas(16) uint8_t ctrl[0x200] = {};
    const uint64_t hero_address = reinterpret_cast<uintptr_t>(hero_object);
    const uint64_t ctrl_address = reinterpret_cast<uintptr_t>(ctrl);
    auto gate = [&](bool pressed, bool held) {
        hero_object[cheats::kHeroJumpPressed] = pressed ? 1 : 0;
        hero_object[cheats::kHeroJumpHeld] = held ? 1 : 0;
        return run.Run(cheats::HookId::AirJumpGate, ctrl_address, 0, hero_address, 1);
    };
    auto type = [&](uint64_t controller) { return static_cast<uint32_t>(run.Run(cheats::HookId::AirJumpType, controller, 0, 0, 0)); };
    Check(gate(true, true) == 1 && type(ctrl_address) == 2, "a mid-air press runs the native double jump");
    Check(gate(false, true) == 0 && type(ctrl_address) == 1, "holding on right after it does not jump again");
    fake_image::SleepMs(300);
    Check(gate(false, true) == 1 && type(ctrl_address) == 1, "holding on hands over to the native hover");
    Check(gate(false, true) == 0, "the hover starts once per press");
    Check(gate(false, false) == 0, "a release does nothing by itself");
    fake_image::SleepMs(300);
    Check(gate(false, true) == 0, "holding again without a press neither jumps nor hovers");
    Check(gate(true, true) == 1 && type(ctrl_address) == 2, "every new press jumps again");
    Check(gate(true, true) == 1 && type(ctrl_address + 8) == 1, "another controller's type call keeps the game's answer");
    runtime::Change(Cheat::InfiniteAirJumps, 0);
    Pump(2);
    Check(image.Hook(cheats::HookId::AirJumpGate) == 0, "Air Jumps Off removes the gate");
    Check(gate(true, true) == 1 && type(ctrl_address) == 1, "Off, a press keeps the game's own second-jump type");
    runtime::Change(Cheat::InfiniteAirJumps, 0);
    Pump(2);

    // No Clip: the collision step's resolver has clipped the velocity the hero asked for. The horizontal lanes go back
    // to what was asked, the vertical lane stays the resolver's. The stand-in code after the site stores xmm0 (the
    // vsubps result) to [r15+0x20] and returns.
    run.Put(no_clip_site.rva + no_clip_site.length, {0xc4, 0xc1, 0x78, 0x11, 0x47, 0x20, 0xc3});
    NoClipFrame step;
    const cheats::Vec4 zero{};
    auto Same4 = [](cheats::Vec4 a, cheats::Vec4 b) {
        return Near(a.x, b.x) && Near(a.y, b.y) && Near(a.z, b.z) && Near(a.w, b.w);
    };
    step.Run(run, {1, 0, 0, 0}, {0, 0, 0, 0});
    Check(Same4(step.Velocity(), {1, 0, 0, 0}) && Same4(step.Result(), zero),
          "a wall that stops the walk is ignored: the request survives, in memory and in xmm0");
    step.Run(run, {0, 0, -2, 0}, {0, 0, 0, 0});
    Check(Same4(step.Velocity(), {0, 0, -2, 0}), "a wall across the other horizontal axis is ignored too");
    step.Run(run, {1, 0, 1, 0}, {0.3f, 0, -0.2f, 0});
    Check(Same4(step.Velocity(), {1, 0, 1, 0}), "a wall that deflects a diagonal walk is ignored");
    step.Run(run, {1, -0.5f, 0, 0}, {1, 0, 0, 0});
    Check(Same4(step.Velocity(), {1, 0, 0, 0}) && Same4(step.Result(), {0, 0.5f, 0, 0}),
          "the floor's vertical response is the game's, with nothing else to change");
    step.Run(run, {1, -0.5f, 1, 0}, {0, 0, 0, 0});
    Check(Same4(step.Velocity(), {1, 0, 1, 0}), "a wall and the floor together: Astro walks on, the floor still holds");
    step.Run(run, {1, 0, 0, 0}, {0.9f, 0.4f, 0, 0});
    Check(Same4(step.Velocity(), {1, 0.4f, 0, 0}), "a ramp keeps the resolver's lift under the asked walk");
    step.Run(run, {0, 5, 0, 0}, {0, 0, 0, 0});
    Check(Same4(step.Velocity(), zero), "a ceiling still stops a jump");
    step.Run(run, {0, 5, 0, 0}, {0, 5, 0, 0});
    Check(Same4(step.Velocity(), {0, 5, 0, 0}) && Same4(step.Result(), zero), "a jump in the open is untouched");
    step.Run(run, {0, -9, 0, 0}, {0, -9, 0, 0});
    Check(Same4(step.Velocity(), {0, -9, 0, 0}), "a fall in the open is untouched");
    step.Run(run, {2, 0, 0, 0}, {1.5f, 0, 0, 0});
    Check(Same4(step.Velocity(), {2, 0, 0, 0}), "a faster walk (Movement Speed) is restored to its own speed");

    const float nan = std::numeric_limits<float>::quiet_NaN();
    step.Run(run, {1, 0, 0, 0}, {nan, 0, 0, 0});
    Check(std::isnan(step.Velocity().x), "a non-finite resolver result is left as the game made it");
    step.Run(run, {nan, 0, 0, 0}, {0, 0, 0, 0});
    Check(Same4(step.Velocity(), zero), "a non-finite request is never restored");
    step.Run(run, {1, 0, 0, 0}, {0, 0, 0, 0}, cheats::Vec4{0, 0, 0, 7});
    Check(Same4(step.Velocity(), zero), "a velocity register that does not match the memory is left alone");

    runtime::Change(Cheat::NoClip, 0);
    Pump(2);
    Check(image.Hook(cheats::HookId::NoClipCollision) == 0, "Off puts the game's code back at once, byte for byte");
    step.Run(run, {1, 0, 0, 0}, {0, 0, 0, 0});
    Check(Same4(step.Velocity(), zero) && Same4(step.Result(), {-1, 0, 0, 0}), "Off, the game's collision decides again");
    runtime::Change(Cheat::NoClip, 0);
    Pump(2);
    Check(image.Hook(cheats::HookId::NoClipCollision) == 1, "back on, the detour is in again");
    step.Run(run, {1, 0, 0, 0}, {0, 0, 0, 0});
    Check(Same4(step.Velocity(), {1, 0, 0, 0}), "back on, the walk goes through walls again");
}

// A feature whose second site cannot be installed must not leave its first site running alone until the
// next refresh (60 ticks): the gate comes out in the same tick and the cheat is withdrawn at once, while
// the other cheats keep their detours.
void TestPartialInstall(FakeImage& image, const fake_game::TreeAddresses& tree) {
    runtime::ResetAll();
    Pump(2);
    runtime::Change(Cheat::NoClip, 0);
    Pump(2);
    Check(image.Hook(cheats::HookId::NoClipCollision) == 1 && image.Hook(cheats::HookId::AirJumpGate) == 0,
          "before the partial install only No Clip is in");
    const cheats::detour::Site& type_site = image.SiteOf(cheats::HookId::AirJumpType);
    const uint8_t foreign[5] = {0x0f, 0x1f, 0x44, 0x00, 0x00};
    Overwrite(image.Base() + type_site.rva, foreign, sizeof(foreign));
    runtime::Change(Cheat::InfiniteAirJumps, 0);
    runtime::GameThreadTick();
    Pump(1);
    Check(image.Hook(cheats::HookId::AirJumpGate) == 0, "the gate installed before the failing type site comes out in the same tick");
    Check(std::memcmp(image.base + type_site.rva, foreign, sizeof(foreign)) == 0, "the site holding foreign bytes is left alone");
    Check(!runtime::Usable(Cheat::InfiniteAirJumps) && runtime::MenuValue(Cheat::InfiniteAirJumps) == 0,
          "Infinite Air Jumps is withdrawn at once, not at the next refresh");
    Check(CheatText(Cheat::InfiniteAirJumps) == "Infinite Air Jumps: detour installation failed.",
          "F10 names the installation failure");
    Check(BoolOf(tree.second_jump_once) == 1, "the once-per-air rule is never lifted for a feature that is not installed");
    Check(runtime::Usable(Cheat::NoClip) && image.Hook(cheats::HookId::NoClipCollision) == 1 &&
              runtime::Usable(Cheat::JumpHeight) && runtime::Usable(Cheat::InfiniteGlide),
          "No Clip keeps its detour and the other cheats stay available");
    Pump(kRefreshTicks);
    Check(image.Hook(cheats::HookId::AirJumpGate) == 0 && !runtime::Usable(Cheat::InfiniteAirJumps) &&
              image.Hook(cheats::HookId::NoClipCollision) == 1,
          "a refresh does not bring the half-installed feature back");
    Overwrite(image.Base() + type_site.rva, type_site.original.data(), type_site.length);
    runtime::Change(Cheat::NoClip, 0);
    Pump(2);
}

} // namespace

int main(int argc, char** argv) {
    if (argc > 1) {
        g_profile = fake_image::ProfileNamed(argv[1]);
        if (g_profile == nullptr) {
            std::printf("FAIL: no profile for %s\n", argv[1]);
            return 1;
        }
    }
    std::printf("Runtime tests for %.*s %s on %s\n", static_cast<int>(P().title.size()), P().title.data(), fake_image::VersionOf(P()),
#if defined(_WIN32)
                "Windows (PE)"
#else
                "Linux (ELF)"
#endif
    );
    fake_image::SetEnv("ASTROHYBRID_CHEAT_JUMP_HEIGHT", "2");
    fake_image::SetEnv("ASTROHYBRID_CHEAT_INFINITE_GLIDE", "1");
    fake_image::SetEnv("ASTROHYBRID_CHEAT_INFINITE_HEALTH", "1");
    fake_image::SetEnv("ASTROHYBRID_CHEAT_MOVEMENT_SPEED", "2");
    fake_image::SetEnv("ASTROHYBRID_CHEAT_COIN_MULTIPLIER", "10");
    fake_image::SetEnv("ASTROHYBRID_CHEAT_INFINITE_AIR_JUMPS", "1");
    fake_image::SetEnv("ASTROHYBRID_CHEAT_NO_CLIP", "1");
    fake_image::SetEnv("ASTROHYBRID_CHEAT_COIN_MAGNET", "1");
    SetBuild(P());

    FakeImage image(P());
    RealMemory heap(0x4000);
    const fake_game::TreeAddresses tree = fake_game::BuildGameTree(heap, heap.Base(), heap.End());
    const cheats::BuildGlobals& globals = P().globals;

    // GameManager -> CoinCounter, which holds the balance and the pending coins.
    alignas(8) uint8_t manager[0x200] = {};
    alignas(8) int32_t counter[2] = {46, 0};
    const uintptr_t counter_address = reinterpret_cast<uintptr_t>(counter);
    std::memcpy(manager + 0x128, &counter_address, sizeof(counter_address));
    image.SetGlobal(globals.game_manager, reinterpret_cast<uintptr_t>(manager));

    runtime::Initialize();
    TestUnavailability(tree);
    runtime::UseImageForTesting(image.Base());

    // Title screen: the game has built no gameplay block yet; only the coin counter exists.
    PumpUntil([] { return runtime::SupportedMask() != 0; });
    Check(runtime::HookFeatures() == 0xfu, "every detour window of the synthetic executable is verified and has a stub");
    Check(runtime::SupportedMask() == cheats::Bit(Cheat::CoinMultiplier), "before a level only the coin multiplier is available");
    Check(!runtime::Usable(Cheat::JumpHeight) && !runtime::Usable(Cheat::MovementSpeed) &&
              !runtime::Usable(Cheat::InfiniteGlide) && !runtime::Usable(Cheat::InfiniteHealth) &&
              !runtime::Usable(Cheat::NoClip) && !runtime::Usable(Cheat::CoinMagnet),
          "the gameplay cheats wait for their blocks");
    Check(image.NoHook(), "no detour is installed before its cheat is usable");
    Check(runtime::MenuValue(Cheat::JumpHeight) == 0, "an unavailable cheat reads Off even though the launcher chose 2x");
    Check(runtime::CoinCounterFound(), "the coin counter is found");
    Check(Is(cheats::Availability::Partial), "the title screen is partly available");

    // The level loads: Hero, Hover, SecondJump and DoubleJump are published first; Move/Speed/Jump
    // also resolve via Hero.
    PublishGameplayRoots(image, tree);
    Pump(4);
    Check(runtime::SupportedMask() == cheats::kAllCheats,
          "every cheat resolves from its roots even before lazy Speed/Jump globals are cached");

    // A Move global that holds another group is rejected by its hash; the Hero child is used instead.
    image.SetGlobal(globals.move, tree.hover);
    Pump(4);
    Check(runtime::Usable(Cheat::MovementSpeed) && Near(FloatOf(tree.speed_base), 16.0f),
          "a wrong-named Move root falls back to Hero.Move");
    Check(Near(FloatOf(tree.duration), 3600.0f), "the rejected root is never written as Move");

    // Publish the dedicated Hero Move, Speed and Jump globals as well.
    image.SetGlobal(globals.move, tree.move);
    image.SetGlobal(globals.speed, tree.speed);
    image.SetGlobal(globals.jump, tree.jump);
    Pump(4);
    Check(runtime::SupportedMask() == cheats::kAllCheats, "every cheat is available once the blocks exist");
    Check(Is(cheats::Availability::Ready) && StatusText() == "Every cheat is available.", "a ready runtime says so");

    // The launcher's values apply at once: 2x speed, 2x jump height, glide, invincibility, and the
    // detours of the three detour cheats.
    Check(Near(FloatOf(tree.speed_base), 16.0f), "Movement Speed 2x doubles BaseSpeed");
    Check(Near(FloatOf(tree.speed_max), 20.0f), "Movement Speed 2x doubles MaxSpeed");
    Check(Near(FloatOf(tree.jump_min), 3.0f), "Jump Height 2x doubles HeightMin");
    Check(Near(FloatOf(tree.jump_max), 6.0f), "Jump Height 2x doubles HeightMax");
    Check(Near(FloatOf(tree.jump_max_speed_y), 14.0f * std::sqrt(2.0f)), "Jump Height 2x scales MaxSpeedY by sqrt(2)");
    Check(Near(FloatOf(tree.duration), 3600.0f), "Infinite Glide raises MaxDuration");
    Check(BoolOf(tree.continuous) == 1, "Infinite Glide sets Continuous");
    Check(BoolOf(tree.invincible) == 1, "Invincibility sets Invincible");
    Check(EnumOf(tree.second_jump_type) == 1 && BoolOf(tree.second_jump_once) == 0,
          "Infinite Air Jumps re-arms the second jump and leaves its hover type alone");
    Check(image.Hook(cheats::HookId::AirJumpGate) == 1 && image.Hook(cheats::HookId::AirJumpType) == 1,
          "Infinite Air Jumps installs the press gate and the type detours");
    Check(Near(FloatOf(tree.double_jump_velocity), fake_game::kDoubleJumpVelocity * std::sqrt(2.0f)),
          "Jump Height 2x with Infinite Air Jumps scales the double jump's VelocityY by sqrt(2)");
    Check(image.Hook(cheats::HookId::NoClipCollision) == 1, "No Clip installs the collision-step detour");
    Check(image.Hook(cheats::HookId::CoinMagnet) == 1, "Coin Magnet installs the coin reach detour");
    TestHandlers(image);
    Pump(12);
    Check(Near(FloatOf(tree.speed_base), 16.0f) && Near(FloatOf(tree.speed_max), 20.0f) &&
              Near(FloatOf(tree.jump_min), 3.0f) && Near(FloatOf(tree.jump_max), 6.0f) &&
              Near(FloatOf(tree.jump_max_speed_y), 14.0f * std::sqrt(2.0f)) &&
              Near(FloatOf(tree.double_jump_velocity), fake_game::kDoubleJumpVelocity * std::sqrt(2.0f)),
          "repeated ticks never multiply again");

    // Each multiplier step applies to the original value; Off restores it exactly.
    for (const auto& [value, scale] : {std::pair{15, 1.5f}, std::pair{20, 2.0f}, std::pair{30, 3.0f}, std::pair{40, 4.0f}, std::pair{60, 6.0f}, std::pair{100, 10.0f}}) {
        while (runtime::MenuValue(Cheat::JumpHeight) != value) runtime::Change(Cheat::JumpHeight, 0);
        const float speed_scale = value <= 40 ? scale : 4.0f;
        if (value <= 40) while (runtime::MenuValue(Cheat::MovementSpeed) != value) runtime::Change(Cheat::MovementSpeed, 0);
        Pump(3);
        Check(Near(FloatOf(tree.jump_min), 1.5f * scale) && Near(FloatOf(tree.jump_max), 3.0f * scale) &&
                  Near(FloatOf(tree.jump_max_speed_y), 14.0f * std::sqrt(scale)) &&
                  Near(FloatOf(tree.double_jump_velocity), fake_game::kDoubleJumpVelocity * std::sqrt(scale)),
              "Jump Height scales the heights by the step and both launch speeds by its square root");
        Check(Near(FloatOf(tree.speed_base), 8.0f * speed_scale) && Near(FloatOf(tree.speed_max), 10.0f * speed_scale),
              "Movement Speed scales BaseSpeed and MaxSpeed by the step");
        Check(Near(FloatOf(tree.duration), 3600.0f) && BoolOf(tree.invincible) == 1,
              "Jump and speed steps leave glide and invincibility alone");
    }
    while (runtime::MenuValue(Cheat::JumpHeight) != 0) runtime::Change(Cheat::JumpHeight, 0);
    while (runtime::MenuValue(Cheat::MovementSpeed) != 0) runtime::Change(Cheat::MovementSpeed, 0);
    Pump(3);
    Check(Near(FloatOf(tree.jump_min), 1.5f) && Near(FloatOf(tree.jump_max), 3.0f) &&
              Near(FloatOf(tree.jump_max_speed_y), 14.0f) && Near(FloatOf(tree.speed_base), 8.0f) &&
              Near(FloatOf(tree.speed_max), 10.0f) && Near(FloatOf(tree.double_jump_velocity), fake_game::kDoubleJumpVelocity),
          "Off restores the original jump and speed values");
    Check(image.Hook(cheats::HookId::AirJumpGate) == 1 && BoolOf(tree.second_jump_once) == 0,
          "Jump Height Off leaves the air jumps on");
    runtime::Change(Cheat::JumpHeight, 0);
    runtime::Change(Cheat::MovementSpeed, 0);
    Pump(3);
    Check(Near(FloatOf(tree.jump_min), 1.5f * 1.5f) && Near(FloatOf(tree.speed_base), 8.0f * 1.5f),
          "the cycle starts again from the original values");
    runtime::ResetAll();
    Pump(2);
    Check(image.NoHook(), "ResetAll removes every detour, byte for byte");
    while (runtime::MenuValue(Cheat::JumpHeight) != 20) runtime::Change(Cheat::JumpHeight, 0);
    while (runtime::MenuValue(Cheat::MovementSpeed) != 20) runtime::Change(Cheat::MovementSpeed, 0);
    while (runtime::MenuValue(Cheat::InfiniteGlide) != 1) runtime::Change(Cheat::InfiniteGlide, 0);
    while (runtime::MenuValue(Cheat::InfiniteHealth) != 1) runtime::Change(Cheat::InfiniteHealth, 0);
    Pump(3);
    Check(Near(FloatOf(tree.double_jump_velocity), fake_game::kDoubleJumpVelocity), "Jump Height alone never touches the double jump");

    // F10 changes are session-only and take effect on the next tick.
    runtime::Change(Cheat::JumpHeight, 1);
    Pump(2);
    Check(Near(FloatOf(tree.jump_min), 4.5f) && Near(FloatOf(tree.jump_max), 9.0f) &&
              Near(FloatOf(tree.jump_max_speed_y), 14.0f * std::sqrt(3.0f)),
          "an F10 change to 3x applies");
    runtime::ResetAll();
    Pump(2);
    Check(Near(FloatOf(tree.speed_base), 8.0f) && Near(FloatOf(tree.speed_max), 10.0f) &&
              Near(FloatOf(tree.jump_min), 1.5f) && Near(FloatOf(tree.jump_max), 3.0f) &&
              Near(FloatOf(tree.jump_max_speed_y), 14.0f),
          "ResetAll restores the floats");
    Check(Near(FloatOf(tree.duration), 1.5f) && BoolOf(tree.continuous) == 0 && BoolOf(tree.invincible) == 0,
          "ResetAll restores the glide and the bools");
    Check(EnumOf(tree.second_jump_type) == 1 && BoolOf(tree.second_jump_once) == 1,
          "ResetAll restores the once-per-air rule");

    // Each detour cheat toggles on its own and turns Off without touching the others.
    runtime::Change(Cheat::InfiniteAirJumps, 0);
    Pump(2);
    Check(BoolOf(tree.second_jump_once) == 0 && image.Hook(cheats::HookId::AirJumpGate) == 1 &&
              image.Hook(cheats::HookId::AirJumpType) == 1 && image.Hook(cheats::HookId::NoClipCollision) == 0 &&
              image.Hook(cheats::HookId::CoinMagnet) == 0 && Near(FloatOf(tree.duration), 1.5f),
          "Infinite Air Jumps alone changes only the second jump");
    runtime::Change(Cheat::InfiniteAirJumps, 0);
    Pump(2);
    Check(BoolOf(tree.second_jump_once) == 1 && image.NoHook(), "Infinite Air Jumps Off restores at once");
    runtime::Change(Cheat::InfiniteGlide, 0);
    runtime::Change(Cheat::InfiniteAirJumps, 0);
    Pump(2);
    Check(Near(FloatOf(tree.duration), 3600.0f) && BoolOf(tree.continuous) == 1 && BoolOf(tree.second_jump_once) == 0 &&
              image.Hook(cheats::HookId::AirJumpGate) == 1,
          "Infinite Glide and Infinite Air Jumps run together");
    runtime::Change(Cheat::InfiniteAirJumps, 0);
    Pump(2);
    Check(Near(FloatOf(tree.duration), 3600.0f) && BoolOf(tree.second_jump_once) == 1 && image.NoHook(),
          "Air Jumps Off keeps Infinite Glide");
    runtime::Change(Cheat::InfiniteGlide, 0);
    runtime::Change(Cheat::NoClip, 0);
    Pump(2);
    Check(image.Hook(cheats::HookId::NoClipCollision) == 1 && image.Hook(cheats::HookId::AirJumpGate) == 0 &&
              image.Hook(cheats::HookId::CoinMagnet) == 0 && BoolOf(tree.invincible) == 0,
          "No Clip alone installs only its detour and writes no parameter");
    runtime::Change(Cheat::NoClip, 0);
    Pump(2);
    Check(image.NoHook(), "No Clip Off removes the detour");
    runtime::Change(Cheat::CoinMagnet, 0);
    Pump(2);
    Check(image.Hook(cheats::HookId::CoinMagnet) == 1 && image.Hook(cheats::HookId::NoClipCollision) == 0 &&
              BoolOf(tree.second_jump_once) == 1,
          "Coin Magnet alone installs only its detour");
    runtime::Change(Cheat::CoinMagnet, 0);
    Pump(2);
    Check(image.NoHook(), "Coin Magnet Off with no coin moved removes the detour at once");

    // The game writes a new baseline (a level reload); the next application scales that one.
    runtime::Change(Cheat::MovementSpeed, 1);
    Pump(2);
    Check(Near(FloatOf(tree.speed_base), 8.0f * 1.5f) && Near(FloatOf(tree.speed_max), 10.0f * 1.5f),
          "the first step is 1.5x");
    Write<float>(tree.speed_base + cheats::kParamValue, 10.0f);
    Pump(4);
    Check(Near(FloatOf(tree.speed_base), 15.0f), "a new baseline from the game is scaled, not overwritten");

    // The game reads a node through an override child: the write must land on that child.
    alignas(8) uint8_t overrides[0x200] = {};
    struct OverrideMemory {
        uint8_t* block;
        unsigned char* At(uintptr_t address) { return reinterpret_cast<unsigned char*>(address); }
    } override_memory{overrides};
    const uintptr_t group = reinterpret_cast<uintptr_t>(overrides);
    const uintptr_t child = group + 0x80;
    fake_game::MakeGroup(override_memory, {group, 0x77777777u, cheats::ParamKind::Group}, child, child);
    fake_game::MakeFloat(override_memory, {child, cheats::kBaseSpeedHash, cheats::ParamKind::Float, group, 0}, 5.0f);
    Write<uint64_t>(tree.speed + cheats::kParamOverrideGroup, group);
    Write<float>(tree.speed_base + cheats::kParamValue, 8.0f);
    runtime::Change(Cheat::MovementSpeed, 1);
    Pump(3);
    Check(Near(FloatOf(child), 5.0f * 2.0f), "the override child the game reads is the one scaled");
    Check(Near(FloatOf(tree.speed_base), 8.0f), "the shadowed node is left alone");
    runtime::ResetAll();
    Pump(2);
    Check(Near(FloatOf(child), 5.0f), "the override child is restored");
    Write<uint64_t>(tree.speed + cheats::kParamOverrideGroup, 0);

    // Coins: only a pickup is multiplied, with Coin Magnet on as well.
    for (int step = 0; step < 3; ++step) runtime::Change(Cheat::CoinMultiplier, 1);
    runtime::Change(Cheat::CoinMagnet, 0);
    Pump(2);
    const int32_t total_before = Read<int32_t>(counter_address);
    Write<int32_t>(counter_address + 4, 1);
    Pump(2);
    Check(Read<int32_t>(counter_address + 4) == 10 && Read<int32_t>(counter_address) == total_before,
          "a one-coin pickup at 10x leaves ten pending coins and the balance alone");
    Write<int32_t>(counter_address + 4, 15);
    Pump(2);
    Check(Read<int32_t>(counter_address + 4) == 60, "a five-coin pickup adds forty-five");
    Write<int32_t>(counter_address, 2000);
    Write<int32_t>(counter_address + 4, 0);
    Pump(2);
    Check(Read<int32_t>(counter_address) == 2000 && Read<int32_t>(counter_address + 4) == 0, "a loaded save is left alone");
    Write<int32_t>(counter_address + 4, 4);
    Pump(2);
    const int32_t pending = Read<int32_t>(counter_address + 4);
    Check(pending == 40, "a four-coin pickup adds thirty-six");
    Write<int32_t>(counter_address, 2000 + pending);
    Write<int32_t>(counter_address + 4, 0);
    Pump(2);
    Check(Read<int32_t>(counter_address) == 2040 && Read<int32_t>(counter_address + 4) == 0, "banking pending coins is not a pickup");
    Write<int32_t>(counter_address + 4, 700);
    Pump(2);
    Check(Read<int32_t>(counter_address + 4) == 700, "a restored pending count is not a pickup");
    Write<int32_t>(counter_address + 4, 0);
    Pump(2);
    // The level unloads: Hero disappears and nothing is written to it any more.
    runtime::Change(Cheat::MovementSpeed, 0);
    runtime::Change(Cheat::InfiniteAirJumps, 0);
    runtime::Change(Cheat::NoClip, 0);
    Pump(2);
    Check(image.Hook(cheats::HookId::AirJumpGate) == 1 && image.Hook(cheats::HookId::NoClipCollision) == 1 &&
              image.Hook(cheats::HookId::CoinMagnet) == 1,
          "air jumps, No Clip and the magnet run together");
    image.SetGlobal(globals.hero, 0);
    image.SetGlobal(globals.move, 0);
    image.SetGlobal(globals.speed, 0);
    image.SetGlobal(globals.jump, 0);
    image.SetGlobal(globals.second_jump, 0);
    image.SetGlobal(P().double_jump, 0);
    Write<float>(tree.jump_min + cheats::kParamValue, 123.0f);
    Pump(4);
    Check(!runtime::Usable(Cheat::InfiniteAirJumps) && !runtime::Usable(Cheat::NoClip) && !runtime::Usable(Cheat::CoinMagnet),
          "the detour cheats are withdrawn with the level");
    Check(image.NoHook(), "every detour is removed when the level unloads");
    Check(!runtime::Usable(Cheat::JumpHeight) && !runtime::Usable(Cheat::MovementSpeed) &&
              !runtime::Usable(Cheat::InfiniteHealth),
          "the Hero cheats become unavailable");
    Check(runtime::Usable(Cheat::InfiniteGlide), "the Hover cheat stays available");
    Check(Near(FloatOf(tree.jump_min), 123.0f), "a block that is gone is never written");
    image.SetGlobal(globals.hero, tree.hero);
    image.SetGlobal(globals.move, tree.move);
    image.SetGlobal(globals.speed, tree.speed);
    image.SetGlobal(globals.jump, tree.jump);
    image.SetGlobal(globals.second_jump, tree.second_jump);
    image.SetGlobal(P().double_jump, tree.double_jump);
    // The reloaded level builds its blocks again with the game's defaults.
    Write<float>(tree.jump_min + cheats::kParamValue, 1.5f);
    Write<uint8_t>(tree.second_jump_once + cheats::kParamBoolValue, 1);
    Write<float>(tree.double_jump_velocity + cheats::kParamValue, fake_game::kDoubleJumpVelocity);
    Pump(3);
    Check(runtime::Usable(Cheat::JumpHeight) && runtime::Usable(Cheat::MovementSpeed) &&
              runtime::Usable(Cheat::InfiniteAirJumps) && runtime::Usable(Cheat::CoinMagnet) && runtime::Usable(Cheat::NoClip),
          "blocks that come back are resolved again");
    Check(image.Hook(cheats::HookId::AirJumpGate) == 1 && image.Hook(cheats::HookId::NoClipCollision) == 1 &&
              image.Hook(cheats::HookId::CoinMagnet) == 1,
          "the detours come back with the level");

    // A site the game (or anything else) rewrote while the detour was in is never written again.
    const cheats::detour::Site& magnet_site = image.SiteOf(cheats::HookId::CoinMagnet);
    const uint8_t foreign[5] = {0x90, 0x90, 0x90, 0x90, 0x90};
    Overwrite(image.Base() + magnet_site.rva, foreign, sizeof(foreign));
    runtime::Change(Cheat::CoinMagnet, 0);
    Pump(kRefreshTicks);
    Check(std::memcmp(image.base + magnet_site.rva, foreign, 5) == 0 && !runtime::Usable(Cheat::CoinMagnet),
          "foreign bytes at a site are left alone and withdraw that cheat");
    Check(runtime::Usable(Cheat::NoClip) && runtime::Usable(Cheat::InfiniteAirJumps) && runtime::Usable(Cheat::JumpHeight),
          "the other cheats stay available");
    Overwrite(image.Base() + magnet_site.rva, magnet_site.original.data(), magnet_site.length);

    TestPartialInstall(image, tree);

    // Shutdown restores on the next tick.
    runtime::Shutdown();
    Pump(2);
    Check(runtime::Stopped(), "shutdown stops the runtime");
    Check(Near(FloatOf(tree.duration), 1.5f) && BoolOf(tree.invincible) == 0 && BoolOf(tree.second_jump_once) == 1 &&
              image.NoHook(),
          "shutdown restored the values and removed every detour");
    Pump(2);
    Check(runtime::SupportedMask() == 0, "a stopped runtime stays Off");
    Check(Is(cheats::Availability::Stopped), "a stopped runtime says so");

    runtime::UseImageForTesting(0);
    if (g_failures != 0) {
        std::printf("%d runtime test(s) failed\n", g_failures);
        return 1;
    }
    std::printf("Runtime tests passed\n");
    return 0;
}
