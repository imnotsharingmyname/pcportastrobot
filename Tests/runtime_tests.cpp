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
#include <filesystem>
#include <fstream>
#include <iterator>
#include <limits>
#include <optional>
#include <string>
#include <memory>
#include <string_view>
#include <thread>
#include <utility>
#include <vector>

using astro::cheats::Cheat;
namespace cheats = astro::cheats;
namespace runtime = astro::cheats::runtime;
using fake_image::Access;
using fake_image::FakeImage;
using fake_image::kAmdImageSize;
using fake_image::kIntelImageSize;

namespace {
std::atomic<uint64_t> g_virtual_queries{0};
std::atomic<uint64_t> g_page_queries{0};
} // namespace

#if defined(_WIN32)
// vq_probe.h sends the runtime's memory queries here.
#undef VirtualQuery
#undef K32QueryWorkingSetEx
extern "C" SIZE_T ProbeVirtualQuery(LPCVOID address, PMEMORY_BASIC_INFORMATION info, SIZE_T size) {
    g_virtual_queries.fetch_add(1, std::memory_order_relaxed);
    return VirtualQuery(address, info, size);
}
extern "C" BOOL ProbeQueryWorkingSetEx(HANDLE process, PVOID info, DWORD size) {
    g_page_queries.fetch_add(1, std::memory_order_relaxed);
    return K32QueryWorkingSetEx(process, info, size);
}
#endif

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

// More ticks than any re-apply, re-check or rediscovery the runtime does on its own.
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

constexpr uint32_t kAllFeatures = (uint32_t{1} << cheats::kHookFeatureCount) - 1u;

uint32_t ExpectedAllMask() {
    return P().title == "PPSA21564" ? cheats::kPpsa21564Cheats : cheats::kAllCheats;
}

uint32_t ExpectedNonTreeMask() {
    uint32_t mask = cheats::Bit(Cheat::UnlockAllLevels);
    if (P().title != "PPSA21564") {
        mask |= cheats::Bit(Cheat::InfiniteTime) | cheats::Bit(Cheat::TimerMultiplier) | cheats::Bit(Cheat::OneHitKill);
    }
    return mask;
}

bool OnlyUnlockReady() {
    return Is(cheats::Availability::Partial) && runtime::SupportedMask() == ExpectedNonTreeMask();
}

bool IsUnlockSite(size_t i) {
    if (!cheats::Present(P().sites[i].site)) return false;
    const cheats::HookFeature feature = P().sites[i].feature;
    return feature == cheats::HookFeature::UnlockQueries || feature == cheats::HookFeature::UnlockGuard;
}

int Hooked(const FakeImage& image, cheats::HookFeature feature) {
    int in = 0;
    int out = 0;
    int other = 0;
    for (size_t i = 0; i < cheats::kHookCount; ++i) {
        if (P().sites[i].feature != feature || !cheats::Present(P().sites[i].site)) continue;
        const int state = image.Hook(static_cast<cheats::HookId>(i));
        (state == 1 ? in : state == 0 ? out : other) += 1;
    }
    return other == 0 && out == 0 ? 1 : other == 0 && in == 0 ? 0 : -1;
}

bool RelaunchUnlock(int value) {
    runtime::UseLauncherValueForTesting(Cheat::UnlockAllLevels, value);
    return runtime::MenuValue(Cheat::UnlockAllLevels) == value;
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
        Check(PumpUntil([] { return OnlyUnlockReady(); }),
              "an unreadable page is retried instead of rejecting the image for the session");
        runtime::UseImageForTesting(0);
    }

    {
        fake_image::SetEnv("ASTROHYBRID_GAME_VERSION", "01.001.000");
        runtime::UseImageForTesting(intel.Base());
        Check(PumpUntil([] { return Is(cheats::Availability::UnsupportedBuild); }), "another game version is unsupported");
        Check(StatusText().find(std::string(P().title) + " 01.001.000") != std::string::npos, "the menu names the unsupported build");
        SetBuild(P());
        // The build is final for a process; a new image is the only way the gate is evaluated again.
        runtime::UseImageForTesting(intel.Base());
        Check(PumpUntil([] { return OnlyUnlockReady(); }),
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
        runtime::UseImageForTesting(named_other.Base());
        Check(PumpUntil([] { return Is(cheats::Availability::TreeNotReady) || Is(cheats::Availability::Partial); }),
              "an executable started without a build name is matched to its own profile");
        Check(runtime::HookFeatures() == kAllFeatures, "its detour windows are the ones of its own profile");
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
        Check(runtime::HookFeatures() == (kAllFeatures & ~cheats::FeatureBit(cheats::HookFeature::NoClip)),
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

    {
        // The resolver's velocity pointer is checked like the hero's code: a change there withdraws No Clip whole.
        FakeImage velocity_changed(P());
        const cheats::HookCheck& velocity = P().hook_checks[15];
        Check(std::string_view(velocity.bytes.name) == "Collision resolver velocity", "the resolver window follows the hero's");
        velocity_changed.base[velocity.bytes.rva + 4] ^= 0x10u;
        PublishGameplayRoots(velocity_changed, tree);
        runtime::UseImageForTesting(velocity_changed.Base());
        Check(PumpUntil([] { return runtime::Usable(Cheat::InfiniteHealth); }), "the image with a changed resolver is verified");
        Check(runtime::HookFeatures() == (kAllFeatures & ~cheats::FeatureBit(cheats::HookFeature::NoClip)) && !runtime::Usable(Cheat::NoClip),
              "a changed resolver velocity offset refuses No Clip alone");
        Check(velocity_changed.Hook(cheats::HookId::NoClipCollision) == 0 && velocity_changed.Hook(cheats::HookId::NoClipVelocity) == 0 &&
                  velocity_changed.Hook(cheats::HookId::CoinMagnet) == 1,
              "neither No Clip site is written");
        runtime::UseImageForTesting(0);
        Pump(3);
        Check(velocity_changed.NoHook(), "leaving that image removes its detours");
    }
}

// The real handlers, run through the real stubs from the synthetic image: each site keeps the game's
// instruction, and the code around it is replaced by a few stand-in instructions that return.
typedef float V4 __attribute__((vector_size(16)));
struct Registers {
    uint64_t rbx, rbp, r15, r14, r13, r12;
};
using Enter = uint64_t(__attribute__((sysv_abi))*)(const Registers* registers, uint64_t target, V4 xmm0);

struct Executor {
    FakeImage& image;
    uint8_t* code = nullptr;

    explicit Executor(FakeImage& owner) : image(owner) {
        // push rbp/rbx/r12-r15; load them from *rdi; zero eax (ZF=1); call the site in rsi; restore.
        static const uint8_t kEnter[] = {0x55, 0x53, 0x41, 0x54, 0x41, 0x55, 0x41, 0x56, 0x41, 0x57, 0x48, 0x8b, 0x1f, 0x48,
                                         0x8b, 0x6f, 0x08, 0x4c, 0x8b, 0x7f, 0x10, 0x4c, 0x8b, 0x77, 0x18, 0x4c, 0x8b, 0x6f,
                                         0x20, 0x4c, 0x8b, 0x67, 0x28, 0x48, 0x8d, 0x64, 0x24, 0xf8, 0x31, 0xc0, 0xff, 0xd6,
                                         0x48, 0x8d, 0x64, 0x24, 0x08, 0x41, 0x5f, 0x41, 0x5e, 0x41, 0x5d, 0x41, 0x5c, 0x5b,
                                         0x5d, 0xc3};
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

    uint64_t Run(cheats::HookId id, uint64_t rbx, uint64_t rbp, uint64_t r15, uint64_t r14, V4 xmm0 = V4{}, uint64_t r13 = 0,
                 uint64_t r12 = 0) {
        const uint32_t rva = image.SiteOf(id).rva;
        const Registers registers{rbx, rbp, r15, r14, r13, r12};
        return reinterpret_cast<Enter>(code)(&registers, image.Base() + rva, xmm0);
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

// A collision-step frame: the target the resolver returned at +0 (r15, and r14 before the resolver), the vsubps result
// at +0x20, the target the step was given at [rbp-0x140], the position at +0x100. The controller holds the velocity
// at +0x60.
struct alignas(16) NoClipFrame {
    uint8_t bytes[0x200] = {};
    alignas(16) uint8_t controller[0x100] = {};
    alignas(16) uint8_t hero[0x1000] = {};
    uintptr_t Rbp() { return reinterpret_cast<uintptr_t>(bytes) + 0x180; }
    uintptr_t Target() { return reinterpret_cast<uintptr_t>(bytes); }
    uintptr_t Controller() { return reinterpret_cast<uintptr_t>(controller); }
    uintptr_t Position() { return reinterpret_cast<uintptr_t>(bytes) + 0x100; }
    cheats::Vec4 Velocity() { return Read<cheats::Vec4>(Target()); }
    cheats::Vec4 Result() { return Read<cheats::Vec4>(Target() + 0x20); }
    cheats::Vec4 Speed() { return Read<cheats::Vec4>(Controller() + cheats::kControllerVelocity); }
    void SetSpeed(cheats::Vec4 v) { Write<cheats::Vec4>(Controller() + cheats::kControllerVelocity, v); }

    // Before the resolver calls: the step's target is in [r14], the velocity in the controller.
    void CaptureAt(Executor& run, uintptr_t controller, cheats::Vec4 asked, cheats::Vec4 velocity) {
        Write<cheats::Vec4>(Target(), asked);
        Write<cheats::Vec4>(controller + cheats::kControllerVelocity, velocity);
        run.Run(cheats::HookId::NoClipVelocity, Rbp(), Rbp(), 0, Target(), V4{}, controller, 0);
    }

    void Capture(Executor& run, cheats::Vec4 asked, cheats::Vec4 velocity) {
        CaptureAt(run, Controller(), asked, velocity);
    }

    // After them: xmm0 holds the resolver's target unless `register_copy` says otherwise.
    void RunAt(Executor& run, uintptr_t controller, cheats::Vec4 asked, cheats::Vec4 resolved,
               uintptr_t target_at, std::optional<cheats::Vec4> register_copy = {}) {
        std::memcpy(bytes + 0x180 - 0x140, &asked, sizeof(asked));
        const cheats::Vec4 lanes = register_copy.value_or(resolved);
        V4 xmm0;
        std::memcpy(&xmm0, &lanes, sizeof(xmm0));
        run.Run(cheats::HookId::NoClipCollision, Position(), Rbp(), target_at, 0, xmm0, controller,
                reinterpret_cast<uintptr_t>(hero));
    }

    void Run(Executor& run, cheats::Vec4 asked, cheats::Vec4 resolved, std::optional<cheats::Vec4> register_copy = {}) {
        std::memcpy(bytes, &resolved, sizeof(resolved));
        RunAt(run, Controller(), asked, resolved, Target(), register_copy);
    }

    // A whole step: capture, the resolver's target and velocity, then the restore.
    void Step(Executor& run, cheats::Vec4 asked, cheats::Vec4 resolved, cheats::Vec4 velocity, cheats::Vec4 slid) {
        Capture(run, asked, velocity);
        SetSpeed(slid);
        Run(run, asked, resolved);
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
    const cheats::detour::Site& capture_site = image.SiteOf(cheats::HookId::NoClipVelocity);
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
    run.Put(capture_site.rva + capture_site.length, {0xc3});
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

    // The fourth lane is padding in the game's position and velocity vectors: non-finite bits there must
    // not reject the step, and the lanes the handler does not own stay untouched.
    step.Step(run, {1, 0, 1, nan}, {0, 0, 0, nan}, {3, 0, 3, nan}, {0, 0, 0, nan});
    Check(step.Velocity().x == 1 && step.Velocity().z == 1 && step.Velocity().y == 0 &&
              step.Speed().x == 3 && step.Speed().z == 3 && step.Speed().y == 0 && std::isnan(step.Speed().w),
          "non-finite padding in the target and velocity does not reject or corrupt the spatial lanes");
    step.Step(run, {1, 0, 1, 7}, {0, 0.4f, 0, 9}, {2, 3, 2, 5}, {1.8f, 0.4f, 0, 6});
    Check(step.Velocity().x == 1 && step.Velocity().y == 0.4f && step.Velocity().z == 1 && step.Velocity().w == 9 &&
              step.Speed().x == 2 && step.Speed().y == 0.4f && step.Speed().z == 2 && step.Speed().w == 6,
          "horizontal lanes are restored while vertical and padding lanes stay the resolver's");

    // A controller that disappears or is re-created at the same address never reuses a stale capture.
    {
        NoClipFrame other_frame;
        other_frame.SetSpeed(zero);
        step.Capture(run, {1, 0, 0, 0}, {4, 0, 0, 0});
        other_frame.Run(run, {1, 0, 0, 0}, {0, 0, 0, 0});
        Check(Same4(other_frame.Velocity(), {1, 0, 0, 0}) && Same4(other_frame.Speed(), zero),
              "a capture from another controller is never applied after the controller changes");
        other_frame.Capture(run, {1, 0, 0, 0}, {7, 0, 0, 0});
        other_frame.SetSpeed(zero);
        other_frame.Run(run, {1, 0, 0, 0}, {0, 0, 0, 0});
        Check(other_frame.Speed().x == 7 && other_frame.Velocity().x == 1,
              "the new controller at another address works on its first frame");
    }
    {
        NoClipFrame reused;
        reused.Capture(run, {1, 0, 0, 0}, {4, 0, 0, 0});
        reused.Capture(run, {1, 0, 0, 0}, {7, 0, 0, 0});
        reused.SetSpeed(zero);
        reused.Run(run, {1, 0, 0, 0}, {0, 0, 0, 0});
        Check(reused.Speed().x == 7 && reused.Velocity().x == 1,
              "a new instance reusing the same controller address replaces the old capture");
    }
    {
        NoClipFrame low;
        low.Capture(run, {1, 0, 0, 0}, {4, 0, 0, 0});
        const cheats::Vec4 resolved{0, 0, 0, 0};
        Write<cheats::Vec4>(low.Target(), resolved);
        V4 xmm0;
        std::memcpy(&xmm0, &resolved, sizeof(xmm0));
        run.Run(cheats::HookId::NoClipCollision, low.Position(), low.Rbp(), low.Target(), 0, xmm0, 0x10, 0);
        Check(Same4(low.Velocity(), resolved), "an invalid controller pointer is rejected without touching the target");
        low.SetSpeed(zero);
        low.Run(run, {1, 0, 0, 0}, {0, 0, 0, 0});
        Check(low.Velocity().x == 1 && Same4(low.Speed(), zero),
              "the invalid step drops the stale capture and the target recovers on the valid pointer");
        low.Step(run, {1, 0, 0, 0}, {0, 0, 0, 0}, {4, 0, 0, 0}, {0, 0, 0, 0});
        Check(low.Velocity().x == 1 && low.Speed().x == 4, "a fresh step after the invalid pointer restores velocity");
    }
    {
        RealMemory bad(0x1000);
        const cheats::Vec4 asked{1, 0, 0, 0};
        const cheats::Vec4 resolved{0, 0, 0, 0};
        const cheats::Vec4 velocity{4, 0, 0, 0};
        Write<cheats::Vec4>(bad.Base() + cheats::kControllerVelocity, velocity);
        fake_image::Protect(bad.Base(), 0x1000, Access::None);
        Write<cheats::Vec4>(step.Target(), asked);
        run.Run(cheats::HookId::NoClipVelocity, step.Rbp(), step.Rbp(), 0, step.Target(), V4{}, bad.Base(), 0);
        Write<cheats::Vec4>(step.Target(), resolved);
        step.RunAt(run, bad.Base(), asked, resolved, step.Target());
        Check(Same4(step.Velocity(), resolved), "temporarily unreadable controller memory rejects the step fail-closed");
        fake_image::Protect(bad.Base(), 0x1000, Access::ReadWrite);
        Write<cheats::Vec4>(bad.Base() + cheats::kControllerVelocity, velocity);
        step.CaptureAt(run, bad.Base(), asked, velocity);
        Write<cheats::Vec4>(bad.Base() + cheats::kControllerVelocity, resolved);
        Write<cheats::Vec4>(step.Target(), resolved);
        step.RunAt(run, bad.Base(), asked, resolved, step.Target());
        Check(step.Velocity().x == 1 && Read<cheats::Vec4>(bad.Base() + cheats::kControllerVelocity).x == 4,
              "capture and restore recover once the controller memory is readable again");

        RealMemory target_pages(0x2000);
        const uintptr_t guarded_target = target_pages.Base() + 0x1000 - sizeof(cheats::Vec4);
        Write<cheats::Vec4>(guarded_target, resolved);
        step.Capture(run, asked, velocity);
        fake_image::Protect(target_pages.Base(), 0x1000, Access::None);
        step.RunAt(run, step.Controller(), asked, resolved, guarded_target);
        fake_image::Protect(target_pages.Base(), 0x1000, Access::ReadWrite);
        Write<cheats::Vec4>(guarded_target, resolved);
        step.Capture(run, asked, velocity);
        Write<cheats::Vec4>(step.Controller() + cheats::kControllerVelocity, resolved);
        step.RunAt(run, step.Controller(), asked, resolved, guarded_target);
        Check(Read<cheats::Vec4>(guarded_target).x == 1 && step.Speed().x == 4,
              "a temporarily unreadable target rejects the step and recovers once readable");
    }
    {
        RealMemory controller_mem(0x1000);
        NoClipFrame lost;
        const cheats::Vec4 asked{1, 0, 0, 0};
        const cheats::Vec4 resolved{0, 0, 0, 0};
        lost.CaptureAt(run, controller_mem.Base(), asked, {4, 0, 0, 0});
        fake_image::Protect(controller_mem.Base(), 0x1000, Access::None);
        Write<cheats::Vec4>(lost.Target(), resolved);
        lost.RunAt(run, controller_mem.Base(), asked, resolved, lost.Target());
        fake_image::Protect(controller_mem.Base(), 0x1000, Access::ReadWrite);
        Write<cheats::Vec4>(controller_mem.Base() + cheats::kControllerVelocity, zero);
        Write<cheats::Vec4>(lost.Target(), resolved);
        lost.RunAt(run, controller_mem.Base(), asked, resolved, lost.Target());
        Check(lost.Velocity().x == 1 && Same4(lost.Speed(), zero),
              "a capture whose controller memory vanished is dropped instead of being reused");
    }
    {
        // Repeated rejections leave no sticky state: recovery is automatic on the next valid step.
        NoClipFrame repeated;
        for (int i = 0; i < 64; ++i) {
            repeated.Capture(run, {1, 0, 0, 0}, {4, 0, 0, 0});
            repeated.SetSpeed(zero);
            repeated.Run(run, {nan, 0, 0, 0}, {0, 0, 0, 0});
        }
        repeated.Step(run, {1, 0, 0, 0}, {0, 0, 0, 0}, {4, 0, 0, 0}, {0, 0, 0, 0});
        Check(repeated.Velocity().x == 1 && repeated.Speed().x == 4,
              "a long rejection sequence recovers automatically when valid values return");
    }
    {
        // Off and On during an invalid reference discard the old capture and keep working afterwards.
        NoClipFrame toggle;
        toggle.Capture(run, {1, 0, 0, 0}, {4, 0, 0, 0});
        toggle.SetSpeed(zero);
        toggle.Run(run, {nan, 0, 0, 0}, {0, 0, 0, 0});
        runtime::Change(Cheat::NoClip, 0);
        Pump(2);
        runtime::Change(Cheat::NoClip, 0);
        Pump(2);
        toggle.SetSpeed(zero);
        toggle.Run(run, {1, 0, 0, 0}, {0, 0, 0, 0});
        Check(toggle.Speed().x == 0 && toggle.Velocity().x == 1,
              "after Off and On a capture taken before Off is never restored, while the target still works");
        toggle.Step(run, {1, 0, 0, 0}, {0, 0, 0, 0}, {4, 0, 0, 0}, {0, 0, 0, 0});
        Check(toggle.Velocity().x == 1 && toggle.Speed().x == 4,
              "after Off and On the fresh capture and restore work automatically");
    }
    {
        // A target restored by the detour but overwritten afterwards by the game does not poison later frames.
        NoClipFrame overwritten;
        overwritten.Step(run, {1, 0, 0, 0}, {0, 0, 0, 0}, {4, 0, 0, 0}, {0, 0, 0, 0});
        Write<cheats::Vec4>(overwritten.Target(), {0, 0, 0, 0});
        Write<cheats::Vec4>(overwritten.Position(), {0, 0, 0, 0});
        overwritten.Step(run, {1, 0, 0, 0}, {0, 0, 0, 0}, {4, 0, 0, 0}, {0, 0, 0, 0});
        Check(overwritten.Velocity().x == 1 && overwritten.Speed().x == 4,
              "a position overwritten after the detour is restored again on the next frame");
    }

    // The resolver also slides the hero's velocity along what it hit; the next frame integrates from it, so
    // the horizontal lanes go back to what the step started with and the vertical lane stays the resolver's.
    step.Step(run, {1, 0, 0, 0}, {0, 0, 0, 0}, {4, 0, 0, 0}, {0, 0, 0, 0});
    Check(Same4(step.Velocity(), {1, 0, 0, 0}) && Same4(step.Speed(), {4, 0, 0, 0}),
          "a wall no longer eats the walk's velocity: the next frame still walks into it");
    step.Step(run, {1, 0, 1, 0}, {1, 0, 0, 0}, {3, 0, 3, 0}, {3, 0, 0, 0});
    Check(Same4(step.Velocity(), {1, 0, 1, 0}) && Same4(step.Speed(), {3, 0, 3, 0}),
          "a wall that turns a diagonal walk into a slide keeps the diagonal");
    step.Step(run, {1, -0.5f, 1, 0}, {0, 0, 0, 0}, {2, -1, 2, 0}, {0, 0, 0, 0});
    Check(Same4(step.Velocity(), {1, 0, 1, 0}) && Same4(step.Speed(), {2, 0, 2, 0}),
          "a corner with the floor: every wall is ignored and the floor still stops the fall");
    step.Step(run, {1, -0.5f, 0, 0}, {1, 0, 0, 0}, {2, -5, 0, 0}, {2, 0, 0, 0});
    Check(Same4(step.Speed(), {2, 0, 0, 0}), "a landing keeps the floor's vertical response");
    step.Step(run, {1, 0, 0, 0}, {0.9f, 0.4f, 0, 0}, {2, 0, 0, 0}, {1.8f, 0.4f, 0, 0});
    Check(Same4(step.Velocity(), {1, 0.4f, 0, 0}) && Same4(step.Speed(), {2, 0.4f, 0, 0}),
          "a ramp keeps the resolver's lift under the asked speed");
    step.Step(run, {0, 5, 0, 0}, {0, 0, 0, 0}, {0, 8, 0, 0}, {0, 0, 0, 0});
    Check(Same4(step.Speed(), zero), "a ceiling still stops a jump's velocity");
    step.Step(run, {0, 5, 0, 0}, {0, 5, 0, 0}, {0, 8, 0, 0}, {0, 8, 0, 0});
    Check(Same4(step.Speed(), {0, 8, 0, 0}), "a jump in the open keeps its velocity");
    step.Step(run, {2, 0, 0, 0}, {0, 0, 0, 0}, {6, 0, 0, 0}, {0, 0, 0, 0});
    Check(Same4(step.Speed(), {6, 0, 0, 0}), "a faster walk (Movement Speed) keeps its own speed");
    step.Step(run, {1, 0, 0, 0}, {0, 0, 0, 0}, {1, 0, 0, 0}, {-6, 3, 0, 0});
    Check(Same4(step.Velocity(), {1, 0, 0, 0}) && Same4(step.Speed(), {-6, 3, 0, 0}),
          "a velocity the game made longer (a bounce) is not a slide and stays the game's");
    step.Capture(run, {1, 0, 0, 0}, {4, 0, 0, 0});
    step.SetSpeed(zero);
    step.Run(run, {2, 0, 0, 0}, {0, 0, 0, 0});
    Check(Same4(step.Velocity(), {2, 0, 0, 0}) && Same4(step.Speed(), zero),
          "a step whose target is not the captured one never gets that velocity");
    step.SetSpeed(zero);
    step.Run(run, {1, 0, 0, 0}, {0, 0, 0, 0});
    Check(Same4(step.Speed(), zero), "a step that was not captured keeps the resolver's velocity");
    const cheats::Vec4 broken{nan, 0, 0, 0};
    step.Capture(run, {1, 0, 0, 0}, broken);
    step.SetSpeed(zero);
    step.Run(run, {1, 0, 0, 0}, {0, 0, 0, 0});
    Check(Same4(step.Speed(), zero), "a non-finite velocity is never captured");
    {
        // Two steps in flight (two threads, or a nested call) each get their own velocity back.
        NoClipFrame outer;
        NoClipFrame inner;
        outer.Capture(run, {1, 0, 0, 0}, {5, 0, 0, 0});
        inner.Capture(run, {0, 0, 1, 0}, {0, 0, 7, 0});
        inner.SetSpeed(zero);
        inner.Run(run, {0, 0, 1, 0}, {0, 0, 0, 0});
        outer.SetSpeed(zero);
        outer.Run(run, {1, 0, 0, 0}, {0, 0, 0, 0});
        Check(Same4(inner.Speed(), {0, 0, 7, 0}) && Same4(outer.Speed(), {5, 0, 0, 0}),
              "interleaved steps keep their own velocities");
    }

    // Off takes both sites out and forgets what was captured; repeated toggles leave nothing behind.
    for (int round = 0; round < 3; ++round) {
        step.Capture(run, {1, 0, 0, 0}, {4, 0, 0, 0});
        runtime::Change(Cheat::NoClip, 0);
        Pump(2);
        Check(image.Hook(cheats::HookId::NoClipCollision) == 0 && image.Hook(cheats::HookId::NoClipVelocity) == 0,
              "Off puts the game's code back at both sites at once, byte for byte");
        step.Step(run, {1, 0, 0, 0}, {0, 0, 0, 0}, {4, 0, 0, 0}, {0, 0, 0, 0});
        Check(Same4(step.Velocity(), zero) && Same4(step.Result(), {-1, 0, 0, 0}) && Same4(step.Speed(), zero),
              "Off, the game's collision decides again, for the target and the velocity");
        runtime::Change(Cheat::NoClip, 0);
        Pump(2);
        Check(image.Hook(cheats::HookId::NoClipCollision) == 1 && image.Hook(cheats::HookId::NoClipVelocity) == 1,
              "back on, both detours are in again");
        step.SetSpeed(zero);
        step.Run(run, {1, 0, 0, 0}, {0, 0, 0, 0});
        Check(Same4(step.Velocity(), {1, 0, 0, 0}) && Same4(step.Speed(), zero),
              "back on, a velocity captured before Off is never restored");
        step.Step(run, {1, 0, 0, 0}, {0, 0, 0, 0}, {4, 0, 0, 0}, {0, 0, 0, 0});
        Check(Same4(step.Velocity(), {1, 0, 0, 0}) && Same4(step.Speed(), {4, 0, 0, 0}),
              "back on, the walk goes through walls again");
    }
}

// A feature whose second site cannot be installed must not leave its first site running alone until the
// next refresh (60 ticks): the gate comes out in the same tick and the cheat is withdrawn at once, while
// the other cheats keep their detours.
struct TimerRegs {
    uint64_t rax;
    uint64_t rbx;
    uint64_t rdi;
    uint64_t rbp;
    uint64_t r14;
    uint64_t target;
    uint64_t rflags;
    float xmm0;
    float xmm1;
};
static_assert(offsetof(TimerRegs, target) == 0x28 && offsetof(TimerRegs, rflags) == 0x30 &&
              offsetof(TimerRegs, xmm0) == 0x38 && offsetof(TimerRegs, xmm1) == 0x3c);
using RunTimerSite = void(__attribute__((sysv_abi))*)(TimerRegs* regs);

struct TimerRun {
    FakeImage& image;
    uint8_t* code = nullptr;

    explicit TimerRun(FakeImage& owner) : image(owner) {
        static const uint8_t kRun[] = {
            0x55, 0x53, 0x41, 0x56, 0x41, 0x57, 0x57,
            0x4c, 0x8b, 0x5f, 0x28, 0x48, 0x8b, 0x07, 0x48, 0x8b, 0x5f, 0x08, 0x48, 0x8b, 0x6f, 0x18,
            0x4c, 0x8b, 0x77, 0x20, 0xc5, 0xfa, 0x10, 0x47, 0x38, 0xc5, 0xfa, 0x10, 0x4f, 0x3c,
            0x48, 0x8b, 0x7f, 0x10, 0x41, 0xff, 0xd3,
            0x48, 0x87, 0x3c, 0x24, 0x9c, 0x48, 0x89, 0x07, 0x58, 0x48, 0x89, 0x47, 0x30,
            0x48, 0x89, 0x5f, 0x08, 0x48, 0x89, 0x6f, 0x18, 0x4c, 0x89, 0x77, 0x20,
            0xc5, 0xfa, 0x11, 0x47, 0x38, 0xc5, 0xfa, 0x11, 0x4f, 0x3c,
            0x58, 0x48, 0x89, 0x47, 0x10,
            0x41, 0x5f, 0x41, 0x5e, 0x5b, 0x5d, 0xc3};
        code = fake_image::Reserve(0, 0x1000);
        fake_image::Protect(reinterpret_cast<uintptr_t>(code), 0x1000, Access::ReadWrite);
        std::memcpy(code, kRun, sizeof(kRun));
        fake_image::Protect(reinterpret_cast<uintptr_t>(code), 0x1000, Access::ReadExecute);
    }
    ~TimerRun() { fake_image::Release(code, 0x1000); }
    TimerRun(const TimerRun&) = delete;
    TimerRun& operator=(const TimerRun&) = delete;

    void Executable(uint32_t rva, size_t size) {
        image.Commit(rva, size);
        fake_image::Protect(image.Base() + rva, size, Access::ReadWriteExecute);
    }

    void Put(uint32_t rva, const std::vector<uint8_t>& bytes) {
        Executable(rva, bytes.size());
        std::memcpy(image.base + rva, bytes.data(), bytes.size());
    }

    TimerRegs Call(uint32_t rva, TimerRegs regs) const {
        regs.target = image.Base() + rva;
        reinterpret_cast<RunTimerSite>(code)(&regs);
        return regs;
    }
};

// Executes the real PPSA21567 timer detours headlessly across start, active race, zero-time and Extra Time
// finishes, post-finish Race Bird landing, offline RecordScore branching, mid-run/post-finish toggles, retry,
// and level-exit cleanup.
void TestTimerFlow() {
    if (P().title == "PPSA21564") return;
    FakeImage image(P());
    TimerRun run(image);

    for (const cheats::HookId id : {cheats::HookId::TimeAttackStart, cheats::HookId::TimeAttackTick,
                                    cheats::HookId::TimeAttackFinishTick, cheats::HookId::TimeAttackBirdTick,
                                    cheats::HookId::TimeAttackRecordScore, cheats::HookId::GuardLevelLoad}) {
        run.Executable(image.SiteOf(id).rva & ~0xfffu, 0x2000);
    }
    // Stand-in returns/targets placed strictly outside verified signature windows before verification.
    run.Put(0x022662c3u, {0xc3});  // after TimeAttackStart window
    run.Put(0x02266e8du, {0xc3});  // after TimeAttackTick window
    run.Put(0x022611d0u, {0xc3});  // call target of TimeAttackFinishTick
    run.Put(0x02266cc4u, {0xc3});  // after TimeAttackFinishTick window
    run.Put(0x02257b89u, {0xc3});  // after TimeAttackBirdTick window
    // SetActivityEnd stand-in at 0x02260090: inc dword ptr [rdi+0x7a0]; ret.
    run.Put(0x02260090u, {0xff, 0x87, 0xa0, 0x07, 0x00, 0x00, 0xc3});
    // Native offline tainted completion epilogue at 0x022624e5: [rbx+0x764]=1, [rbx+0x794]=1, eax=1, ret.
    run.Put(0x022624e5u, {0xc6, 0x83, 0x64, 0x07, 0x00, 0x00, 0x01, 0xc6, 0x83, 0x94, 0x07, 0x00, 0x00, 0x01,
                          0xb8, 0x01, 0x00, 0x00, 0x00, 0xc3});
    // Native online submit branch at 0x022623fd: eax=2, ret.
    run.Put(0x022623fdu, {0xb8, 0x02, 0x00, 0x00, 0x00, 0xc3});
    // GuardLevelLoad call target and return.
    run.Put(fake_image::BranchTarget(image.SiteOf(cheats::HookId::GuardLevelLoad)), {0xc3});
    run.Put(image.SiteOf(cheats::HookId::GuardLevelLoad).rva + image.SiteOf(cheats::HookId::GuardLevelLoad).length, {0xc3});

    runtime::UseLauncherValueForTesting(Cheat::InfiniteTime, 0);
    runtime::UseLauncherValueForTesting(Cheat::TimerMultiplier, 1);
    runtime::UseLauncherValueForTesting(Cheat::UnlockAllLevels, 0);
    runtime::UseImageForTesting(image.Base());
    Check(PumpUntil([] { return runtime::Usable(Cheat::InfiniteTime) && runtime::Usable(Cheat::TimerMultiplier); }),
          "timer flow image verifies all five Timer sites");
    // Stand-in for UnlockGame::LevelHasRecord so GuardLevelLoad can execute cleanly when UnlockAllLevels is On.
    run.Put(P().unlock.level_record, {0x31, 0xc0, 0xc3});

    struct alignas(16) FakeTimeAttackManager {
        uint8_t pad[0x7b0]{};
        float& Elapsed() { return *reinterpret_cast<float*>(pad + cheats::kTimeAttackElapsedOffset); }
        uint8_t& Finished() { return pad[cheats::kTimeAttackFinishedFlagOffset]; }
        uint8_t& NativeTaint() { return pad[cheats::kTimeAttackNativeTaintOffset]; }
        uint8_t& ResultOk() { return pad[cheats::kTimeAttackResultOkOffset]; }
        uint8_t& Recorded() { return pad[0x794]; }
        uint32_t& ActivityEndCalls() { return *reinterpret_cast<uint32_t*>(pad + 0x7a0); }
    };
    struct alignas(16) FakeBirdFsm {
        uint8_t pad[0xa0]{};
        uint32_t& State() { return *reinterpret_cast<uint32_t*>(pad + cheats::kTimeAttackBirdStateOffset); }
        float& Elapsed() { return *reinterpret_cast<float*>(pad + cheats::kTimeAttackBirdElapsedOffset); }
    };
    alignas(16) uint8_t bird_frame[0x100]{};
    const uintptr_t bird_rbp = reinterpret_cast<uintptr_t>(bird_frame) + 0x80;

    auto run_start = [&](FakeTimeAttackManager& mgr) {
        TimerRegs r{};
        r.rbx = reinterpret_cast<uintptr_t>(&mgr);
        run.Call(0x022662b2u, r);
    };
    auto run_tick = [&](FakeTimeAttackManager& mgr, float dt) {
        TimerRegs r{};
        r.rbx = reinterpret_cast<uintptr_t>(&mgr);
        r.xmm0 = dt;
        run.Call(0x02266e7du, r);
    };
    auto run_finish = [&](FakeTimeAttackManager& mgr, float dt) {
        TimerRegs r{};
        r.rbx = reinterpret_cast<uintptr_t>(&mgr);
        r.xmm0 = dt;
        run.Call(0x02266cacu, r);
    };
    auto run_bird = [&](FakeBirdFsm& bird, float dt) {
        TimerRegs r{};
        r.r14 = reinterpret_cast<uintptr_t>(&bird);
        r.rbp = bird_rbp;
        r.xmm0 = dt;
        run.Call(0x02257b72u, r);
    };
    auto run_record = [&](FakeTimeAttackManager& mgr) -> uint32_t {
        TimerRegs r{};
        r.rdi = reinterpret_cast<uintptr_t>(&mgr);
        return static_cast<uint32_t>(run.Call(0x022623ddu, r).rax);
    };

    // 1. Infinite Time: start -> zero-time finish -> post-finish bird landing & animation timers preserved ->
    //    native offline tainted RecordScore preserves [mgr+0x793]=1 and calls SetActivityEnd without upload.
    runtime::Change(Cheat::InfiniteTime, 0);
    Pump(2);
    Check(Hooked(image, cheats::HookFeature::Timer) == 1, "Infinite Time installs all five Timer detours");
    FakeTimeAttackManager mgr{};
    FakeBirdFsm bird{};
    mgr.Finished() = 1;
    mgr.Elapsed() = 42.0f;
    run_start(mgr);
    Check(mgr.Finished() == 0 && Near(mgr.Elapsed(), 0.0f), "TimeAttackStart replays reset cleanly");

    bird.State() = cheats::kTimeAttackBirdStateWaiting;
    bird.Elapsed() = 0.0f;
    run_bird(bird, 0.25f);
    Check(Near(bird.Elapsed(), 0.25f), "Bird state 0 (waiting) timer runs natively under Infinite Time");

    for (int i = 0; i < 10; ++i) run_tick(mgr, 0.5f);
    Check(Near(mgr.Elapsed(), 0.0f), "Infinite Time keeps active race clock at 0.0s");

    bird.State() = cheats::kTimeAttackBirdStateRacing;
    bird.Elapsed() = 0.0f;
    for (int i = 0; i < 10; ++i) run_bird(bird, 0.5f);
    Check(Near(bird.Elapsed(), 0.0f), "Infinite Time freezes Bird state 1 (active racing)");

    run_finish(mgr, 0.25f);
    Check(Near(mgr.Elapsed(), 0.25f), "Infinite Time finish crossing records positive native frame delta (never 0.0s)");

    // Post-finish: Infinite Time is STILL ON, yet Bird landing (state 2), finished (state 3), and even a
    // stale state-1 tick after finish run at full native 1.0x dt.
    bird.State() = cheats::kTimeAttackBirdStateLanding;
    bird.Elapsed() = 0.0f;
    run_bird(bird, 0.1f);
    run_bird(bird, 0.1f);
    run_bird(bird, 0.1f);
    Check(Near(bird.Elapsed(), 0.3f), "Bird state 2 (post-race landing) runs natively while Infinite Time stays On");
    bird.State() = cheats::kTimeAttackBirdStateFinished;
    bird.Elapsed() = 0.0f;
    run_bird(bird, 0.2f);
    Check(Near(bird.Elapsed(), 0.2f), "Bird state 3 (finished) runs natively while Infinite Time stays On");
    bird.State() = cheats::kTimeAttackBirdStateRacing;
    bird.Elapsed() = 0.0f;
    run_bird(bird, 0.2f);
    Check(Near(bird.Elapsed(), 0.2f), "Bird timer is restored immediately after finish line crossing");

    const uint32_t branch_inf = run_record(mgr);
    Check(branch_inf == 1 && mgr.ActivityEndCalls() == 1 && mgr.ResultOk() == 1 && mgr.NativeTaint() == 0 &&
              mgr.Finished() == 1 && mgr.Recorded() == 1,
          "assisted zero-time run takes native offline taint path, keeps [mgr+0x793]=1, calls SetActivityEnd, no upload");

    // Post-finish tick when [mgr+0x764]=1 is never altered by Infinite Time.
    mgr.Elapsed() = 5.0f;
    run_tick(mgr, 0.5f);
    Check(Near(mgr.Elapsed(), 5.5f), "post-finish clock tick with finished flag set is untouched");

    // 2. Extra Time 2x, 5x, 10x: active race & racing bird scale, post-finish landing runs natively, RecordScore blocked.
    runtime::Change(Cheat::InfiniteTime, 0);
    Pump(2);
    for (const int expected_mult : {2, 5, 10}) {
        runtime::Change(Cheat::TimerMultiplier, 1);
        Pump(2);
        Check(runtime::MenuValue(Cheat::TimerMultiplier) == expected_mult, "Extra Time cycles to expected multiplier");
        FakeTimeAttackManager emgr{};
        FakeBirdFsm ebird{};
        run_start(emgr);
        run_tick(emgr, 1.0f);
        Check(Near(emgr.Elapsed(), 1.0f / static_cast<float>(expected_mult)), "Extra Time scales active race clock");
        ebird.State() = cheats::kTimeAttackBirdStateRacing;
        run_bird(ebird, 1.0f);
        Check(Near(ebird.Elapsed(), 1.0f / static_cast<float>(expected_mult)), "Extra Time scales Bird state 1");
        run_finish(emgr, 1.0f);
        Check(Near(emgr.Elapsed(), 2.0f / static_cast<float>(expected_mult)), "Extra Time scales finish crossing");
        ebird.State() = cheats::kTimeAttackBirdStateLanding;
        ebird.Elapsed() = 0.0f;
        run_bird(ebird, 0.3f);
        Check(Near(ebird.Elapsed(), 0.3f), "Extra Time leaves post-finish Bird state 2 landing unscaled");
        Check(run_record(emgr) == 1 && emgr.ActivityEndCalls() == 1 && emgr.ResultOk() == 1,
              "Extra Time run blocks leaderboard via native offline path with [mgr+0x793]=1");
    }
    runtime::Change(Cheat::TimerMultiplier, 0);  // direction 0 wraps 10x back to 1x
    Pump(2);
    Check(runtime::MenuValue(Cheat::TimerMultiplier) == 1 && Hooked(image, cheats::HookFeature::Timer) == 0,
          "Extra Time back to 1x after completed run removes all Timer detours");

    // 3. Disabling Infinite Time BEFORE finish while elapsed is still 0.0s restores native timer sites
    //    immediately while keeping Start + RecordScore (and exit diagnostics) armed for LeaderboardGuard.
    runtime::Change(Cheat::InfiniteTime, 0);
    Pump(2);
    FakeTimeAttackManager mid_mgr{};
    run_start(mid_mgr);
    run_tick(mid_mgr, 0.5f);
    Check(Near(mid_mgr.Elapsed(), 0.0f), "assisted run holds 0.0s before mid-run disable");
    runtime::Change(Cheat::InfiniteTime, 0);
    Pump(2);
    Check(image.Hook(cheats::HookId::TimeAttackTick) == 0 && image.Hook(cheats::HookId::TimeAttackFinishTick) == 0 &&
              image.Hook(cheats::HookId::TimeAttackBirdTick) == 0 &&
              image.Hook(cheats::HookId::TimeAttackStart) == 1 &&
              image.Hook(cheats::HookId::TimeAttackRecordScore) == 1,
          "disabling Infinite Time mid-run at 0.0s restores native timer sites while keeping guard armed");
    run_tick(mid_mgr, 0.5f);
    Check(Near(mid_mgr.Elapsed(), 0.5f), "race clock runs natively after mid-run disable");
    run_finish(mid_mgr, 0.25f);
    Check(Near(mid_mgr.Elapsed(), 0.75f), "finish tick runs natively after mid-run disable");
    Check(run_record(mid_mgr) == 1 && mid_mgr.ActivityEndCalls() == 1 && mid_mgr.ResultOk() == 1,
          "mid-run disabled assisted run is still blocked from leaderboard with [mgr+0x793]=1");
    Pump(2);
    Check(Hooked(image, cheats::HookFeature::Timer) == 0,
          "Timer detours uninstall and restore original instructions once guarded RecordScore finishes");

    // 4. Disabling Infinite Time AFTER finish line (before RecordScore) still blocks RecordScore.
    runtime::Change(Cheat::InfiniteTime, 0);
    Pump(2);
    FakeTimeAttackManager post_mgr{};
    run_start(post_mgr);
    run_tick(post_mgr, 0.5f);
    run_finish(post_mgr, 0.25f);
    runtime::Change(Cheat::InfiniteTime, 0);
    Pump(2);
    Check(image.Hook(cheats::HookId::TimeAttackRecordScore) == 1 && image.Hook(cheats::HookId::TimeAttackTick) == 0,
          "disabling Infinite Time after finish restores tick site while keeping guard until RecordScore runs");
    Check(run_record(post_mgr) == 1 && post_mgr.ActivityEndCalls() == 1 && post_mgr.ResultOk() == 1,
          "post-finish disabled assisted run still blocks leaderboard cleanly");
    Pump(2);
    Check(Hooked(image, cheats::HookFeature::Timer) == 0,
          "post-finish guarded RecordScore cleanly removes Timer detours");

    // 5. Level restart (Retry) clears dirty state and allows a subsequent unassisted run to submit natively.
    runtime::Change(Cheat::InfiniteTime, 0);
    Pump(2);
    FakeTimeAttackManager retry_mgr{};
    run_start(retry_mgr);
    run_tick(retry_mgr, 0.5f);
    runtime::Change(Cheat::InfiniteTime, 0);
    Pump(2);
    Check(image.Hook(cheats::HookId::TimeAttackStart) == 1 && image.Hook(cheats::HookId::TimeAttackRecordScore) == 1,
          "aborted assisted run keeps guard armed until restart");
    run_start(retry_mgr);  // Retry!
    Pump(2);
    Check(Hooked(image, cheats::HookFeature::Timer) == 0, "Retry clears guard and restores original instructions");
    run_tick(retry_mgr, 1.0f);
    run_finish(retry_mgr, 0.5f);
    Check(run_record(retry_mgr) == 2 && retry_mgr.ActivityEndCalls() == 0 && retry_mgr.ResultOk() == 1,
          "clean retried run reaches native online submit path unhooked");

    // 6. Return to map (GuardLevelLoad) cleans dirty timer state and next race initializes cleanly.
    runtime::UseLauncherValueForTesting(Cheat::UnlockAllLevels, 1);
    runtime::Change(Cheat::InfiniteTime, 0);
    Pump(2);
    Check(Hooked(image, cheats::HookFeature::UnlockGuard) == 1 && Hooked(image, cheats::HookFeature::Timer) == 1,
          "UnlockGuard and Timer detours install together before map return check");
    FakeTimeAttackManager map_mgr{};
    run_start(map_mgr);
    run_tick(map_mgr, 0.5f);
    runtime::Change(Cheat::InfiniteTime, 0);
    Pump(2);
    Check(image.Hook(cheats::HookId::TimeAttackRecordScore) == 1, "assisted run stays guarded before map return");
    {
        TimerRegs lr{};
        run.Call(image.SiteOf(cheats::HookId::GuardLevelLoad).rva, lr);
    }
    Pump(2);
    Check(Hooked(image, cheats::HookFeature::Timer) == 0, "returning to map cleans timer guard state");
    runtime::UseLauncherValueForTesting(Cheat::UnlockAllLevels, 0);
    runtime::Change(Cheat::InfiniteTime, 0);
    Pump(2);
    FakeTimeAttackManager next_mgr{};
    FakeBirdFsm next_bird{};
    run_start(next_mgr);
    next_bird.State() = cheats::kTimeAttackBirdStateRacing;
    run_bird(next_bird, 0.5f);
    Check(Near(next_bird.Elapsed(), 0.0f), "next race after returning to map initializes and freezes racing bird");
    runtime::Change(Cheat::InfiniteTime, 0);
    Pump(2);
    run_record(next_mgr);
    Pump(2);
    Check(image.NoHook(), "all detours cleanly removed at end of timer flow test");
    // 7. Infinite Time + Extra Time 2x simultaneously: Infinite Time takes priority during race,
    //    positive finish time is recorded, and disabling both restores all 5 Timer detours cleanly.
    runtime::Change(Cheat::InfiniteTime, 0);
    runtime::Change(Cheat::TimerMultiplier, 1);  // 2x alongside InfiniteTime
    Pump(2);
    Check(runtime::MenuValue(Cheat::InfiniteTime) == 1 && runtime::MenuValue(Cheat::TimerMultiplier) == 2 &&
              Hooked(image, cheats::HookFeature::Timer) == 1,
          "Infinite Time + Extra Time 2x install all five Timer detours together");
    {
        FakeTimeAttackManager combo_mgr{};
        run_start(combo_mgr);
        run_tick(combo_mgr, 1.0f);
        Check(Near(combo_mgr.Elapsed(), 0.0f), "Infinite Time takes priority over Extra Time 2x during active race");
        run_finish(combo_mgr, 0.036f);
        Check(Near(combo_mgr.Elapsed(), 0.036f), "Infinite Time + Extra Time 2x records positive finish time");
        Check(run_record(combo_mgr) == 1 && combo_mgr.ActivityEndCalls() == 1 && combo_mgr.ResultOk() == 1,
              "Infinite Time + Extra Time 2x run blocks leaderboard via native offline path");
    }
    runtime::Change(Cheat::InfiniteTime, 0);
    runtime::Change(Cheat::TimerMultiplier, 0);  // 2x -> 5x
    runtime::Change(Cheat::TimerMultiplier, 0);  // 5x -> 10x
    runtime::Change(Cheat::TimerMultiplier, 0);  // 10x -> 1x (direction 0 wraps cleanly)
    Pump(2);
    Check(runtime::MenuValue(Cheat::InfiniteTime) == 0 && runtime::MenuValue(Cheat::TimerMultiplier) == 1 &&
              Hooked(image, cheats::HookFeature::Timer) == 0,
          "all five Timer detours restore original bytes cleanly when disabled");
    // No ResetAll here: its session overrides would turn off the launcher values the next scenario relies on.
    Check(image.NoHook(), "no detour is left after the combined Infinite Time and Extra Time run");
    runtime::UseImageForTesting(0);
    Pump(2);
}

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

    // No Clip's capture site goes in after its restore site: when it cannot, the restore site comes back out
    // in the same tick, so a target is never restored while the velocity stays clipped.
    const cheats::detour::Site& capture_site = image.SiteOf(cheats::HookId::NoClipVelocity);
    Overwrite(image.Base() + capture_site.rva, foreign, sizeof(foreign));
    runtime::Change(Cheat::NoClip, 0);
    runtime::GameThreadTick();
    Pump(1);
    Check(image.Hook(cheats::HookId::NoClipCollision) == 0 && std::memcmp(image.base + capture_site.rva, foreign, sizeof(foreign)) == 0,
          "No Clip's restore site comes out with its failing capture site, which is left alone");
    Check(!runtime::Usable(Cheat::NoClip) && CheatText(Cheat::NoClip) == "No Clip: detour installation failed.",
          "No Clip is withdrawn at once and F10 names the failure");
    Check(runtime::Usable(Cheat::JumpHeight) && runtime::Usable(Cheat::MovementSpeed) && runtime::Usable(Cheat::InfiniteGlide),
          "the parameter cheats stay available");
    Overwrite(image.Base() + capture_site.rva, capture_site.original.data(), capture_site.length);
}

void PublishAllRoots(FakeImage& image, const fake_game::TreeAddresses& tree) {
    const cheats::BuildGlobals& g = P().globals;
    image.SetGlobal(g.hero, tree.hero);
    image.SetGlobal(g.move, tree.move);
    image.SetGlobal(g.speed, tree.speed);
    image.SetGlobal(g.jump, tree.jump);
    image.SetGlobal(g.hover, tree.hover);
    image.SetGlobal(g.second_jump, tree.second_jump);
    image.SetGlobal(P().double_jump, tree.double_jump);
}

void ClearAllRoots(FakeImage& image) {
    const cheats::BuildGlobals& g = P().globals;
    for (const uint32_t rva : {g.hero, g.move, g.speed, g.jump, g.hover, g.second_jump, P().double_jump}) image.SetGlobal(rva, 0);
}

// Hero gains `count` empty groups before Debug, so walking Hero costs about what it does in the game.
void AddHeroFiller(RealMemory& heap, const fake_game::TreeAddresses& tree, uintptr_t at, int count) {
    uintptr_t previous = tree.jump;
    for (int i = 0; i < count; ++i) {
        const uintptr_t node = at + static_cast<uintptr_t>(i) * 0x80u;
        const uintptr_t next = i + 1 < count ? node + 0x80u : tree.debug;
        fake_game::MakeGroup(heap, {node, 0x10000000u + static_cast<uint32_t>(i), cheats::ParamKind::Group, tree.hero, next}, 0, 0);
        fake_game::Put<uint64_t>(heap, previous + cheats::kParamNext, node);
        previous = node;
    }
}

// A GameManager with its CoinCounter (balance, pending coins).
struct Manager {
    alignas(8) uint8_t bytes[0x200] = {};
    alignas(8) int32_t counter[2] = {46, 0};

    Manager() {
        const uintptr_t address = reinterpret_cast<uintptr_t>(counter);
        std::memcpy(bytes + 0x128, &address, sizeof(address));
    }
    Manager(const Manager&) = delete;
    Manager& operator=(const Manager&) = delete;
    uintptr_t Address() const { return reinterpret_cast<uintptr_t>(bytes); }
};

struct Snapshot {
    runtime::WorkCounters work;
    uint64_t virtual_queries = 0;
    uint64_t queries = 0;
};

// On Windows the probe counts VirtualQuery and QueryWorkingSetEx; on Linux the runtime's own counter
// counts its /proc/self/maps reads.
Snapshot Take() {
    const runtime::WorkCounters work = runtime::Counters();
    const uint64_t virtual_queries = g_virtual_queries.load(std::memory_order_relaxed);
#if defined(_WIN32)
    return {work, virtual_queries, virtual_queries + g_page_queries.load(std::memory_order_relaxed)};
#else
    return {work, virtual_queries, work.memory_queries};
#endif
}

// No tick ran, nothing was queried, read, written or restored since `before`.
bool Untouched(const Snapshot& before) {
    const Snapshot now = Take();
    return now.queries == before.queries && now.work.ticks == before.work.ticks &&
           now.work.discoveries == before.work.discoveries && now.work.memory_queries == before.work.memory_queries &&
           now.work.guest_reads == before.work.guest_reads && now.work.guest_writes == before.work.guest_writes &&
           now.work.restores == before.work.restores;
}

// Frames with F10 open: the overlay reports the menu, then the game submits.
void MenuFrames(int frames) {
    for (int i = 0; i < frames; ++i) {
        runtime::MenuShown();
        Pump(1);
    }
}

void SetCheat(Cheat cheat, int value) {
    for (int guard = 0; guard < 16 && runtime::MenuValue(cheat) != value; ++guard) runtime::Change(cheat, 0);
}

void SetOff(Cheat cheat) {
    SetCheat(cheat, cheats::OffValue(cheat));
}

uint32_t CurrentThread() {
#if defined(_WIN32)
    return GetCurrentThreadId();
#else
    return static_cast<uint32_t>(gettid());
#endif
}

// Every cheat Off from the launcher: the submits must cost one atomic load until F10 or a cheat needs work.
int RunIdle() {
    for (size_t i = 0; i < cheats::kCheatCount; ++i) fake_image::SetEnv(cheats::Info(static_cast<Cheat>(i)).environment, nullptr);
    SetBuild(P());

    FakeImage image(P(), kIntelImageSize);
    RealMemory heap(0x10000);
    const fake_game::TreeAddresses tree = fake_game::BuildGameTree(heap, heap.Base(), heap.Base() + 0x4000);
    AddHeroFiller(heap, tree, heap.Base() + 0x4000, 256);
    const uint32_t manager_rva = P().globals.game_manager;
    Manager title_manager;
    Manager level_manager;
    image.SetGlobal(manager_rva, title_manager.Address());
    // A level's update stores its manager into the global every frame, as the game's levels do.
    int frame = 0;
    const auto level_update = [&] {
        image.SetGlobal(manager_rva, (++frame & 1) != 0 ? level_manager.Address() : title_manager.Address());
    };

    runtime::Initialize();
    runtime::UseImageForTesting(image.Base());
    Check(runtime::PendingWork() != 0, "the first submit has the start-up check to do");
    Pump(3);
    Check(runtime::PendingWork() == 0, "with every cheat Off the runtime is idle after the start-up check");
    Check(Is(cheats::Availability::NotChecked), "with every cheat Off the tree is left unchecked");
    Check(runtime::Counters().discoveries == 0, "with every cheat Off the parameter tree is never walked");
    Check(runtime::HookFeatures() == 0 && image.NoHook(), "with every cheat Off no detour code is checked and no stub is placed");

    Snapshot idle = Take();
    for (int i = 0; i < 20000; ++i) {
        level_update();
        runtime::GameThreadTick();
    }
    Pump(5);
    Check(Untouched(idle) && runtime::PendingWork() == 0,
          "20000 idle submits at the title screen do no tick, query, read or write while the manager moves");

    // F10 at the title screen: only the coin counter and non-tree hooks exist, and the open menu keeps looking at a bounded rate.
    MenuFrames(1);
    Check(runtime::SupportedMask() == (cheats::Bit(Cheat::CoinMultiplier) | ExpectedNonTreeMask()) &&
              Is(cheats::Availability::Partial),
          "F10 at the title screen offers Coin Multiplier and verified non-tree cheats");
    Check(runtime::HookFeatures() == kAllFeatures && image.NoHook(), "the first look verifies the detour code without installing any");
    Check(Take().queries > idle.queries, "the probe sees the runtime's memory queries");
    const uint64_t title_walks = runtime::Counters().discoveries;
    for (int i = 0; i < 90; ++i) {
        level_update();
        MenuFrames(1);
    }
    const uint64_t rechecks = runtime::Counters().discoveries - title_walks;
    Check(rechecks >= 1 && rechecks <= 5, "an open menu looks for missing blocks at most twice a second");
    Pump(3);
    Check(runtime::PendingWork() == 0, "closing F10 with every cheat Off returns to idle");

    // A level loads, unloads and loads again with every cheat Off.
    idle = Take();
    for (int i = 0; i < 20000; ++i) {
        if (i == 5000 || i == 16000) PublishAllRoots(image, tree);
        if (i == 12000) ClearAllRoots(image);
        level_update();
        runtime::GameThreadTick();
        if (i % 2000 == 0) std::this_thread::sleep_for(std::chrono::milliseconds(11));
    }
    Check(Untouched(idle) && runtime::PendingWork() == 0, "level changes with every cheat Off do no tick, query, read or write");

    // F10 after the long idle: one walk finds all verified cheats, and an open menu over a complete tree does not walk again.
    MenuFrames(1);
    Check(runtime::SupportedMask() == ExpectedAllMask() && Is(cheats::Availability::Ready),
          "F10 opened after a long idle offers all verified cheats");
    const Snapshot open = Take();
    for (int i = 0; i < 90; ++i) {
        level_update();
        MenuFrames(1);
    }
    Check(runtime::Counters().discoveries == open.work.discoveries, "an open menu revalidates a complete tree without walking it");
    Check(Take().queries - open.queries < 90, "an open menu costs less than one memory query per frame");
    Pump(3);
    Check(runtime::PendingWork() == 0, "closing F10 returns to idle");
    idle = Take();
    for (int i = 0; i < 5000; ++i) {
        level_update();
        runtime::GameThreadTick();
    }
    Pump(5);
    Check(Untouched(idle), "after F10 closes the submits are idle again");

    // Invincibility chosen in F10: written on the next tick, then kept without walking or rewriting.
    MenuFrames(1);
    runtime::Change(Cheat::InfiniteHealth, 0);
    Check(runtime::PendingWork() != 0, "a change in F10 wakes the runtime");
    MenuFrames(1);
    Check(BoolOf(tree.invincible) == 1, "Invincibility chosen in F10 is written on the next tick");
    Pump(3);
    const Snapshot active = Take();
    for (int i = 0; i < 60; ++i) {
        level_update();
        Pump(1);
    }
    const Snapshot held = Take();
    Check(held.work.discoveries == active.work.discoveries, "GameManager updates never walk the tree while a cheat is on");
    Check(held.queries - active.queries <= 120, "an active cheat costs at most two memory queries per tick");
    Check(held.virtual_queries == active.virtual_queries,
          "an active cheat on resident pages never asks VirtualQuery, which sizes the whole guest heap region");
    Check(held.work.guest_writes == active.work.guest_writes, "a value the game still holds is not written again");
    Check(runtime::PendingWork() != 0, "an active cheat keeps its upkeep");
    Write<uint8_t>(tree.invincible + cheats::kParamBoolValue, 0);
    Pump(5);
    Check(BoolOf(tree.invincible) == 1, "a value the game resets is written again");

#if defined(_WIN32)
    // The emulator's write watch makes guest pages read-only, and other pages can be inaccessible.
    {
        void* page = reinterpret_cast<void*>(tree.invincible & ~uintptr_t{0xfff});
        DWORD previous = 0;
        Write<uint8_t>(tree.invincible + cheats::kParamBoolValue, 0);
        VirtualProtect(page, 0x1000, PAGE_READONLY, &previous);
        Pump(5);
        Check(BoolOf(tree.invincible) == 0, "a read-only page is not written");
        VirtualProtect(page, 0x1000, PAGE_NOACCESS, &previous);
        Pump(5);
        VirtualProtect(page, 0x1000, PAGE_READWRITE, &previous);
        Check(PumpUntil([&] { return BoolOf(tree.invincible) == 1; }), "the value is written again once its page is writable");
    }
#endif

    // The coin multiplier follows the manager the game re-points, without walking the tree.
    for (int step = 0; step < 8 && runtime::MenuValue(Cheat::CoinMultiplier) != 10; ++step) runtime::Change(Cheat::CoinMultiplier, 1);
    image.SetGlobal(manager_rva, level_manager.Address());
    Pump(3);
    const uint64_t coin_walks = runtime::Counters().discoveries;
    level_manager.counter[1] = 1;
    Pump(3);
    Check(level_manager.counter[1] == 10, "a pickup through the current manager is multiplied");
    image.SetGlobal(manager_rva, title_manager.Address());
    Pump(3);
    title_manager.counter[1] = 2;
    Pump(3);
    Check(title_manager.counter[1] == 20, "the coin counter follows the manager the game re-points");
    Check(runtime::Counters().discoveries == coin_walks, "following the manager walks no tree");
    SetOff(Cheat::CoinMultiplier);

    // The last cheat Off: its value is restored on the next tick, then the runtime is idle.
    const uint64_t restores = runtime::Counters().restores;
    SetOff(Cheat::InfiniteHealth);
    Check(runtime::PendingWork() != 0, "turning the last cheat Off leaves its restore pending");
    Pump(2);
    Check(BoolOf(tree.invincible) == 0 && runtime::Counters().restores > restores, "turning the last cheat Off restores the original value");
    Pump(2);
    Check(runtime::PendingWork() == 0, "after the restore the runtime is idle");
    idle = Take();
    for (int i = 0; i < 5000; ++i) {
        level_update();
        runtime::GameThreadTick();
    }
    Pump(5);
    Check(Untouched(idle), "after the restore the submits are idle");

    // A detour cheat: its site is in while it is on, out once it is Off, and then the runtime is idle.
    MenuFrames(1);
    SetCheat(Cheat::NoClip, 1);
    MenuFrames(1);
    Check(image.Hook(cheats::HookId::NoClipCollision) == 1, "No Clip chosen in F10 installs its detour on the next tick");
    SetOff(Cheat::NoClip);
    Check(runtime::PendingWork() != 0, "a detour still in keeps the runtime awake");
    Pump(2);
    Check(image.NoHook(), "No Clip Off removes its detour");
    Pump(2);
    Check(runtime::PendingWork() == 0, "once the detour is out the runtime is idle");
    idle = Take();
    for (int i = 0; i < 5000; ++i) runtime::GameThreadTick();
    Pump(5);
    Check(Untouched(idle) && image.NoHook(), "after a detour cheat the submits are idle again");

    // Several cheats, then Reset all.
    MenuFrames(1);
    SetCheat(Cheat::JumpHeight, 20);
    SetCheat(Cheat::MovementSpeed, 20);
    SetCheat(Cheat::InfiniteGlide, 1);
    SetCheat(Cheat::InfiniteAirJumps, 1);
    SetCheat(Cheat::CoinMagnet, 1);
    MenuFrames(2);
    Check(Near(FloatOf(tree.jump_min), 3.0f) && Near(FloatOf(tree.speed_base), 16.0f) && Near(FloatOf(tree.duration), 3600.0f) &&
              BoolOf(tree.second_jump_once) == 0 && image.Hook(cheats::HookId::AirJumpGate) == 1 &&
              image.Hook(cheats::HookId::CoinMagnet) == 1,
          "five cheats chosen in F10 apply together");
    runtime::ResetAll();
    MenuFrames(1);
    Check(Near(FloatOf(tree.jump_min), 1.5f) && Near(FloatOf(tree.jump_max_speed_y), 14.0f) && Near(FloatOf(tree.speed_base), 8.0f) &&
              Near(FloatOf(tree.speed_max), 10.0f) && Near(FloatOf(tree.duration), 1.5f) && BoolOf(tree.continuous) == 0 &&
              BoolOf(tree.second_jump_once) == 1 && Near(FloatOf(tree.double_jump_velocity), fake_game::kDoubleJumpVelocity) &&
              image.NoHook(),
          "Reset all restores every value and removes every detour");
    Pump(3);
    Check(runtime::PendingWork() == 0, "after Reset all the runtime is idle");

    // Another level's block is replaced in place, then freed, while a cheat is on.
    {
        auto level = std::make_unique<RealMemory>(0x4000);
        const fake_game::TreeAddresses other = fake_game::BuildGameTree(*level, level->Base(), level->End());
        PublishAllRoots(image, other);
        MenuFrames(1);
        SetCheat(Cheat::InfiniteHealth, 1);
        MenuFrames(1);
        Check(BoolOf(other.invincible) == 1, "the cheat follows the new level's block");
        Write<uint32_t>(other.invincible + cheats::kParamHash, 0x13572468u);
        Write<uint8_t>(other.invincible + cheats::kParamBoolValue, 0);
        Pump(6);
        Check(BoolOf(other.invincible) == 0 && !runtime::Usable(Cheat::InfiniteHealth),
              "a node replaced in place is dropped, not written");
        level.reset();
        Pump(30);
        Check(!runtime::Usable(Cheat::InfiniteHealth), "a block whose memory was released stays unavailable");
        ClearAllRoots(image);
        Pump(3);
        PublishAllRoots(image, tree);
        Check(PumpUntil([&] { return BoolOf(tree.invincible) == 1; }), "the chosen cheat applies again when a block comes back");
        SetOff(Cheat::InfiniteHealth);
        Pump(3);
        Check(BoolOf(tree.invincible) == 0 && runtime::PendingWork() == 0, "turning it Off restores it and idles");
    }

    // Another submitting thread and the menu thread race the game thread; no change is lost.
    {
        MenuFrames(1);
        std::atomic<bool> stop{false};
        std::atomic<bool> menu_done{false};
        std::thread other_submits([&] {
            while (!stop.load()) runtime::GameThreadTick();
        });
        std::thread menu([&] {
            for (int i = 0; i < 40; ++i) {
                runtime::MenuShown();
                runtime::Change(Cheat::InfiniteHealth, 0);
                runtime::Change(Cheat::NoClip, 0);
                (void) runtime::SupportedMask();
                (void) StatusText();
                (void) CheatText(Cheat::NoClip);
                runtime::Initialize();
                std::this_thread::sleep_for(std::chrono::milliseconds(3));
            }
            menu_done.store(true);
        });
        while (!menu_done.load()) Pump(1);
        menu.join();
        Pump(4);
        stop.store(true);
        other_submits.join();
        Check(runtime::GameThread() == CurrentThread(), "a second submitting thread never takes over a live game thread");
        Check(runtime::MenuValue(Cheat::InfiniteHealth) == 0 && BoolOf(tree.invincible) == 0 &&
                  runtime::MenuValue(Cheat::NoClip) == 0 && image.NoHook(),
              "after an even number of racing toggles the cheats are Off and restored");
        Check(runtime::PendingWork() == 0, "and the runtime is idle");
    }

    // Unlock All is startup-only: runtime::Change cannot enable it during gameplay, and Off returns to idle fast path.
    {
        MenuFrames(1);
        runtime::Change(Cheat::UnlockAllLevels, 0);
        MenuFrames(1);
        Check(runtime::MenuValue(Cheat::UnlockAllLevels) == 0 && image.NoHook(),
              "idle test: runtime::Change cannot enable Unlock All during gameplay");
        runtime::UseLauncherValueForTesting(Cheat::UnlockAllLevels, 1);
        MenuFrames(1);
        Check(Hooked(image, cheats::HookFeature::UnlockGuard) == 1 && Hooked(image, cheats::HookFeature::UnlockQueries) == 1,
              "idle test: startup Unlock All installs guard and query detours");
        runtime::Change(Cheat::UnlockAllLevels, 0);
        runtime::ResetAll();
        Pump(2);
        Check(runtime::MenuValue(Cheat::UnlockAllLevels) == 1 &&
                  Hooked(image, cheats::HookFeature::UnlockGuard) == 1 &&
                  Hooked(image, cheats::HookFeature::UnlockQueries) == 1,
              "idle test: runtime::Change and ResetAll cannot disable Unlock All during gameplay");
        runtime::UseLauncherValueForTesting(Cheat::UnlockAllLevels, 0);
        Pump(2);
        Check(image.NoHook() && runtime::PendingWork() == 0,
              "idle test: restart with Unlock All Off removes all detours and returns to idle fast path");
        idle = Take();
        for (int i = 0; i < 5000; ++i) runtime::GameThreadTick();
        Check(Untouched(idle), "idle test: Unlock All Off has zero per-tick cost");
    }

    // Shutdown with a change still pending: the next tick restores everything and writes nothing new.
    {
        MenuFrames(1);
        SetCheat(Cheat::InfiniteHealth, 1);
        SetCheat(Cheat::NoClip, 1);
        MenuFrames(1);
        Check(BoolOf(tree.invincible) == 1 && image.Hook(cheats::HookId::NoClipCollision) == 1,
              "Invincibility and No Clip are on before the shutdown");
        SetCheat(Cheat::InfiniteGlide, 1);
        runtime::Shutdown();
        Pump(1);
        Check(runtime::Stopped() && BoolOf(tree.invincible) == 0 && Near(FloatOf(tree.duration), 1.5f) && BoolOf(tree.continuous) == 0 &&
                  image.NoHook(),
              "a shutdown with a change pending restores, removes every detour and applies nothing new");
        Pump(2);
        Check(runtime::PendingWork() == 0, "a stopped runtime has no work");
        idle = Take();
        for (int i = 0; i < 5000; ++i) runtime::GameThreadTick();
        Check(Untouched(idle), "a stopped runtime does nothing on later submits");
    }

    runtime::UseImageForTesting(0);
    if (g_failures != 0) {
        std::printf("%d idle runtime test(s) failed\n", g_failures);
        return 1;
    }
    std::printf("Idle runtime tests passed\n");
    return 0;
}

struct Regs {
    uint64_t rax, rbx, rcx, rdx, rsi, rdi, rbp, r8, r9, r10, r12, r13, r14, r15, target, rflags;
};
static_assert(offsetof(Regs, target) == 0x70 && offsetof(Regs, rflags) == 0x78);
using RunSite = void(__attribute__((sysv_abi))*)(Regs* regs);

struct UnlockRun {
    FakeImage& image;
    uint8_t* code = nullptr;

    explicit UnlockRun(FakeImage& owner) : image(owner) {
        static const uint8_t kRun[] = {
            0x55, 0x53, 0x41, 0x54, 0x41, 0x55, 0x41, 0x56, 0x41, 0x57, 0x57,
            0x4c, 0x8b, 0x5f, 0x70, 0x48, 0x8b, 0x07, 0x48, 0x8b, 0x5f, 0x08, 0x48, 0x8b, 0x4f, 0x10, 0x48, 0x8b, 0x57, 0x18,
            0x48, 0x8b, 0x77, 0x20, 0x48, 0x8b, 0x6f, 0x30, 0x4c, 0x8b, 0x47, 0x38, 0x4c, 0x8b, 0x4f, 0x40, 0x4c, 0x8b, 0x57, 0x48,
            0x4c, 0x8b, 0x67, 0x50, 0x4c, 0x8b, 0x6f, 0x58, 0x4c, 0x8b, 0x77, 0x60, 0x4c, 0x8b, 0x7f, 0x68, 0x48, 0x8b, 0x7f, 0x28,
            0x41, 0xff, 0xd3,
            0x48, 0x87, 0x3c, 0x24, 0x9c, 0x48, 0x89, 0x07, 0x58, 0x48, 0x89, 0x47, 0x78,
            0x48, 0x89, 0x5f, 0x08, 0x48, 0x89, 0x4f, 0x10, 0x48, 0x89, 0x57, 0x18, 0x48, 0x89, 0x77, 0x20, 0x48, 0x89, 0x6f, 0x30,
            0x4c, 0x89, 0x47, 0x38, 0x4c, 0x89, 0x4f, 0x40, 0x4c, 0x89, 0x57, 0x48, 0x4c, 0x89, 0x67, 0x50, 0x4c, 0x89, 0x6f, 0x58,
            0x4c, 0x89, 0x77, 0x60, 0x4c, 0x89, 0x7f, 0x68, 0x58, 0x48, 0x89, 0x47, 0x28,
            0x41, 0x5f, 0x41, 0x5e, 0x41, 0x5d, 0x41, 0x5c, 0x5b, 0x5d, 0xc3};
        code = fake_image::Reserve(0, 0x1000);
        fake_image::Protect(reinterpret_cast<uintptr_t>(code), 0x1000, Access::ReadWrite);
        std::memcpy(code, kRun, sizeof(kRun));
        fake_image::Protect(reinterpret_cast<uintptr_t>(code), 0x1000, Access::ReadExecute);
    }
    ~UnlockRun() { fake_image::Release(code, 0x1000); }
    UnlockRun(const UnlockRun&) = delete;
    UnlockRun& operator=(const UnlockRun&) = delete;

    void Executable(uint32_t rva, size_t size) {
        image.Commit(rva, size);
        fake_image::Protect(image.Base() + rva, size, Access::ReadWriteExecute);
    }

    void Put(uint32_t rva, const std::vector<uint8_t>& bytes) {
        Executable(rva, bytes.size());
        std::memcpy(image.base + rva, bytes.data(), bytes.size());
    }

    Regs Run(cheats::HookId id, Regs regs, uint32_t before = 0) const {
        regs.target = image.Base() + image.SiteOf(id).rva - before;
        reinterpret_cast<RunSite>(code)(&regs);
        return regs;
    }
};

enum Level : size_t { kHome, kLocked, kSecret, kMissing, kXmas, kLevelCount };
constexpr uint32_t kXmasWorld = 10;
enum NodeOf : uint32_t { kProgress = 0x08, kUnlockNode = 0x10, kEntered = 0x18 };
constexpr uint32_t kIdTables = 13;
constexpr uint32_t kIdsPerTable = 16;
constexpr uint32_t kTableOffset = 0x1000;

class UnlockSave {
public:
    explicit UnlockSave(const cheats::UnlockLayout& layout) : memory_(0x8000), layout_(layout) {
        user_ = memory_.Base();
        block_ = memory_.Base() + 0x3400;
        keys_ = memory_.Base() + 0x5000;
        next_ = memory_.Base() + 0x5200;
        Write<uintptr_t>(user_ + layout.user_save, block_);
        for (size_t level = 0; level < kLevelCount; ++level) {
            const uintptr_t key = Key(static_cast<Level>(level));
            Write<uint8_t>(key, level != kMissing ? 1 : 0);
            Write<uint8_t>(key + 1, level == kHome ? 1 : 0);
            for (const NodeOf node : {kProgress, kUnlockNode, kEntered}) Write<uintptr_t>(key + node, NewNode());
        }
        Set(Node(kHome, kUnlockNode), 1);
        for (uint32_t table = 0; table < kIdTables; ++table) {
            for (uint32_t id = 1; id < 8; ++id) {
                if (table != 0 || id != 3) Write<uintptr_t>(Table(table) + id * 8, NewNode());
            }
        }
        for (uint32_t table = 0; table < 2; ++table) Write<uintptr_t>(Table(table) + kXmasWorld * 8, NewNode());
        Set(IdNode(cheats::HookId::GuardWorldUnlock, 1), 1);
        for (const uint32_t offset : layout.final_flags) Write<uintptr_t>(block_ + offset, NewNode());
    }
    UnlockSave(const UnlockSave&) = delete;
    UnlockSave& operator=(const UnlockSave&) = delete;

    uintptr_t User() const { return user_; }
    uintptr_t Key(Level level) const { return keys_ + level * 0x40; }
    uintptr_t Node(Level level, NodeOf node) const { return Read<uintptr_t>(Key(level) + node); }
    uintptr_t Table(uint32_t table) const { return block_ + kTableOffset + table * kIdsPerTable * 8; }
    uintptr_t IdNode(cheats::HookId id, uint32_t value) const { return Read<uintptr_t>(Table(TableOf(id)) + value * 8); }
    uintptr_t FinalNode(size_t i) const { return Read<uintptr_t>(block_ + layout_.final_flags[i]); }
    uint8_t Value(Level level, NodeOf node) const { return ValueOf(Node(level, node)); }

    static uint32_t TableOf(cheats::HookId id) {
        return static_cast<uint32_t>(id) - static_cast<uint32_t>(cheats::HookId::GuardWorldUnlock);
    }
    static uint8_t ValueOf(uintptr_t node) { return Read<uint8_t>(node + cheats::kSaveNodeValue); }
    static void Set(uintptr_t node, uint8_t value) { Write<uint8_t>(node + cheats::kSaveNodeValue, value); }

    std::string Bytes() const {
        std::string bytes;
        for (const uintptr_t node : nodes_) bytes.push_back(static_cast<char>(ValueOf(node)));
        return bytes;
    }
    bool Load(const std::string& bytes) {
        if (bytes.size() != nodes_.size()) return false;
        for (size_t i = 0; i < nodes_.size(); ++i) Set(nodes_[i], static_cast<uint8_t>(bytes[i]));
        return true;
    }
    void Clear() {
        for (const uintptr_t node : nodes_) Set(node, 0);
    }

private:
    uintptr_t NewNode() {
        const uintptr_t node = next_;
        next_ += 0x30;
        nodes_.push_back(node);
        return node;
    }

    RealMemory memory_;
    const cheats::UnlockLayout& layout_;
    uintptr_t user_ = 0;
    uintptr_t block_ = 0;
    uintptr_t keys_ = 0;
    uintptr_t next_ = 0;
    std::vector<uintptr_t> nodes_;
};

size_t Differences(const std::string& a, const std::string& b) {
    size_t count = a.size() > b.size() ? a.size() - b.size() : b.size() - a.size();
    for (size_t i = 0; i < a.size() && i < b.size(); ++i) count += a[i] != b[i] ? 1 : 0;
    return count;
}

class TempSaveDir {
public:
    TempSaveDir() {
        namespace fs = std::filesystem;
        std::error_code error;
        const fs::path temp = fs::temp_directory_path(error);
        if (error || temp.empty()) return;
        const fs::path root = fs::canonical(temp, error);
        if (error || root.empty() || root == root.root_path()) return;
        const auto stamp = std::chrono::steady_clock::now().time_since_epoch().count();
        const fs::path name = "astro_unlock_saves_" + std::to_string(stamp);
        if (!fs::create_directory(root / name, error) || error) return;
        const fs::path made = fs::canonical(root / name, error);
        if (!error && made.parent_path() == root && made.filename() == name) dir_ = made;
    }
    ~TempSaveDir() {
        std::error_code error;
        for (const std::string& name : written_) {
            const std::filesystem::path file = Path(name);
            if (!file.empty() && std::filesystem::canonical(file, error).parent_path() == dir_) std::filesystem::remove(file, error);
        }
        if (!dir_.empty()) std::filesystem::remove(dir_, error);
    }
    TempSaveDir(const TempSaveDir&) = delete;
    TempSaveDir& operator=(const TempSaveDir&) = delete;

    bool Ready() const { return !dir_.empty(); }

    bool Write(const std::string& name, const std::string& bytes) {
        const std::filesystem::path file = Path(name);
        if (file.empty()) return false;
        if (std::find(written_.begin(), written_.end(), name) == written_.end()) written_.push_back(name);
        std::ofstream out(file, std::ios::binary | std::ios::trunc);
        out.write(bytes.data(), static_cast<std::streamsize>(bytes.size()));
        out.close();
        return !out.fail();
    }

    std::string Read(const std::string& name) const {
        const std::filesystem::path file = Path(name);
        if (file.empty()) return {};
        std::ifstream in(file, std::ios::binary);
        return std::string(std::istreambuf_iterator<char>(in), std::istreambuf_iterator<char>());
    }

private:
    std::filesystem::path Path(const std::string& name) const {
        const std::filesystem::path file(name);
        if (dir_.empty() || name.empty() || name == "." || name == ".." || file != file.filename()) return {};
        return dir_ / file;
    }

    std::filesystem::path dir_;
    std::vector<std::string> written_;
};

void Append(std::vector<uint8_t>& code, std::initializer_list<uint8_t> bytes) {
    code.insert(code.end(), bytes.begin(), bytes.end());
}

void AppendLittle(std::vector<uint8_t>& code, uint64_t value, size_t size) {
    for (size_t i = 0; i < size; ++i) code.push_back(static_cast<uint8_t>(value >> (8 * i)));
}

std::vector<uint8_t> WorldGetter(uintptr_t table, bool unlocked) {
    std::vector<uint8_t> code = {0x89, 0xf8, 0x83, 0xf8, 0x10, 0x73, static_cast<uint8_t>(unlocked ? 0x18 : 0x0f), 0x48, 0xb9};
    AppendLittle(code, table, 8);
    Append(code, {0x48, 0x8b, 0x04, 0xc1});
    if (unlocked) Append(code, {0x48, 0x85, 0xc0, 0x74, 0x05, 0x0f, 0xb6, 0x40, 0x26});
    Append(code, {0xc3, 0x31, 0xc0, 0xc3});
    return code;
}

void PutUnlockStandIns(UnlockRun& run, const UnlockSave& save) {
    using cheats::HookId;
    const cheats::UnlockLayout& unlock = P().unlock;
    for (size_t i = 0; i < cheats::kHookCount; ++i) {
        if (IsUnlockSite(i)) run.Executable(P().sites[i].site.rva & ~0xfffu, 0x2000);
    }
    run.Put(unlock.level_record, {0x0f, 0xb6, 0x07, 0xc3});
    run.Put(unlock.level_unlocked, {0x48, 0x8b, 0x47, 0x10, 0x0f, 0xb6, 0x40, 0x26, 0xc3});
    run.Put(fake_image::BranchTarget(run.image.SiteOf(HookId::UnlockPlanetSequence)), {0x0f, 0xb6, 0x47, 0x01, 0xc3});
    run.Put(fake_image::BranchTarget(run.image.SiteOf(HookId::UnlockGalaxySequence)), {0x31, 0xc0, 0xc3});
    run.Put(unlock.world_record, WorldGetter(save.Table(0), false));
    run.Put(unlock.world_unlocked, WorldGetter(save.Table(0), true));
    run.Put(fake_image::BranchTarget(run.image.SiteOf(HookId::GuardLevelEntered)),
            {0x48, 0x89, 0xd0, 0x80, 0x3a, 0x00, 0x75, 0x02, 0x31, 0xc0, 0xc3});
    run.Put(fake_image::BranchTarget(run.image.SiteOf(HookId::GuardLevelLoad)), {0xc3});
    for (size_t i = 0; i < cheats::kHookCount; ++i) {
        const auto id = static_cast<HookId>(i);
        const cheats::detour::Site& site = run.image.SiteOf(id);
        const uint32_t after = site.rva + site.length;
        std::vector<uint8_t> code;
        switch (cheats::UnlockSiteOf(id)) {
        case cheats::UnlockSite::LevelQuery:
        case cheats::UnlockSite::WorldQuery:
            if (!site.skip_returns) code = {0xc3};
            break;
        case cheats::UnlockSite::ClearedRequirement:
            if (cheats::Present(site)) {
                int32_t disp = 0;
                std::memcpy(&disp, site.original.data() + 2, 4);
                const uint32_t target = static_cast<uint32_t>(static_cast<int64_t>(site.rva) + site.length + disp);
                run.Put(target, {0xb8, 0x01, 0x00, 0x00, 0x00, 0xc3});
                code = {0x31, 0xc0, 0xc3};
            }
            break;
        case cheats::UnlockSite::LevelSetter: {
            const NodeOf node = cheats::GuardWriteOf(id) == cheats::GuardWrite::Unlock ? kUnlockNode
                                : id == HookId::GuardLevelEntered                   ? kEntered
                                                                                    : kProgress;
            code = {0x48, 0x85, 0xc0, 0x74, 0x0d, 0x48, 0x8b, 0x40, static_cast<uint8_t>(node),
                    0x48, 0x85, 0xc0, 0x74, 0x04, 0xc6, 0x40, 0x26, 0x01, 0xc3};
            break;
        }
        case cheats::UnlockSite::IdSetter:
            code = {0x41, 0x83, 0xfe, 0x10, 0x73, 0x11, 0x4a, 0x8b, 0x8c, 0xf0};
            AppendLittle(code, kTableOffset + UnlockSave::TableOf(id) * kIdsPerTable * 8, 4);
            Append(code, {0x48, 0x85, 0xc9, 0x74, 0x04, 0xc6, 0x41, 0x26, 0x01, 0xc3});
            break;
        case cheats::UnlockSite::FinalFlag:
            code = {0x4c, 0x8b, 0xb8};
            AppendLittle(code, unlock.final_flags[cheats::FinalFlagIndex(id)], 4);
            Append(code, {0x45, 0x38, 0x77, 0x26, 0x74, 0x04, 0x45, 0x88, 0x77, 0x26, 0xc3});
            break;
        case cheats::UnlockSite::ActivityEntry:
            code = {0x75, 0x05, 0x41, 0xc6, 0x45, 0x26, 0x01, 0xc3};
            break;
        case cheats::UnlockSite::LevelLoad:
            code = {0xc3};
            break;
        case cheats::UnlockSite::None:
            break;
        }
        if (!code.empty()) run.Put(after, code);
    }
}

uint8_t Ask(const UnlockRun& run, cheats::HookId id, uint64_t key_or_world) {
    Regs regs{};
    regs.rdi = key_or_world;
    return static_cast<uint8_t>(run.Run(id, regs).rax);
}

uint8_t TriggerBlocked(const UnlockRun& run, uintptr_t trigger, bool cleared) {
    Regs regs{};
    regs.rax = cleared ? 1 : 0;
    regs.r15 = trigger;
    return static_cast<uint8_t>(run.Run(cheats::HookId::UnlockXmasSelect, regs, 2).rax);
}

void SetLevel(const UnlockRun& run, cheats::HookId id, uintptr_t key, const uintptr_t* frame) {
    Regs regs{};
    regs.rdx = key;
    regs.rbp = reinterpret_cast<uintptr_t>(frame);
    run.Run(id, regs);
}

void SetById(const UnlockRun& run, const UnlockSave& save, cheats::HookId id, uint32_t value) {
    Regs regs{};
    regs.rax = save.User();
    regs.r14 = value;
    run.Run(id, regs);
}

void LoadLevel(const UnlockRun& run, uintptr_t key) {
    Regs regs{};
    regs.rsi = key;
    run.Run(cheats::HookId::GuardLevelLoad, regs);
}

void OpenActivity(const UnlockRun& run, const UnlockSave& save, Level level) {
    Regs regs{};
    regs.rbx = save.Key(level) + cheats::kActivityKeyBelowRbx;
    regs.r13 = save.Node(level, kEntered);
    run.Run(cheats::HookId::GuardActivityEntry, regs);
}

struct Frames {
    alignas(16) uintptr_t from_map[2];
    alignas(16) uintptr_t in_level[2];
};

Frames FramesOf(const FakeImage& image) {
    return {{0, image.Base() + P().unlock.map_entry_return}, {0, 0}};
}

void TestUnlockFailure() {
    for (const cheats::HookId broken : {cheats::HookId::UnlockGalaxySequence, cheats::HookId::GuardCredits}) {
        FakeImage image(P());
        runtime::UseLauncherValueForTesting(Cheat::UnlockAllLevels, 1);
        runtime::UseImageForTesting(image.Base());
        Check(PumpUntil([] { return runtime::Usable(Cheat::UnlockAllLevels); }), "Unlock All is usable on clean image");
        Pump(2);
        Check(Hooked(image, cheats::HookFeature::UnlockGuard) == 1 && Hooked(image, cheats::HookFeature::UnlockQueries) == 1,
              "Unlock All installs guard and queries");
        runtime::UseLauncherValueForTesting(Cheat::UnlockAllLevels, 0);
        Pump(2);
        Check(image.NoHook(), "Off removes all Unlock All hooks");
        const cheats::detour::Site& site = image.SiteOf(broken);
        const std::vector<uint8_t> foreign(site.length, 0x90);
        Overwrite(image.Base() + site.rva, foreign.data(), foreign.size());
        runtime::UseLauncherValueForTesting(Cheat::UnlockAllLevels, 1);
        Pump(2);
        bool clean = std::memcmp(image.base + site.rva, foreign.data(), foreign.size()) == 0;
        for (size_t i = 0; i < cheats::kHookCount; ++i) {
            const auto id = static_cast<cheats::HookId>(i);
            if (id != broken) clean = clean && image.Hook(id) == 0;
        }
        Check(clean && !runtime::Usable(Cheat::UnlockAllLevels) && runtime::MenuValue(Cheat::UnlockAllLevels) == 0,
              "incompatible bytes roll back all Unlock All hooks and withdraw the cheat");
        Check(CheatText(Cheat::UnlockAllLevels) == "Unlock All Planets & Levels: detour installation failed.",
              "runtime diagnostics name the Unlock All installation failure");
        Check(StatusText().find("Unlock All Planets & Levels") == std::string::npos,
              "F10 status summary omits launcher-only Unlock All");
        Overwrite(image.Base() + site.rva, site.original.data(), site.length);
        runtime::UseLauncherValueForTesting(Cheat::UnlockAllLevels, 0);
        runtime::UseImageForTesting(0);
        Pump(2);
    }
}

void TestUnlockAll(FakeImage& image, const UnlockRun& run, UnlockSave& save, TempSaveDir& files) {
    using cheats::HookId;
    const Frames frames = FramesOf(image);
    const uintptr_t home = save.Key(kHome);
    const uintptr_t locked = save.Key(kLocked);
    const uintptr_t secret = save.Key(kSecret);
    const uintptr_t missing = save.Key(kMissing);
    Check(files.Ready(), "isolated temp directory for save integrity tests exists");
    Check(runtime::MenuValue(Cheat::UnlockAllLevels) == 0, "Unlock All defaults to Off");
    runtime::Change(Cheat::UnlockAllLevels, 0);
    runtime::Change(Cheat::UnlockAllLevels, 1);
    Pump(2);
    Check(runtime::MenuValue(Cheat::UnlockAllLevels) == 0 && Hooked(image, cheats::HookFeature::UnlockQueries) == 0 &&
              Hooked(image, cheats::HookFeature::UnlockGuard) == 0,
          "Unlock All cannot be enabled dynamically during gameplay");

    Check(RelaunchUnlock(1), "Unlock All enabled at startup via launcher");
    Pump(2);
    Check(Hooked(image, cheats::HookFeature::UnlockQueries) == 1 && Hooked(image, cheats::HookFeature::UnlockGuard) == 1,
          "Unlock All guard and query detours are installed");
    runtime::Change(Cheat::UnlockAllLevels, 0);
    runtime::Change(Cheat::UnlockAllLevels, -1);
    runtime::ResetAll();
    Pump(2);
    Check(runtime::MenuValue(Cheat::UnlockAllLevels) == 1 &&
              Hooked(image, cheats::HookFeature::UnlockQueries) == 1 &&
              Hooked(image, cheats::HookFeature::UnlockGuard) == 1,
          "Unlock All remains fixed On during gameplay despite Change or ResetAll");
    const std::string baseline = save.Bytes();
    Check(files.Write("baseline.sav", baseline) && files.Read("baseline.sav") == baseline, "baseline save written");

    // Temporary unlock of known levels/worlds; nonexistent content stays locked.
    Check(Ask(run, HookId::UnlockPlanet, locked) == 1 && Ask(run, HookId::UnlockSelect, secret) == 1 &&
              Ask(run, HookId::UnlockVisual, locked) == 1 && Ask(run, HookId::UnlockSequencePlayed, secret) == 1 &&
              Ask(run, HookId::UnlockPlanetSequence, locked) == 1 && Ask(run, HookId::UnlockSequencePlayedTail, secret) == 1,
          "known locked planets and secret levels become temporarily available");
    Check(Ask(run, HookId::UnlockPlanet, missing) == 0 && Ask(run, HookId::UnlockSelect, missing) == 0 &&
              Ask(run, HookId::UnlockPlanetSequence, missing) == 0,
          "content nonexistent in this installation stays locked");
    Check(Ask(run, HookId::UnlockGalaxy, 2) == 1 && Ask(run, HookId::UnlockGalaxySequence, 4) == 1 &&
              Ask(run, HookId::UnlockGalaxyTarget, 4) == 1 && Ask(run, HookId::UnlockGalaxyTargetSequence, 4) == 1 &&
              Ask(run, HookId::UnlockGalaxy, 3) == 0 && Ask(run, HookId::UnlockGalaxy, 12) == 0,
          "known galaxies open and are targetable; nonexistent worlds stay locked");
    Check(save.Bytes() == baseline, "answering unlock queries never mutates save state");

    // Repeated startup relaunches Off/On restore original rules cleanly.
    for (int i = 0; i < 2; ++i) {
        Check(RelaunchUnlock(0), "relaunch Off");
        Pump(2);
        Check(Hooked(image, cheats::HookFeature::UnlockQueries) == 0 && Hooked(image, cheats::HookFeature::UnlockGuard) == 0 &&
                  Ask(run, HookId::UnlockPlanet, locked) == 0 && Ask(run, HookId::UnlockGalaxy, 2) == 0 &&
                  Ask(run, HookId::UnlockPlanet, home) == 1,
              "startup Off restores original access rules");
        Check(RelaunchUnlock(1), "relaunch On");
        Pump(2);
        Check(Ask(run, HookId::UnlockPlanet, locked) == 1 && Ask(run, HookId::UnlockGalaxy, 2) == 1,
              "startup On restores temporary unlock");
    }

    // Enter locked level -> practice mode blocks all save writes and autosave stays byte-identical.
    SetLevel(run, HookId::GuardLevelEntered, locked, frames.from_map);
    SetLevel(run, HookId::GuardLevelSequence, locked, frames.in_level);
    OpenActivity(run, save, kSecret);
    for (const HookId id : {HookId::GuardLevelCleared, HookId::GuardLevelClearedReset, HookId::GuardLevelClearSequence,
                            HookId::GuardLevelCompleteSequence, HookId::GuardLevelBotHelper, HookId::GuardLevelDiorama,
                            HookId::GuardLevelReset}) {
        SetLevel(run, id, locked, frames.in_level);
    }
    SetLevel(run, HookId::GuardLevelUnlock, secret, frames.in_level);
    SetLevel(run, HookId::GuardLevelSilhouette, secret, frames.in_level);
    for (uint32_t i = 0; i < kIdTables; ++i) {
        SetById(run, save, static_cast<HookId>(static_cast<uint32_t>(HookId::GuardWorldUnlock) + i), 2);
    }
    for (const HookId id : {HookId::GuardFinalShooting, HookId::GuardBossFinal, HookId::GuardCredits}) SetById(run, save, id, 1);
    Check(save.Bytes() == baseline, "all save writes during cheat-reached level are blocked");
    Check(files.Write("autosave.sav", save.Bytes()) && files.Read("autosave.sav") == baseline,
          "autosave with Unlock active is byte-identical to baseline");

    // Practice mode keeps save guard active until entering a legitimately unlocked level from map.
    Check(RelaunchUnlock(0), "guard retention check while in practice");
    Pump(2);
    Check(Hooked(image, cheats::HookFeature::UnlockQueries) == 0 && Hooked(image, cheats::HookFeature::UnlockGuard) == 1,
          "save guard stays active for practice");
    SetLevel(run, HookId::GuardLevelCleared, locked, frames.in_level);
    SetById(run, save, HookId::GuardBotRescued, 3);
    Check(save.Bytes() == baseline, "finishing cheat-reached level still writes nothing");
    SetLevel(run, HookId::GuardLevelEntered, home, frames.from_map);
    Pump(2);
    Check(save.Value(kHome, kEntered) == 1 && Hooked(image, cheats::HookFeature::UnlockGuard) == 0,
          "entering a legitimately unlocked level ends practice and removes guard");

    // Legitimate progress with Unlock On is preserved.
    Check(RelaunchUnlock(1), "startup On for legitimate play");
    Pump(2);
    SetLevel(run, HookId::GuardLevelCleared, home, frames.in_level);
    SetLevel(run, HookId::GuardLevelUnlock, locked, frames.in_level);
    SetById(run, save, HookId::GuardBotRescued, 5);
    SetById(run, save, HookId::GuardWorldUnlock, 2);
    SetById(run, save, HookId::GuardPuzzlePiece, 3);
    Check(save.Value(kHome, kProgress) == 1 && save.Value(kLocked, kUnlockNode) == 1 &&
              UnlockSave::ValueOf(save.IdNode(HookId::GuardBotRescued, 5)) == 1 &&
              UnlockSave::ValueOf(save.IdNode(HookId::GuardWorldUnlock, 2)) == 1 &&
              UnlockSave::ValueOf(save.IdNode(HookId::GuardPuzzlePiece, 3)) == 1,
          "legitimate progress in unlocked levels is saved while Unlock is On");

    // Direct level load into locked level starts practice before first write.
    const std::string before_load = save.Bytes();
    LoadLevel(run, secret);
    SetById(run, save, HookId::GuardPuzzlePiece, 6);
    SetById(run, save, HookId::GuardBotRescued, 4);
    Check(save.Bytes() == before_load, "loading a locked level via any route starts practice before first write");
    SetLevel(run, HookId::GuardLevelEntered, home, frames.from_map);
    Pump(2);

    // Restart with Unlock Off preserves only legitimate progress.
    const std::string legit = save.Bytes();
    Check(files.Write("shutdown.sav", legit), "shutdown save written");
    save.Clear();
    Check(save.Load(files.Read("shutdown.sav")), "restarted save loaded");
    Check(RelaunchUnlock(0), "restarted with Unlock Off");
    Pump(2);
    Check(Ask(run, HookId::UnlockPlanet, home) == 1 && Ask(run, HookId::UnlockPlanet, locked) == 1 &&
              Ask(run, HookId::UnlockPlanet, secret) == 0 && Ask(run, HookId::UnlockGalaxy, 2) == 1 &&
              Ask(run, HookId::UnlockGalaxy, 4) == 0 && Differences(baseline, legit) == 6,
          "restart with Unlock Off retains only legitimate progress");
}

void TestWinterWonder(FakeImage& image, const UnlockRun& run, UnlockSave& save, TempSaveDir& files) {
    using cheats::HookId;
    if (!cheats::Present(image.SiteOf(HookId::UnlockXmasEvent))) {
        Check(P().title == "PPSA21564", "only PPSA21564 lacks Winter Wonder sites");
        return;
    }
    const Frames frames = FramesOf(image);
    const uintptr_t xmas = save.Key(kXmas);
    const uintptr_t missing = save.Key(kMissing);
    RealMemory triggers(0x3000);
    const uintptr_t select = triggers.Base();
    const uintptr_t comet = select + 0x1000;
    const uintptr_t unknown = select + 0x2000;
    Write<uint8_t>(select + cheats::kTriggerRequiredLevel, 1);
    Write<uint8_t>(comet + cheats::kTriggerRequiredLevel, 1);
    Write<uint64_t>(comet + cheats::kTriggerLockedLevelLength, 9);
    const std::string before = save.Bytes();
    Check(files.Write("ww_before.sav", before), "Winter Wonder baseline save written");

    Check(RelaunchUnlock(0), "WW Off");
    Pump(2);
    Check(Ask(run, HookId::UnlockXmasEvent, xmas) == 0 && Ask(run, HookId::UnlockPlanet, xmas) == 0 &&
              Ask(run, HookId::UnlockGalaxy, kXmasWorld) == 0 && TriggerBlocked(run, select, false) == 1 &&
              TriggerBlocked(run, select, true) == 0,
          "WW Off: event off, planet locked, select trigger requires boss_final cleared");

    Check(RelaunchUnlock(1), "WW On");
    Pump(2);
    Check(Ask(run, HookId::UnlockXmasEvent, xmas) == 1 && Ask(run, HookId::UnlockPlanet, xmas) == 1 &&
              Ask(run, HookId::UnlockSelect, xmas) == 1 && Ask(run, HookId::UnlockVisual, xmas) == 1 &&
              Ask(run, HookId::UnlockGalaxy, kXmasWorld) == 1 && Ask(run, HookId::UnlockGalaxyTarget, kXmasWorld) == 1 &&
              Ask(run, HookId::UnlockXmasEvent, missing) == 0,
          "WW On: XmasStartEventFlag on, planet visible/selectable, world targetable");
    Check(TriggerBlocked(run, select, false) == 0 && TriggerBlocked(run, comet, false) == 1 &&
              TriggerBlocked(run, unknown, false) == 1,
          "WW On: select trigger passes without boss_final cleared while comet and unknown triggers stay untouched");
    Check(save.Bytes() == before, "WW On: queries write nothing to save");

    SetLevel(run, HookId::GuardLevelEntered, xmas, frames.from_map);
    LoadLevel(run, xmas);
    SetById(run, save, HookId::GuardBotRescued, 1);
    SetById(run, save, HookId::GuardPuzzlePiece, 1);
    SetLevel(run, HookId::GuardLevelCleared, xmas, frames.in_level);
    SetLevel(run, HookId::GuardLevelUnlock, xmas, frames.in_level);
    SetById(run, save, HookId::GuardWorldUnlock, kXmasWorld);
    for (const HookId id : {HookId::GuardFinalShooting, HookId::GuardBossFinal, HookId::GuardCredits}) SetById(run, save, id, 1);
    Check(save.Bytes() == before && files.Write("ww_autosave.sav", save.Bytes()) && files.Read("ww_autosave.sav") == before,
          "WW: entry, play, collectibles, final flags and autosave leave save byte-identical");

    Check(RelaunchUnlock(0), "WW Off after play");
    SetLevel(run, HookId::GuardLevelEntered, save.Key(kHome), frames.from_map);
    Pump(2);
    Check(Hooked(image, cheats::HookFeature::UnlockGuard) == 0 && Hooked(image, cheats::HookFeature::UnlockQueries) == 0 &&
              Ask(run, HookId::UnlockXmasEvent, xmas) == 0 && TriggerBlocked(run, select, false) == 1,
          "WW: Off and restart restore original locked state");
}

int RunWithLauncherValues() {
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
    TestUnlockFailure();
    TestTimerFlow();
    runtime::UseImageForTesting(image.Base());

    // Title screen: the game has built no gameplay block yet; only Coin Multiplier and verified non-tree hooks exist.
    PumpUntil([] { return runtime::SupportedMask() != 0; });
    Check(runtime::HookFeatures() == kAllFeatures, "every detour window of the synthetic executable is verified and has a stub");
    Check(runtime::SupportedMask() == (cheats::Bit(Cheat::CoinMultiplier) | ExpectedNonTreeMask()),
          "before a level only Coin Multiplier and verified non-tree cheats are available");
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
    Check(runtime::SupportedMask() == ExpectedAllMask(),
          "every verified cheat resolves from its roots even before lazy Speed/Jump globals are cached");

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
    Check(runtime::SupportedMask() == ExpectedAllMask(), "every verified cheat is available once the blocks exist");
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
              image.Hook(cheats::HookId::NoClipVelocity) == 1 && image.Hook(cheats::HookId::CoinMagnet) == 1,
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
              image.Hook(cheats::HookId::NoClipVelocity) == 1 && image.Hook(cheats::HookId::CoinMagnet) == 1,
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

    {
        UnlockSave save(P().unlock);
        UnlockRun run(image);
        TempSaveDir files;
        PutUnlockStandIns(run, save);
        TestUnlockAll(image, run, save, files);
        TestWinterWonder(image, run, save, files);
        if (runtime::MenuValue(Cheat::NoClip) == 0) runtime::Change(Cheat::NoClip, 0);
        if (runtime::MenuValue(Cheat::InfiniteAirJumps) == 0) runtime::Change(Cheat::InfiniteAirJumps, 0);
        Check(RelaunchUnlock(1), "Unlock All On alongside existing cheats");
        Pump(2);
        Check(Hooked(image, cheats::HookFeature::UnlockGuard) == 1 && Hooked(image, cheats::HookFeature::UnlockQueries) == 1 &&
                  image.Hook(cheats::HookId::NoClipCollision) == 1 && image.Hook(cheats::HookId::NoClipVelocity) == 1 &&
                  image.Hook(cheats::HookId::AirJumpGate) == 1,
              "Unlock All coexists cleanly with No Clip and Air Jumps");
    }

    TestPartialInstall(image, tree);

    // Timer & One Hit Kill hook lifecycle on PPSA21567, and clean unavailability on PPSA21564.
    if (P().title == "PPSA21564") {
        Check(!runtime::Usable(Cheat::InfiniteTime) && !runtime::Usable(Cheat::TimerMultiplier) &&
                  !runtime::Usable(Cheat::OneHitKill),
              "PPSA21564 marks Infinite Time, Timer Multiplier and One Hit Kill unavailable");
        Check(CheatText(Cheat::InfiniteTime) == "Infinite Time: unsupported game build." &&
                  CheatText(Cheat::TimerMultiplier) == "Extra Time: unsupported game build." &&
                  CheatText(Cheat::OneHitKill) == "One Hit Kill: unsupported game build.",
              "PPSA21564 reports unsupported game build for timer and combat cheats");
        runtime::Change(Cheat::InfiniteTime, 0);
        runtime::Change(Cheat::TimerMultiplier, 1);
        runtime::Change(Cheat::OneHitKill, 0);
        Pump(2);
        Check(runtime::MenuValue(Cheat::InfiniteTime) == 0 && runtime::MenuValue(Cheat::TimerMultiplier) == 1 &&
                  runtime::MenuValue(Cheat::OneHitKill) == 0,
              "PPSA21564 keeps timer and combat cheats at Off defaults");
    } else {
        Check(runtime::Usable(Cheat::InfiniteTime) && runtime::Usable(Cheat::TimerMultiplier) &&
                  runtime::Usable(Cheat::OneHitKill),
              "PPSA21567 marks Infinite Time, Timer Multiplier and One Hit Kill usable");
        Check(Hooked(image, cheats::HookFeature::Timer) == 0 && Hooked(image, cheats::HookFeature::OneHitKill) == 0,
              "Timer and One Hit Kill detours stay uninstalled while Off");

        runtime::Change(Cheat::TimerMultiplier, 1);
        Pump(2);
        Check(runtime::MenuValue(Cheat::TimerMultiplier) == 2 && Hooked(image, cheats::HookFeature::Timer) == 1,
              "Timer Multiplier 2x installs all five Timer detours");
        runtime::Change(Cheat::InfiniteTime, 0);
        Pump(2);
        Check(runtime::MenuValue(Cheat::InfiniteTime) == 1 && Hooked(image, cheats::HookFeature::Timer) == 1,
              "Infinite Time On keeps Timer detours installed alongside Timer Multiplier");
        runtime::Change(Cheat::InfiniteTime, 0);
        Pump(2);
        Check(runtime::MenuValue(Cheat::InfiniteTime) == 0 && runtime::MenuValue(Cheat::TimerMultiplier) == 2 &&
                  Hooked(image, cheats::HookFeature::Timer) == 1,
              "turning Infinite Time Off keeps Timer detours active for Timer Multiplier 2x");
        runtime::Change(Cheat::TimerMultiplier, -1);
        Pump(2);
        Check(runtime::MenuValue(Cheat::TimerMultiplier) == 1 && Hooked(image, cheats::HookFeature::Timer) == 0,
              "returning Timer Multiplier to 1x removes all Timer detours");

        // Reverse shared-hook order: disabling Timer Multiplier keeps Timer detours active for Infinite Time.
        runtime::Change(Cheat::InfiniteTime, 0);
        Pump(2);
        Check(runtime::MenuValue(Cheat::InfiniteTime) == 1 && Hooked(image, cheats::HookFeature::Timer) == 1,
              "Infinite Time On alone installs all five Timer detours");
        runtime::Change(Cheat::TimerMultiplier, 1);
        runtime::Change(Cheat::TimerMultiplier, 1);
        Pump(2);
        Check(runtime::MenuValue(Cheat::TimerMultiplier) == 5 && Hooked(image, cheats::HookFeature::Timer) == 1,
              "Timer Multiplier 5x coexists with Infinite Time On");
        runtime::Change(Cheat::TimerMultiplier, -1);
        runtime::Change(Cheat::TimerMultiplier, -1);
        Pump(2);
        Check(runtime::MenuValue(Cheat::TimerMultiplier) == 1 && runtime::MenuValue(Cheat::InfiniteTime) == 1 &&
                  Hooked(image, cheats::HookFeature::Timer) == 1,
              "returning Timer Multiplier to 1x keeps Timer detours active for Infinite Time On");
        runtime::Change(Cheat::InfiniteTime, 0);
        Pump(2);
        Check(runtime::MenuValue(Cheat::InfiniteTime) == 0 && Hooked(image, cheats::HookFeature::Timer) == 0,
              "turning Infinite Time Off removes all Timer detours when Timer Multiplier is 1x");

        runtime::Change(Cheat::OneHitKill, 0);
        Pump(2);
        Check(runtime::MenuValue(Cheat::OneHitKill) == 1 && Hooked(image, cheats::HookFeature::OneHitKill) == 1,
              "One Hit Kill On installs both combat detours");
        runtime::Change(Cheat::OneHitKill, 0);
        Pump(2);
        Check(runtime::MenuValue(Cheat::OneHitKill) == 0 && Hooked(image, cheats::HookFeature::OneHitKill) == 0,
              "One Hit Kill Off removes both combat detours");

        // ResetAll clears all three new cheats and removes their detours without disturbing parameter slots.
        runtime::Change(Cheat::InfiniteTime, 0);
        runtime::Change(Cheat::TimerMultiplier, 1);
        runtime::Change(Cheat::OneHitKill, 0);
        Pump(2);
        Check(Hooked(image, cheats::HookFeature::Timer) == 1 && Hooked(image, cheats::HookFeature::OneHitKill) == 1,
              "Timer and One Hit Kill detours run together");
        runtime::ResetAll();
        Pump(2);
        Check(runtime::MenuValue(Cheat::InfiniteTime) == 0 && runtime::MenuValue(Cheat::TimerMultiplier) == 1 &&
                  runtime::MenuValue(Cheat::OneHitKill) == 0 && Hooked(image, cheats::HookFeature::Timer) == 0 &&
                  Hooked(image, cheats::HookFeature::OneHitKill) == 0,
              "ResetAll turns off Timer and One Hit Kill and removes their detours");

        // Partial install failure on a shared Timer site withdraws both Infinite Time and Timer Multiplier.
        const cheats::detour::Site& score_site = image.SiteOf(cheats::HookId::TimeAttackRecordScore);
        const std::vector<uint8_t> foreign_score(score_site.length, 0x90);
        Overwrite(image.Base() + score_site.rva, foreign_score.data(), foreign_score.size());
        runtime::Change(Cheat::TimerMultiplier, 1);
        runtime::GameThreadTick();
        Pump(1);
        Check(image.Hook(cheats::HookId::TimeAttackStart) == 0 &&
                  image.Hook(cheats::HookId::TimeAttackTick) == 0 &&
                  image.Hook(cheats::HookId::TimeAttackFinishTick) == 0 &&
                  image.Hook(cheats::HookId::TimeAttackBirdTick) == 0 &&
                  std::memcmp(image.base + score_site.rva, foreign_score.data(), foreign_score.size()) == 0,
              "a failing shared Timer site rolls back all other Timer sites in the same tick");
        Check(!runtime::Usable(Cheat::InfiniteTime) && !runtime::Usable(Cheat::TimerMultiplier) &&
                  runtime::Usable(Cheat::OneHitKill),
              "shared Timer installation failure withdraws both Infinite Time and Timer Multiplier alone");
        Check(CheatText(Cheat::InfiniteTime) == "Infinite Time: detour installation failed." &&
                  CheatText(Cheat::TimerMultiplier) == "Extra Time: detour installation failed.",
              "F10 reports detour installation failure for both shared Timer cheats");
        Overwrite(image.Base() + score_site.rva, score_site.original.data(), score_site.length);
    }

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

} // namespace

// runtime_tests [PPSA21567|PPSA21564] [idle]. The runtime reads its environment once per process, so
// each mode runs in its own process.
int main(int argc, char** argv) {
    if (argc > 1) {
        g_profile = fake_image::ProfileNamed(argv[1]);
        if (g_profile == nullptr) {
            std::printf("FAIL: no profile for %s\n", argv[1]);
            return 1;
        }
    }
    const bool idle = argc > 2 && std::string_view(argv[2]) == "idle";
    std::printf("Runtime tests%s for %.*s %s on %s\n", idle ? " (idle)" : "", static_cast<int>(P().title.size()), P().title.data(),
                fake_image::VersionOf(P()),
#if defined(_WIN32)
                "Windows (PE)"
#else
                "Linux (ELF)"
#endif
    );
    return idle ? RunIdle() : RunWithLauncherValues();
}
