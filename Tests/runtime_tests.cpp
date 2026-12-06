#include "hybrid/cheats/astroCheatRuntime.h"
#include "fake_game.h"

#include <windows.h>

#include <atomic>
#include <chrono>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <string>
#include <memory>
#include <string_view>
#include <thread>
#include <utility>

using astro::cheats::Cheat;
namespace cheats = astro::cheats;
namespace runtime = astro::cheats::runtime;

namespace {
std::atomic<uint64_t> g_virtual_queries{0};
std::atomic<uint64_t> g_page_queries{0};
} // namespace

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

namespace {

int g_failures = 0;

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
        block = static_cast<uint8_t*>(VirtualAlloc(nullptr, bytes, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE));
    }
    ~RealMemory() { VirtualFree(block, 0, MEM_RELEASE); }
    uintptr_t Base() const { return reinterpret_cast<uintptr_t>(block); }
    uintptr_t End() const { return Base() + size; }
    unsigned char* At(uintptr_t address) { return reinterpret_cast<unsigned char*>(address); }
};

// SizeOfImage of the relinked executable without and with Intel conversion (.amdstub).
constexpr uint32_t kAmdImageSize = 0x1068b000u;
constexpr uint32_t kIntelImageSize = 0x107b3000u;

// The synthetic executable: x64 headers with the game's code and data sections, the code the runtime
// compares and the global pointers, committed page by page inside a reserved range.
struct FakeImage {
    static constexpr uint32_t kReserved = 0x10223000u;
    uint8_t* base = nullptr;

    explicit FakeImage(uint32_t size_of_image = kAmdImageSize) {
        base = static_cast<uint8_t*>(VirtualAlloc(nullptr, kReserved, MEM_RESERVE, PAGE_NOACCESS));
        Commit(0, 0x1000);
        auto* dos = reinterpret_cast<IMAGE_DOS_HEADER*>(base);
        dos->e_magic = IMAGE_DOS_SIGNATURE;
        dos->e_lfanew = 0x80;
        auto* nt = reinterpret_cast<IMAGE_NT_HEADERS64*>(base + 0x80);
        nt->Signature = IMAGE_NT_SIGNATURE;
        nt->FileHeader.Machine = IMAGE_FILE_MACHINE_AMD64;
        const bool intel = size_of_image == kIntelImageSize;
        nt->FileHeader.NumberOfSections = intel ? 3 : 2;
        nt->FileHeader.SizeOfOptionalHeader = sizeof(IMAGE_OPTIONAL_HEADER64);
        nt->OptionalHeader.Magic = IMAGE_NT_OPTIONAL_HDR64_MAGIC;
        nt->OptionalHeader.SizeOfImage = size_of_image;
        IMAGE_SECTION_HEADER* sections = IMAGE_FIRST_SECTION(nt);
        sections[0].VirtualAddress = 0x00010000u;
        sections[0].Misc.VirtualSize = 0x074be000u;
        sections[0].Characteristics = IMAGE_SCN_CNT_CODE | IMAGE_SCN_MEM_EXECUTE | IMAGE_SCN_MEM_READ;
        sections[1].VirtualAddress = 0x08e6c000u;
        sections[1].Misc.VirtualSize = 0x06689000u;
        sections[1].Characteristics = IMAGE_SCN_CNT_INITIALIZED_DATA | IMAGE_SCN_MEM_READ | IMAGE_SCN_MEM_WRITE;
        if (intel) {
            std::memcpy(sections[2].Name, ".amdstub", 8);
            sections[2].VirtualAddress = kAmdImageSize;
            sections[2].Misc.VirtualSize = kIntelImageSize - kAmdImageSize;
            sections[2].Characteristics = IMAGE_SCN_CNT_CODE | IMAGE_SCN_MEM_EXECUTE | IMAGE_SCN_MEM_READ;
        }
        for (const cheats::ImageBytes& check : cheats::kImageChecks) {
            Commit(check.rva, 16 + check.bytes.size());
            std::memcpy(base + check.rva, check.bytes.data(), check.bytes.size());
            if (check.global_rva != 0) {
                const int32_t displacement = static_cast<int32_t>(check.global_rva) - static_cast<int32_t>(check.rva + 7);
                std::memcpy(base + check.rva + 3, &displacement, sizeof(displacement));
            }
        }
        for (const uint32_t rva : {cheats::kHeroRva, cheats::kHeroMoveRva, cheats::kHeroSpeedRva,
                                   cheats::kHeroJumpRva, cheats::kHoverRva, cheats::kGameManagerRva}) {
            Commit(rva, 8);
        }
    }

    ~FakeImage() { VirtualFree(base, 0, MEM_RELEASE); }

    uintptr_t Base() const { return reinterpret_cast<uintptr_t>(base); }

    void Commit(uint32_t rva, size_t length) {
        const uintptr_t start = (reinterpret_cast<uintptr_t>(base) + rva) & ~uintptr_t{0xfff};
        const uintptr_t end = reinterpret_cast<uintptr_t>(base) + rva + length;
        VirtualAlloc(reinterpret_cast<void*>(start), end - start, MEM_COMMIT, PAGE_READWRITE);
    }

    void SetGlobal(uint32_t rva, uintptr_t value) { std::memcpy(base + rva, &value, sizeof(value)); }
};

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

float FloatOf(uintptr_t node) { return Read<float>(node + cheats::kParamValue); }
uint8_t BoolOf(uintptr_t node) { return Read<uint8_t>(node + cheats::kParamBoolValue); }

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

bool Is(cheats::Availability availability) {
    return runtime::Status() == availability;
}

void PublishGameplayRoots(FakeImage& image, const fake_game::TreeAddresses& tree) {
    image.SetGlobal(cheats::kHeroRva, tree.hero);
    image.SetGlobal(cheats::kHoverRva, tree.hover);
}

// Every case where the runtime must refuse or wait, before the supported image is offered. The images
// stay reserved together: the runtime keeps one verdict per image base.
void TestUnavailability(const fake_game::TreeAddresses& tree) {
    FakeImage other;
    FakeImage misplaced;
    FakeImage late;
    FakeImage intel(kIntelImageSize);
    Check(Is(cheats::Availability::NotStarted) && StatusText().starts_with("Runtime initialization failed"),
          "before the first game tick the menu names the runtime as not started");

    {
        PublishGameplayRoots(other, tree);
        const cheats::ImageBytes& getter = cheats::kImageChecks[8];
        other.base[getter.rva + 2] ^= 0xffu;
        runtime::UseImageForTesting(other.Base());
        Check(PumpUntil([] { return Is(cheats::Availability::ExecutableRejected); }), "a foreign executable is rejected");
        Check(runtime::SupportedMask() == 0, "a rejected executable offers no cheat");
        Check(StatusText().find("signature mismatch (Param getter)") != std::string::npos,
              "the menu names the signature that failed");
        Pump(5);
        Check(Near(FloatOf(tree.speed_base), 8.0f) && Near(FloatOf(tree.jump_min), 1.5f) &&
                  Near(FloatOf(tree.duration), 1.5f) && BoolOf(tree.invincible) == 0,
              "nothing is written through a rejected executable even though its globals look valid");
        runtime::UseImageForTesting(0);
    }

    {
        PublishGameplayRoots(misplaced, tree);
        IMAGE_SECTION_HEADER* sections = IMAGE_FIRST_SECTION(reinterpret_cast<IMAGE_NT_HEADERS64*>(misplaced.base + 0x80));
        sections[1].Characteristics |= IMAGE_SCN_MEM_EXECUTE;
        runtime::UseImageForTesting(misplaced.Base());
        Check(PumpUntil([] { return StatusText().find("global outside a writable data section") != std::string::npos; }),
              "globals in an executable section are rejected before any is read");
        Check(runtime::SupportedMask() == 0 && BoolOf(tree.invincible) == 0, "a misplaced layout offers and writes nothing");
        runtime::UseImageForTesting(0);
    }

    {
        const cheats::ImageBytes& hash = cheats::kImageChecks[9];
        const uintptr_t page = (late.Base() + hash.rva) & ~uintptr_t{0xfff};
        VirtualFree(reinterpret_cast<void*>(page), 0x1000, MEM_DECOMMIT);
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
        _putenv_s("ASTROHYBRID_GAME_VERSION", "01.007.000");
        runtime::UseImageForTesting(intel.Base());
        Check(PumpUntil([] { return Is(cheats::Availability::UnsupportedBuild); }), "another game version is unsupported");
        Check(StatusText().find("PPSA21567 01.007.000") != std::string::npos, "the menu names the unsupported build");
        _putenv_s("ASTROHYBRID_GAME_VERSION", "01.019.000");
        // The build is final for a process; a new image is the only way the gate is evaluated again.
        runtime::UseImageForTesting(intel.Base());
        Check(PumpUntil([] { return Is(cheats::Availability::TreeNotReady); }),
              "the Intel-converted layout is verified like the AMD one");
        Check(StatusText().starts_with("Parameter tree not ready"), "the menu says the tree is not ready yet");
        runtime::UseImageForTesting(0);
    }
}

constexpr uint32_t kAllCheats = (uint32_t{1} << cheats::kCheatCount) - 1u;

void PublishAllRoots(FakeImage& image, const fake_game::TreeAddresses& tree) {
    image.SetGlobal(cheats::kHeroRva, tree.hero);
    image.SetGlobal(cheats::kHeroMoveRva, tree.move);
    image.SetGlobal(cheats::kHeroSpeedRva, tree.speed);
    image.SetGlobal(cheats::kHeroJumpRva, tree.jump);
    image.SetGlobal(cheats::kHoverRva, tree.hover);
}

void ClearAllRoots(FakeImage& image) {
    for (const uint32_t rva : {cheats::kHeroRva, cheats::kHeroMoveRva, cheats::kHeroSpeedRva, cheats::kHeroJumpRva, cheats::kHoverRva}) {
        image.SetGlobal(rva, 0);
    }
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

Snapshot Take() {
    const uint64_t virtual_queries = g_virtual_queries.load(std::memory_order_relaxed);
    return {runtime::Counters(), virtual_queries, virtual_queries + g_page_queries.load(std::memory_order_relaxed)};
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

// Every cheat Off from the launcher: the submits must cost one atomic load until F10 or a cheat needs work.
int RunIdle() {
    for (size_t i = 0; i < cheats::kCheatCount; ++i) _putenv_s(cheats::Info(static_cast<Cheat>(i)).environment, "");
    _putenv_s("ASTROHYBRID_GAME_TITLE_ID", "PPSA21567");
    _putenv_s("ASTROHYBRID_GAME_VERSION", "01.019.000");

    FakeImage image(kIntelImageSize);
    RealMemory heap(0x10000);
    const fake_game::TreeAddresses tree = fake_game::BuildGameTree(heap, heap.Base(), heap.Base() + 0x4000);
    AddHeroFiller(heap, tree, heap.Base() + 0x4000, 256);
    Manager title_manager;
    Manager level_manager;
    image.SetGlobal(cheats::kGameManagerRva, title_manager.Address());
    // A level's update stores its manager into the global every frame, as the game's levels do.
    int frame = 0;
    const auto level_update = [&] {
        image.SetGlobal(cheats::kGameManagerRva, (++frame & 1) != 0 ? level_manager.Address() : title_manager.Address());
    };

    runtime::Initialize();
    runtime::UseImageForTesting(image.Base());
    Check(runtime::PendingWork() != 0, "the first submit has the start-up check to do");
    Pump(3);
    Check(runtime::PendingWork() == 0, "with every cheat Off the runtime is idle after the start-up check");
    Check(Is(cheats::Availability::NotChecked), "with every cheat Off the tree is left unchecked");
    Check(runtime::Counters().discoveries == 0, "with every cheat Off the parameter tree is never walked");

    Snapshot idle = Take();
    for (int i = 0; i < 20000; ++i) {
        level_update();
        runtime::GameThreadTick();
    }
    Pump(5);
    Check(Untouched(idle) && runtime::PendingWork() == 0,
          "20000 idle submits at the title screen do no tick, query, read or write while the manager moves");

    // F10 at the title screen: only the coin counter exists, and the open menu keeps looking at a bounded rate.
    MenuFrames(1);
    Check(runtime::SupportedMask() == cheats::Bit(Cheat::CoinMultiplier) && Is(cheats::Availability::Partial),
          "F10 at the title screen offers the coin multiplier only");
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

    // F10 after the long idle: one walk finds all five, and an open menu over a complete tree does not walk again.
    MenuFrames(1);
    Check(runtime::SupportedMask() == kAllCheats && Is(cheats::Availability::Ready),
          "F10 opened after a long idle offers all five cheats");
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

    // The coin multiplier follows the manager the game re-points, without walking the tree.
    for (int step = 0; step < 8 && runtime::MenuValue(Cheat::CoinMultiplier) != 10; ++step) runtime::Change(Cheat::CoinMultiplier, 1);
    image.SetGlobal(cheats::kGameManagerRva, level_manager.Address());
    Pump(3);
    const uint64_t coin_walks = runtime::Counters().discoveries;
    level_manager.counter[1] = 1;
    Pump(3);
    Check(level_manager.counter[1] == 10, "a pickup through the current manager is multiplied");
    image.SetGlobal(cheats::kGameManagerRva, title_manager.Address());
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

    // Several cheats, then Reset all.
    MenuFrames(1);
    SetCheat(Cheat::JumpHeight, 20);
    SetCheat(Cheat::MovementSpeed, 20);
    SetCheat(Cheat::InfiniteGlide, 1);
    MenuFrames(2);
    Check(Near(FloatOf(tree.jump_min), 3.0f) && Near(FloatOf(tree.speed_base), 16.0f) && Near(FloatOf(tree.duration), 3600.0f),
          "three cheats chosen in F10 apply together");
    runtime::ResetAll();
    MenuFrames(1);
    Check(Near(FloatOf(tree.jump_min), 1.5f) && Near(FloatOf(tree.jump_max_speed_y), 14.0f) && Near(FloatOf(tree.speed_base), 8.0f) &&
              Near(FloatOf(tree.speed_max), 10.0f) && Near(FloatOf(tree.duration), 1.5f) && BoolOf(tree.continuous) == 0,
          "Reset all restores every value");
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
                (void) runtime::SupportedMask();
                (void) StatusText();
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
        Check(runtime::GameThread() == GetCurrentThreadId(), "a second submitting thread never takes over a live game thread");
        Check(runtime::MenuValue(Cheat::InfiniteHealth) == 0 && BoolOf(tree.invincible) == 0,
              "after an even number of racing toggles the cheat is Off and restored");
        Check(runtime::PendingWork() == 0, "and the runtime is idle");
    }

    // Shutdown with a change still pending: the next tick restores everything and writes nothing new.
    {
        MenuFrames(1);
        SetCheat(Cheat::InfiniteHealth, 1);
        MenuFrames(1);
        Check(BoolOf(tree.invincible) == 1, "Invincibility is on before the shutdown");
        SetCheat(Cheat::InfiniteGlide, 1);
        runtime::Shutdown();
        Pump(1);
        Check(runtime::Stopped() && BoolOf(tree.invincible) == 0 && Near(FloatOf(tree.duration), 1.5f) && BoolOf(tree.continuous) == 0,
              "a shutdown with a change pending restores and applies nothing new");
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

int RunWithLauncherValues() {
    _putenv_s("ASTROHYBRID_CHEAT_JUMP_HEIGHT", "2");
    _putenv_s("ASTROHYBRID_CHEAT_INFINITE_GLIDE", "1");
    _putenv_s("ASTROHYBRID_CHEAT_INFINITE_HEALTH", "1");
    _putenv_s("ASTROHYBRID_CHEAT_MOVEMENT_SPEED", "2");
    _putenv_s("ASTROHYBRID_CHEAT_COIN_MULTIPLIER", "10");
    _putenv_s("ASTROHYBRID_GAME_TITLE_ID", "PPSA21567");
    _putenv_s("ASTROHYBRID_GAME_VERSION", "01.019.000");

    FakeImage image;
    RealMemory heap(0x4000);
    const fake_game::TreeAddresses tree = fake_game::BuildGameTree(heap, heap.Base(), heap.End());

    // GameManager -> CoinCounter, which holds the balance and the pending coins.
    alignas(8) uint8_t manager[0x200] = {};
    alignas(8) int32_t counter[2] = {46, 0};
    const uintptr_t counter_address = reinterpret_cast<uintptr_t>(counter);
    std::memcpy(manager + 0x128, &counter_address, sizeof(counter_address));
    image.SetGlobal(cheats::kGameManagerRva, reinterpret_cast<uintptr_t>(manager));

    runtime::Initialize();
    TestUnavailability(tree);
    runtime::UseImageForTesting(image.Base());

    // Title screen: the game has built no gameplay block yet; only the coin counter exists.
    PumpUntil([] { return runtime::SupportedMask() != 0; });
    Check(runtime::SupportedMask() == cheats::Bit(Cheat::CoinMultiplier), "before a level only the coin multiplier is available");
    Check(!runtime::Usable(Cheat::JumpHeight) && !runtime::Usable(Cheat::MovementSpeed) &&
              !runtime::Usable(Cheat::InfiniteGlide) && !runtime::Usable(Cheat::InfiniteHealth),
          "the gameplay cheats wait for their blocks");
    Check(runtime::MenuValue(Cheat::JumpHeight) == 0, "an unavailable cheat reads Off even though the launcher chose 2x");
    Check(runtime::CoinCounterFound(), "the coin counter is found");
    Check(Is(cheats::Availability::Partial), "the title screen is partly available");

    // The level loads: Hero and Hover are published first; Move/Speed/Jump also resolve via Hero.
    image.SetGlobal(cheats::kHeroRva, tree.hero);
    image.SetGlobal(cheats::kHoverRva, tree.hover);
    Pump(4);
    Check(runtime::SupportedMask() == (uint32_t{1} << cheats::kCheatCount) - 1u,
          "all five cheats resolve from Hero and Hover even before lazy Speed/Jump globals are cached");

    // A Move global that holds another group is rejected by its hash; the Hero child is used instead.
    image.SetGlobal(cheats::kHeroMoveRva, tree.hover);
    Pump(4);
    Check(runtime::Usable(Cheat::MovementSpeed) && Near(FloatOf(tree.speed_base), 16.0f),
          "a wrong-named Move root falls back to Hero.Move");
    Check(Near(FloatOf(tree.duration), 3600.0f), "the rejected root is never written as Move");

    // Publish the dedicated Hero Move, Speed and Jump globals as well.
    image.SetGlobal(cheats::kHeroMoveRva, tree.move);
    image.SetGlobal(cheats::kHeroSpeedRva, tree.speed);
    image.SetGlobal(cheats::kHeroJumpRva, tree.jump);
    Pump(4);
    Check(runtime::SupportedMask() == (uint32_t{1} << cheats::kCheatCount) - 1u, "all five cheats are available once the blocks exist");
    Check(Is(cheats::Availability::Ready) && StatusText().empty(), "a ready runtime shows no status line");

    // The launcher's values apply at once: 2x speed, 2x jump height, glide, invincibility.
    Check(Near(FloatOf(tree.speed_base), 16.0f), "Movement Speed 2x doubles BaseSpeed");
    Check(Near(FloatOf(tree.speed_max), 20.0f), "Movement Speed 2x doubles MaxSpeed");
    Check(Near(FloatOf(tree.jump_min), 3.0f), "Jump Height 2x doubles HeightMin");
    Check(Near(FloatOf(tree.jump_max), 6.0f), "Jump Height 2x doubles HeightMax");
    Check(Near(FloatOf(tree.jump_max_speed_y), 14.0f * std::sqrt(2.0f)), "Jump Height 2x scales MaxSpeedY by sqrt(2)");
    Check(Near(FloatOf(tree.duration), 3600.0f), "Infinite Glide raises MaxDuration");
    Check(BoolOf(tree.continuous) == 1, "Infinite Glide sets Continuous");
    Check(BoolOf(tree.invincible) == 1, "Invincibility sets Invincible");
    Pump(12);
    Check(Near(FloatOf(tree.speed_base), 16.0f) && Near(FloatOf(tree.speed_max), 20.0f) &&
              Near(FloatOf(tree.jump_min), 3.0f) && Near(FloatOf(tree.jump_max), 6.0f) &&
              Near(FloatOf(tree.jump_max_speed_y), 14.0f * std::sqrt(2.0f)),
          "repeated ticks never multiply again");

    // Each multiplier step applies to the original value; Off restores it exactly.
    for (const auto& [value, scale] : {std::pair{15, 1.5f}, std::pair{20, 2.0f}, std::pair{30, 3.0f}, std::pair{40, 4.0f}, std::pair{60, 6.0f}, std::pair{100, 10.0f}}) {
        while (runtime::MenuValue(Cheat::JumpHeight) != value) runtime::Change(Cheat::JumpHeight, 0);
        const float speed_scale = value <= 40 ? scale : 4.0f;
        if (value <= 40) while (runtime::MenuValue(Cheat::MovementSpeed) != value) runtime::Change(Cheat::MovementSpeed, 0);
        Pump(3);
        Check(Near(FloatOf(tree.jump_min), 1.5f * scale) && Near(FloatOf(tree.jump_max), 3.0f * scale) &&
                  Near(FloatOf(tree.jump_max_speed_y), 14.0f * std::sqrt(scale)),
              "Jump Height scales the heights by the step and MaxSpeedY by its square root");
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
              Near(FloatOf(tree.speed_max), 10.0f),
          "Off restores the original jump and speed values");
    runtime::Change(Cheat::JumpHeight, 0);
    runtime::Change(Cheat::MovementSpeed, 0);
    Pump(3);
    Check(Near(FloatOf(tree.jump_min), 1.5f * 1.5f) && Near(FloatOf(tree.speed_base), 8.0f * 1.5f),
          "the cycle starts again from the original values");
    runtime::ResetAll();
    Pump(2);
    while (runtime::MenuValue(Cheat::JumpHeight) != 20) runtime::Change(Cheat::JumpHeight, 0);
    while (runtime::MenuValue(Cheat::MovementSpeed) != 20) runtime::Change(Cheat::MovementSpeed, 0);
    while (runtime::MenuValue(Cheat::InfiniteGlide) != 1) runtime::Change(Cheat::InfiniteGlide, 0);
    while (runtime::MenuValue(Cheat::InfiniteHealth) != 1) runtime::Change(Cheat::InfiniteHealth, 0);
    Pump(3);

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

    // The game writes a new baseline (a level reload); the next application scales that one.
    runtime::Change(Cheat::MovementSpeed, 1);
    Pump(2);
    Check(Near(FloatOf(tree.speed_base), 8.0f * 1.5f) && Near(FloatOf(tree.speed_max), 10.0f * 1.5f),
          "the first step is 1.5x");
    Write<float>(tree.speed_base + cheats::kParamValue, 10.0f);
    Pump(2);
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

    // Coins: only a pickup is multiplied.
    for (int step = 0; step < 3; ++step) runtime::Change(Cheat::CoinMultiplier, 1);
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
    Pump(2);
    image.SetGlobal(cheats::kHeroRva, 0);
    image.SetGlobal(cheats::kHeroMoveRva, 0);
    image.SetGlobal(cheats::kHeroSpeedRva, 0);
    image.SetGlobal(cheats::kHeroJumpRva, 0);
    Write<float>(tree.jump_min + cheats::kParamValue, 123.0f);
    Pump(4);
    Check(!runtime::Usable(Cheat::JumpHeight) && !runtime::Usable(Cheat::MovementSpeed) &&
              !runtime::Usable(Cheat::InfiniteHealth),
          "the Hero cheats become unavailable");
    Check(runtime::Usable(Cheat::InfiniteGlide), "the Hover cheat stays available");
    Check(Near(FloatOf(tree.jump_min), 123.0f), "a block that is gone is never written");
    image.SetGlobal(cheats::kHeroRva, tree.hero);
    image.SetGlobal(cheats::kHeroMoveRva, tree.move);
    image.SetGlobal(cheats::kHeroSpeedRva, tree.speed);
    image.SetGlobal(cheats::kHeroJumpRva, tree.jump);
    Pump(3);
    Check(runtime::Usable(Cheat::JumpHeight) && runtime::Usable(Cheat::MovementSpeed),
          "blocks that come back are resolved again");

    // Shutdown restores on the next tick.
    runtime::Shutdown();
    Pump(2);
    Check(runtime::Stopped(), "shutdown stops the runtime");
    Check(Near(FloatOf(tree.duration), 1.5f) && BoolOf(tree.invincible) == 0, "shutdown restored the values");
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

// The runtime reads its environment once per process, so each mode runs in its own process.
int main(int argc, char** argv) {
    if (argc > 1 && std::string_view(argv[1]) == "idle") return RunIdle();
    return RunWithLauncherValues();
}
