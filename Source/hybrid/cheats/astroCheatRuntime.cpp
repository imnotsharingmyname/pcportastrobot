#include "astroCheatRuntime.h"
#include "astro_detour.h"
#include "astro_hooks.h"
#include "astro_param_tree.h"

#include <algorithm>
#include <array>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <mutex>
#include <string_view>
#include <vector>

#if defined(_WIN32)
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#elif defined(__linux__)
#include <dlfcn.h>
#include <link.h>
#include <sys/types.h>
#include <unistd.h>
#else
#define ASTRO_CHEATS_UNSUPPORTED_PLATFORM
#endif

namespace astro::cheats::runtime {
namespace {

using ParamMemory = cheats::ParamMemory;
using ParamHeader = cheats::ParamHeader;
using ParamKind = cheats::ParamKind;

#if defined(_WIN32)
constexpr char kPlatform[] = "windows";
#elif defined(__linux__)
constexpr char kPlatform[] = "linux";
#else
constexpr char kPlatform[] = "other";
#endif

#if defined(_WIN32)

bool MemoryReadable(void*, uintptr_t address, size_t size) {
    SIZE_T left = size;
    uintptr_t cursor = address;
    while (left != 0) {
        MEMORY_BASIC_INFORMATION info;
        if (VirtualQuery(reinterpret_cast<LPCVOID>(cursor), &info, sizeof(info)) == 0) return false;
        if (info.State != MEM_COMMIT) return false;
        if ((info.Protect & (PAGE_NOACCESS | PAGE_GUARD)) != 0) return false;
        const uintptr_t base = reinterpret_cast<uintptr_t>(info.BaseAddress);
        const uintptr_t end = base + info.RegionSize;
        if (cursor < base || cursor >= end) return false;
        const size_t chunk = static_cast<size_t>(std::min<uintptr_t>(left, end - cursor));
        cursor += chunk;
        left -= chunk;
    }
    return true;
}

bool MemoryWritable(void*, uintptr_t address, size_t size) {
    SIZE_T left = size;
    uintptr_t cursor = address;
    while (left != 0) {
        MEMORY_BASIC_INFORMATION info;
        if (VirtualQuery(reinterpret_cast<LPCVOID>(cursor), &info, sizeof(info)) == 0) return false;
        if (info.State != MEM_COMMIT) return false;
        if ((info.Protect & (PAGE_NOACCESS | PAGE_GUARD)) != 0) return false;
        const DWORD protect = info.Protect & 0xffu;
        if (protect != PAGE_READWRITE && protect != PAGE_WRITECOPY &&
            protect != PAGE_EXECUTE_READWRITE && protect != PAGE_EXECUTE_WRITECOPY) {
            return false;
        }
        const uintptr_t base = reinterpret_cast<uintptr_t>(info.BaseAddress);
        const uintptr_t end = base + info.RegionSize;
        if (cursor < base || cursor >= end) return false;
        const size_t chunk = static_cast<size_t>(std::min<uintptr_t>(left, end - cursor));
        cursor += chunk;
        left -= chunk;
    }
    return true;
}

bool MemoryRead(void*, uintptr_t address, void* destination, size_t size) {
    if (!MemoryReadable(nullptr, address, size)) return false;
    std::memcpy(destination, reinterpret_cast<const void*>(address), size);
    return true;
}

bool MemoryWrite(void*, uintptr_t address, const void* source, size_t size) {
    if (!MemoryWritable(nullptr, address, size)) return false;
    std::memcpy(reinterpret_cast<void*>(address), source, size);
    return true;
}

std::atomic<uintptr_t> g_image_override{0};

uintptr_t ModuleBase() {
    const uintptr_t forced = g_image_override.load(std::memory_order_relaxed);
    return forced != 0 ? forced : reinterpret_cast<uintptr_t>(GetModuleHandleW(nullptr));
}

constexpr size_t kMaxImageSections = 96;

struct ImageLayout {
    uint32_t size_of_image = 0;
    size_t count = 0;
    std::array<cheats::ImageSection, kMaxImageSections> sections{};
};

// nullptr when read; "unreadable" is retried, any other answer is final for this image.
const char* ReadImageLayout(uintptr_t base, ImageLayout* layout) {
    if (!MemoryReadable(nullptr, base, sizeof(IMAGE_DOS_HEADER))) return "unreadable";
    const auto* dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(base);
    if (dos->e_magic != IMAGE_DOS_SIGNATURE || dos->e_lfanew <= 0) return "not a PE image";
    const uintptr_t nt_address = base + static_cast<uintptr_t>(dos->e_lfanew);
    if (!MemoryReadable(nullptr, nt_address, sizeof(IMAGE_NT_HEADERS64))) return "unreadable";
    const auto* nt = reinterpret_cast<const IMAGE_NT_HEADERS64*>(nt_address);
    if (nt->Signature != IMAGE_NT_SIGNATURE || nt->FileHeader.Machine != IMAGE_FILE_MACHINE_AMD64 ||
        nt->OptionalHeader.Magic != IMAGE_NT_OPTIONAL_HDR64_MAGIC) {
        return "not an x64 PE image";
    }
    const size_t count = nt->FileHeader.NumberOfSections;
    if (count == 0 || count > kMaxImageSections) return "unexpected section count";
    const uintptr_t first = nt_address + offsetof(IMAGE_NT_HEADERS64, OptionalHeader) + nt->FileHeader.SizeOfOptionalHeader;
    if (!MemoryReadable(nullptr, first, count * sizeof(IMAGE_SECTION_HEADER))) return "unreadable";
    const auto* headers = reinterpret_cast<const IMAGE_SECTION_HEADER*>(first);
    layout->size_of_image = nt->OptionalHeader.SizeOfImage;
    layout->count = count;
    for (size_t i = 0; i < count; ++i) {
        const uint32_t size = headers[i].Misc.VirtualSize != 0 ? headers[i].Misc.VirtualSize : headers[i].SizeOfRawData;
        layout->sections[i] = {headers[i].VirtualAddress, size, headers[i].Characteristics};
    }
    return nullptr;
}

void ExecutableName(char* out, size_t size) {
    char path[MAX_PATH] = {};
    const DWORD length = GetModuleFileNameA(nullptr, path, MAX_PATH);
    const char* name = path;
    for (DWORD i = 0; i < length; ++i) {
        if (path[i] == '\\' || path[i] == '/') name = path + i + 1;
    }
    std::snprintf(out, size, "%s", length == 0 ? "unknown" : name);
}

uint32_t CurrentThreadId() {
    return GetCurrentThreadId();
}

bool ThreadAlive(uint32_t id) {
    HANDLE handle = OpenThread(THREAD_QUERY_LIMITED_INFORMATION, FALSE, id);
    if (handle == nullptr) return false;
    DWORD code = 0;
    const bool alive = GetExitCodeThread(handle, &code) && code == STILL_ACTIVE;
    CloseHandle(handle);
    return alive;
}

#elif defined(__linux__)

struct MapRange {
    uintptr_t begin;
    uintptr_t end;
    bool readable;
    bool writable;
};

std::mutex g_maps_mutex;
std::vector<MapRange> g_maps;

void RefreshMaps() {
    std::vector<MapRange> maps;
    FILE* file = std::fopen("/proc/self/maps", "r");
    if (file == nullptr) {
        std::lock_guard lock(g_maps_mutex);
        g_maps.clear();
        return;
    }
    char line[512];
    while (std::fgets(line, sizeof(line), file) != nullptr) {
        unsigned long long begin = 0;
        unsigned long long end = 0;
        char perms[8] = {};
        if (std::sscanf(line, "%llx-%llx %7s", &begin, &end, perms) != 3) continue;
        MapRange range{static_cast<uintptr_t>(begin), static_cast<uintptr_t>(end),
                       perms[0] == 'r', perms[1] == 'w'};
        if (range.end > range.begin) maps.push_back(range);
    }
    std::fclose(file);
    std::lock_guard lock(g_maps_mutex);
    g_maps = std::move(maps);
}

bool RangeHas(uintptr_t address, size_t size, bool writable) {
    if (size == 0) return false;
    std::lock_guard lock(g_maps_mutex);
    const uintptr_t end = address + size;
    if (end < address) return false;
    for (const MapRange& range : g_maps) {
        if (address >= range.begin && end <= range.end) {
            return range.readable && (!writable || range.writable);
        }
    }
    return false;
}

bool MemoryReadable(void*, uintptr_t address, size_t size) {
    if (!RangeHas(address, size, false)) {
        RefreshMaps();
        return RangeHas(address, size, false);
    }
    return true;
}

bool MemoryWritable(void*, uintptr_t address, size_t size) {
    if (!RangeHas(address, size, true)) {
        RefreshMaps();
        return RangeHas(address, size, true);
    }
    return true;
}

bool MemoryRead(void*, uintptr_t address, void* destination, size_t size) {
    if (!MemoryReadable(nullptr, address, size)) return false;
    std::memcpy(destination, reinterpret_cast<const void*>(address), size);
    return true;
}

bool MemoryWrite(void*, uintptr_t address, const void* source, size_t size) {
    if (!MemoryWritable(nullptr, address, size)) return false;
    std::memcpy(reinterpret_cast<void*>(address), source, size);
    return true;
}

#endif

#if !defined(_WIN32)

struct ImageLayout {
    uint32_t size_of_image = 0;
    size_t count = 0;
    std::array<cheats::ImageSection, 1> sections{};
};

// The ELF addresses of the parameter globals are not verified, so no base is ever offered.
uintptr_t ModuleBase() { return 0; }
const char* ReadImageLayout(uintptr_t, ImageLayout*) { return "unsupported platform"; }
void ExecutableName(char* out, size_t size) { std::snprintf(out, size, "%s", "unknown"); }

#endif

#if defined(__linux__)

uint32_t CurrentThreadId() { return static_cast<uint32_t>(gettid()); }
bool ThreadAlive(uint32_t) { return true; }

#elif !defined(_WIN32)

bool MemoryReadable(void*, uintptr_t, size_t) { return false; }
bool MemoryWritable(void*, uintptr_t, size_t) { return false; }
bool MemoryRead(void*, uintptr_t, void*, size_t) { return false; }
bool MemoryWrite(void*, uintptr_t, const void*, size_t) { return false; }
uint32_t CurrentThreadId() { return 1; }
bool ThreadAlive(uint32_t) { return true; }

#endif

const ParamMemory g_memory{nullptr, MemoryReadable, MemoryWritable, MemoryRead, MemoryWrite};

constexpr uintptr_t kCoinCounterOffset = 0x128;
constexpr float kInfiniteHoverSeconds = 3600.0f;
// The submit NIDs run several times per frame; the tree walk and the coin poll need far less.
constexpr auto kTickInterval = std::chrono::milliseconds(10);
constexpr auto kOwnerCheckInterval = std::chrono::milliseconds(250);
constexpr uint64_t kApplyEveryTicks = 3;
constexpr uint64_t kIdleApplyEveryTicks = 15;
constexpr uint64_t kRefreshEveryTicks = 60;

// One tweakable value of the game's parameter tree and what is known about it: a float, or a bool
// handled as an int.
struct ParamSlot {
    const char* name = "";
    ParamKind kind = ParamKind::Float;
    uint32_t hash = 0;
    uintptr_t node = 0;
    uintptr_t address = 0;
    float original_float = 0.0f;
    float written_float = 0.0f;
    int32_t original_int = 0;
    int32_t written_int = 0;
    bool captured = false;
    bool applied = false;

    bool IsFloat() const { return kind == ParamKind::Float; }

    bool ReadInt(uintptr_t at, int32_t* value) const { return cheats::ReadParamBool(g_memory, at, value); }

    bool WriteInt(uintptr_t at, int32_t value) const { return cheats::WriteParamBool(g_memory, at, value); }

    bool ReadValue(uintptr_t at, float* number, int32_t* integer) const {
        return IsFloat() ? cheats::ReadParamFloat(g_memory, at, number) : ReadInt(at, integer);
    }

    bool PlausibleFloat(float value) const { return std::isfinite(value) && value > 0.0f && value <= 1.0e6f; }

    // True when the game's current effective node is the one written before.
    bool StillAt() const { return node != 0 && address != 0 && cheats::EffectiveParamNode(g_memory, node) == address; }

    void Forget() {
        address = 0;
        captured = false;
        applied = false;
    }

    // Puts the value back only if the node it was written to is still the one the game reads; a
    // node that is gone cannot be proven alive, so nothing is written to it.
    void Restore() {
        if (!captured || !applied) return;
        if (StillAt()) {
            if (IsFloat()) {
                float value = 0.0f;
                if (cheats::ReadParamFloat(g_memory, address, &value) && value == written_float) {
                    cheats::WriteParamFloat(g_memory, address, original_float);
                }
            } else {
                int32_t value = 0;
                if (ReadInt(address, &value) && value == written_int) WriteInt(address, original_int);
            }
        }
        applied = false;
    }

    bool Refresh(uintptr_t found_node) {
        uint8_t found_kind = 0;
        node = found_node;
        if (found_node == 0) {
            Restore();
            Forget();
            return false;
        }
        if (!cheats::ReadParamField(g_memory, found_node + cheats::kParamKind, &found_kind) ||
            found_kind != static_cast<uint8_t>(kind)) {
            Forget();
            return false;
        }
        const uintptr_t effective = cheats::EffectiveParamNode(g_memory, found_node);
        if (effective == 0) {
            Forget();
            return false;
        }
        if (effective != address) {
            Restore();
            address = effective;
            captured = false;
            applied = false;
        }
        float number = 0.0f;
        int32_t integer = 0;
        if (!ReadValue(address, &number, &integer) || (IsFloat() && !PlausibleFloat(number))) {
            captured = false;
            applied = false;
            return false;
        }
        if (IsFloat()) {
            if (!captured || (applied && number != written_float)) original_float = number;
        } else if (!captured || (applied && integer != written_int)) {
            original_int = integer;
        }
        captured = true;
        return true;
    }

    void ApplyFloat(float value) {
        if (!captured || !StillAt()) return;
        float current = 0.0f;
        int32_t unused = 0;
        if (!ReadValue(address, &current, &unused) || !PlausibleFloat(current)) {
            applied = false;
            return;
        }
        if (applied && current != written_float) original_float = current;
        if (current == value || cheats::WriteParamFloat(g_memory, address, value)) {
            written_float = value;
            applied = true;
        }
    }

    void ApplyInt(int32_t value) {
        if (!captured || !StillAt()) return;
        int32_t current = 0;
        if (!ReadInt(address, &current)) {
            applied = false;
            return;
        }
        if (applied && current != written_int) original_int = current;
        if (current == value || WriteInt(address, value)) {
            written_int = value;
            applied = true;
        }
    }
};

enum class ImageState : uint8_t { Unknown, Verified, Rejected };

struct RootState {
    const char* name = "";
    uint32_t hash = 0;
    uintptr_t address = 0;
    const char* problem = "not read";
    uint32_t found_hash = 0;
    uint8_t kind = 0;

    bool Ok() const { return problem == nullptr; }
};

struct RuntimeData {
    std::mutex mutex;
    std::array<int, kCheatCount> saved{};
    cheats::Session session;
    std::atomic<uint32_t> supported{0};
    std::atomic<bool> coin_found{false};
    std::atomic<uint32_t> game_thread{0};
    std::atomic<int64_t> owner_checked_ms{0};
    std::atomic<bool> pending_apply{false};
    std::atomic<bool> stopping{false};
    bool stopped = false;
    std::chrono::steady_clock::time_point next_tick{};
    bool coin_started = false;
    bool initialized = false;
    uint64_t tick = 0;
    uintptr_t image_base = 0;
    ImageState image = ImageState::Unknown;
    const char* image_problem = nullptr;
    uintptr_t manager_root = 0;
    std::atomic<uint8_t> availability{static_cast<uint8_t>(cheats::Availability::NotStarted)};
    char detail[384] = {};
    uint32_t logged_mask = 0;

    RootState hero{"Hero", cheats::kHeroHash};
    RootState move{"Move", cheats::kMoveHash};
    RootState speed{"Speed", cheats::kSpeedHash};
    RootState jump{"Jump", cheats::kJumpHash};
    RootState hover{"Hover", cheats::kHoverHash};
    RootState second_jump{"SecondJump", cheats::kSecondJumpHash};
    RootState double_jump{"DoubleJump", cheats::kDoubleJumpHash};

    ParamSlot speed_base{"speed_base", ParamKind::Float, cheats::kBaseSpeedHash};
    ParamSlot speed_max{"speed_max", ParamKind::Float, cheats::kMaxSpeedHash};
    ParamSlot jump_min{"jump_min", ParamKind::Float, cheats::kHeightMinHash};
    ParamSlot jump_max{"jump_max", ParamKind::Float, cheats::kHeightMaxHash};
    ParamSlot jump_max_speed_y{"jump_max_speed_y", ParamKind::Float, cheats::kMaxSpeedYHash};
    ParamSlot hover_duration{"hover_duration", ParamKind::Float, cheats::kMaxDurationHash};
    ParamSlot hover_continuous{"hover_continuous", ParamKind::Bool, cheats::kContinuousHash};
    ParamSlot invincible{"invincible", ParamKind::Bool, cheats::kInvincibleHash};
    ParamSlot second_jump_once{"second_jump_once", ParamKind::Bool, cheats::kOnlyOnceHash};
    ParamSlot double_jump_velocity{"double_jump_velocity", ParamKind::Float, cheats::kVelocityYHash};

    // Detours: the verified features, their stubs and the jump each site gets.
    uint32_t hook_features = 0;
    uint8_t* stubs = nullptr;
    std::array<detour::Detour, cheats::kHookCount> detours{};
    std::array<bool, cheats::kHookCount> hook_ready{};
    std::array<bool, cheats::kHookCount> hook_failed{};
    std::array<cheats::HookProblem, cheats::kHookFeatureCount> hook_problem{};
    uint32_t stub_attempts = 0;
    uint64_t stub_retry_tick = 0;

    uintptr_t coin_counter = 0;
    int previous_total = 0;
    int previous_temp = 0;
    bool previous_valid = false;
};

RuntimeData& Data() {
    static RuntimeData data;
    return data;
}

std::array<ParamSlot*, 10> AllSlots(RuntimeData& data) {
    return {&data.speed_base, &data.speed_max, &data.jump_min, &data.jump_max, &data.jump_max_speed_y,
            &data.hover_duration, &data.hover_continuous, &data.invincible, &data.second_jump_once,
            &data.double_jump_velocity};
}

bool ReadU64(uintptr_t address, uintptr_t* value) {
    return MemoryRead(nullptr, address, value, sizeof(*value));
}

uintptr_t Global(uintptr_t base, uintptr_t rva) {
    uintptr_t value = 0;
    if (base == 0) return 0;
    if (!ReadU64(base + rva, &value)) return 0;
    return value;
}

// A root is a group node of the expected name; anything else is another object or not built yet.
void ProbeRoot(RootState& root, uintptr_t address, bool check_hash) {
    root.address = address;
    root.found_hash = 0;
    root.kind = 0;
    if (address == 0) {
        root.problem = "not built";
    } else {
        cheats::ParamHeader header;
        if (!cheats::ReadParamHeader(g_memory, address, &header)) {
            root.problem = "unreadable";
        } else {
            root.found_hash = header.hash;
            root.kind = header.kind;
            if (!cheats::IsGroup(header)) root.problem = "not a group";
            else if (check_hash && header.hash != root.hash) root.problem = "hash mismatch";
            else root.problem = nullptr;
        }
    }
}

uintptr_t FindDirectChild(uintptr_t group, uint32_t hash) {
    if (group == 0) return 0;
    cheats::ParamHeader header;
    if (!cheats::ReadParamHeader(g_memory, group, &header) || !cheats::IsGroup(header)) return 0;
    uintptr_t child = header.first;
    for (int i = 0; child != 0 && i < cheats::kParamMaxVisits; ++i) {
        cheats::ParamHeader child_header;
        if (!cheats::ReadParamHeader(g_memory, child, &child_header) || child_header.parent != group) return 0;
        if (child_header.hash == hash) return child;
        if (child_header.next == child) return 0;
        child = child_header.next;
    }
    return 0;
}

uintptr_t FindChild(uintptr_t root, uint32_t hash) {
    if (root == 0) return 0;
    cheats::ParamWalk walk{g_memory};
    uintptr_t found = 0;
    walk.Find(root, hash, &found);
    return found == root ? 0 : found;
}

uintptr_t FindNested(uintptr_t root, uint32_t parent, uint32_t child) {
    if (root == 0) return 0;
    cheats::ParamWalk walk{g_memory};
    uintptr_t found = 0;
    walk.FindChild(root, parent, child, &found);
    return found;
}

const char* Env(Cheat cheat) {
    return std::getenv(Info(cheat).environment);
}

// What the detour handlers share with the runtime. Handlers run on the game's own threads inside the
// code they detour, so they only touch registers and memory that code is about to use itself.
struct HookShared {
    std::atomic<uintptr_t> image{0};
    std::atomic<uintptr_t> image_end{0};
    std::atomic<bool> air_on{false};
    std::atomic<bool> no_clip_on{false};
    std::atomic<bool> magnet_on{false};
    std::atomic<uint32_t> magnet_pending{0};
    std::atomic<uint64_t> tick{0};

    cheats::SpinLock air_lock;
    cheats::AirJumpTracker air;
    uintptr_t pending_ctrl = 0;
    int32_t pending_type = 0;

    cheats::SpinLock magnet_lock;
    cheats::MagnetTable magnet;
};

HookShared g_hooks;
constexpr cheats::MagnetTuning kMagnetTuning{};

// A coin left alone this many ticks (about two seconds) was collected, unloaded or culled.
constexpr uint64_t kMagnetForgetTicks = 200;

int64_t NowMs() {
    return std::chrono::duration_cast<std::chrono::milliseconds>(std::chrono::steady_clock::now().time_since_epoch()).count();
}

template <typename T>
T Load(uintptr_t address) {
    return *reinterpret_cast<const volatile T*>(address);
}

cheats::Vec4 LoadVec4(uintptr_t address) {
    cheats::Vec4 value;
    std::memcpy(&value, reinterpret_cast<const void*>(address), sizeof(value));
    return value;
}

// cmp byte [r15+0x73d], 0 in the second-jump dispatcher (r15 hero, rbx controller, r14b "needs a press").
// A held button hands over to the hover by clearing r14b, as the callers that need no press do.
ASTRO_SYSV int AirJumpGateHandler(detour::Context* context, detour::Vector*) {
    if (!g_hooks.air_on.load(std::memory_order_relaxed)) return 0;
    const uintptr_t hero = context->r15;
    const bool pressed = Load<uint8_t>(hero + cheats::kHeroJumpPressed) != 0;
    const bool held = Load<uint8_t>(hero + cheats::kHeroJumpHeld) != 0;
    const int64_t now = NowMs();
    std::lock_guard lock(g_hooks.air_lock);
    const cheats::AirJumpAction action =
        g_hooks.air.Decide(hero, pressed, held, now, cheats::kAirJumpHoverAfterMs);
    g_hooks.pending_ctrl = action == cheats::AirJumpAction::None ? 0 : context->rbx;
    g_hooks.pending_type = action == cheats::AirJumpAction::DoubleJump ? cheats::kSecondJumpDoubleJump
                         : action == cheats::AirJumpAction::Hover    ? cheats::kSecondJumpHover
                                                                     : 0;
    if (action == cheats::AirJumpAction::Hover) {
        context->r14 &= ~uint64_t{0xff};
    }
    return 0;
}

// call SecondJump.Type() in the same dispatcher: the gate's decision replaces the parameter's answer.
ASTRO_SYSV int AirJumpTypeHandler(detour::Context* context, detour::Vector*) {
    if (!g_hooks.air_on.load(std::memory_order_relaxed)) return 0;
    int32_t type = 0;
    uintptr_t ctrl = 0;
    {
        std::lock_guard lock(g_hooks.air_lock);
        type = g_hooks.pending_type;
        ctrl = g_hooks.pending_ctrl;
        g_hooks.pending_type = 0;
        g_hooks.pending_ctrl = 0;
    }
    if (type == 0 || ctrl != context->rbx) return 0;
    context->rax = static_cast<uint32_t>(type);
    return 1;
}

// vsubps xmm0, xmm0, [rbp-0x140] in the hero's collision step: xmm0 and [r15] hold the velocity after the
// resolver, [rbp-0x140] the one it was given. While No Clip is on the horizontal part stays what the player
// asked for and the vertical part stays the resolver's, so floors, slopes and gravity are the game's.
ASTRO_SYSV int NoClipCollisionHandler(detour::Context* context, detour::Vector* vectors) {
    if (!g_hooks.no_clip_on.load(std::memory_order_relaxed)) return 0;
    const uintptr_t velocity_at = context->r15;
    if (velocity_at < 0x10000) return 0;
    const cheats::Vec4 before = LoadVec4(context->rbp - cheats::kHeroCollisionRequested);
    const cheats::Vec4 after = LoadVec4(velocity_at);
    const cheats::Vec4 held{vectors[0].f[0], vectors[0].f[1], vectors[0].f[2], vectors[0].f[3]};
    if (!cheats::Finite(before) || !cheats::Finite(after) || std::memcmp(&held, &after, sizeof(held)) != 0) return 0;
    const cheats::NoClipStep step = cheats::NoClipResolve(before, after);
    if (!step.lateral_ignored) return 0;
    *reinterpret_cast<cheats::Vec4*>(velocity_at) = step.velocity;
    vectors[0].f[0] = step.velocity.x;
    vectors[0].f[2] = step.velocity.z;
    return 0;
}

// vsubps xmm0, xmm0, [rbp-0x60] in PriCoin::CheckPlayerGot (rbx coin, xmm0 hero position). The coin is
// moved through its own SetPosition and the frame copy follows, so the reach test right after sees it.
ASTRO_SYSV int CoinMagnetHandler(detour::Context* context, detour::Vector* vectors) {
    const bool on = g_hooks.magnet_on.load(std::memory_order_relaxed);
    if (!on && g_hooks.magnet_pending.load(std::memory_order_relaxed) == 0) return 0;
    const uintptr_t image = g_hooks.image.load(std::memory_order_relaxed);
    const uintptr_t image_end = g_hooks.image_end.load(std::memory_order_relaxed);
    const uintptr_t coin = context->rbx;
    const uintptr_t vtable = Load<uintptr_t>(coin);
    if (vtable < image || vtable + cheats::kCoinCheckPlayerGotSlot + 8 > image_end ||
        Load<uintptr_t>(vtable + cheats::kCoinGetPositionSlot) != image + cheats::kCoinGetPositionRva ||
        Load<uintptr_t>(vtable + cheats::kCoinSetPositionSlot) != image + cheats::kCoinSetPositionRva ||
        Load<uintptr_t>(vtable + cheats::kCoinCheckPlayerGotSlot) != image + cheats::kCoinCheckPlayerGotRva) {
        return 0;
    }
    auto* frame_position = reinterpret_cast<cheats::Vec4*>(context->rbp - cheats::kCoinPositionFrame);
    const float reach_sq = Load<float>(context->rbp - cheats::kCoinReachFrame);
    const cheats::Vec4 hero{vectors[0].f[0], vectors[0].f[1], vectors[0].f[2], vectors[0].f[3]};
    const cheats::Vec4 position = *frame_position;
    cheats::Vec4 target{};
    cheats::MagnetResult result = cheats::MagnetResult::None;
    {
        std::lock_guard lock(g_hooks.magnet_lock);
        result = g_hooks.magnet.Step(coin, vtable, position, hero, reach_sq, on, g_hooks.tick.load(std::memory_order_relaxed),
                                     kMagnetTuning, &target);
        g_hooks.magnet_pending.store(static_cast<uint32_t>(g_hooks.magnet.Count()), std::memory_order_relaxed);
    }
    if (result == cheats::MagnetResult::None) return 0;
    alignas(16) const cheats::Vec4 placed = target;
    using SetPosition = void(ASTRO_SYSV*)(uintptr_t self, const cheats::Vec4* position);
    reinterpret_cast<SetPosition>(image + cheats::kCoinSetPositionRva)(coin, &placed);
    *frame_position = placed;
    return 0;
}

constexpr std::array<detour::Handler, cheats::kHookCount> kHookHandlers = {
    AirJumpGateHandler, AirJumpTypeHandler, NoClipCollisionHandler, CoinMagnetHandler};

struct ImageVerdict {
    ImageState state;  // Unknown: memory could not be read yet, try again later
    const char* reason;
    const char* item;
};

// The exact code that publishes the globals must be present; anything else is another build.
ImageVerdict VerifyImage(uintptr_t base, ImageLayout& layout) {
    if (const char* problem = ReadImageLayout(base, &layout)) {
        const bool retry = std::string_view(problem) == "unreadable";
        return {retry ? ImageState::Unknown : ImageState::Rejected, "PE headers", problem};
    }
    const cheats::ImageProblem placement = cheats::ImageLayoutProblem(
        std::span<const cheats::ImageSection>(layout.sections.data(), layout.count), layout.size_of_image);
    if (placement.reason != nullptr) return {ImageState::Rejected, placement.reason, placement.item};
    for (const cheats::ImageBytes& check : cheats::kImageChecks) {
        const size_t length = cheats::CheckLength(check);
        std::array<uint8_t, 96> code{};
        if (length > code.size()) return {ImageState::Rejected, "signature too long", check.name};
        if (!MemoryRead(nullptr, base + check.rva, code.data(), length)) return {ImageState::Unknown, "signature unreadable", check.name};
        if (!cheats::ImageBytesMatch(check, code.data(), length)) return {ImageState::Rejected, "signature mismatch", check.name};
    }
    return {ImageState::Verified, nullptr, ""};
}

void SetAvailability(cheats::Availability availability, const char* detail) {
    RuntimeData& data = Data();
    const uint32_t mask = data.supported.load(std::memory_order_relaxed);
    const auto previous = static_cast<cheats::Availability>(data.availability.load(std::memory_order_relaxed));
    const bool same_detail = std::string_view(data.detail) == detail;
    if (previous == availability && same_detail && mask == data.logged_mask) return;
    data.availability.store(static_cast<uint8_t>(availability), std::memory_order_relaxed);
    std::snprintf(data.detail, sizeof(data.detail), "%s", detail);
    data.logged_mask = mask;
    std::fprintf(stderr, "Cheats: %s%s%s, mask 0x%02x\n", cheats::AvailabilityName(availability),
                 detail[0] != '\0' ? ": " : "", detail, mask);
}

bool HookCheckMatches(uintptr_t base, const ImageLayout& layout, const cheats::ImageBytes& check) {
    const std::span<const cheats::ImageSection> sections(layout.sections.data(), layout.count);
    const size_t length = cheats::CheckLength(check);
    const cheats::ImageSection* code = cheats::SectionHolding(sections, check.rva, length, layout.size_of_image);
    if (code == nullptr || (code->characteristics & (cheats::kSectionExecute | cheats::kSectionRead)) !=
                               (cheats::kSectionExecute | cheats::kSectionRead)) {
        return false;
    }
    if (check.global_rva != 0) {
        const cheats::ImageSection* global = cheats::SectionHolding(sections, check.global_rva, sizeof(uint64_t), layout.size_of_image);
        if (global == nullptr || (global->characteristics & (cheats::kSectionRead | cheats::kSectionWrite)) !=
                                     (cheats::kSectionRead | cheats::kSectionWrite) ||
            (global->characteristics & cheats::kSectionExecute) != 0) {
            return false;
        }
    }
    std::array<uint8_t, 96> bytes{};
    return length <= bytes.size() && MemoryRead(nullptr, base + check.rva, bytes.data(), length) &&
           cheats::ImageBytesMatch(check, bytes.data(), length);
}

constexpr size_t kStubBlockBytes = cheats::kHookCount * detour::kStubSize;
// A failed stub allocation is tried again a few times, seconds apart, never per frame.
constexpr uint32_t kStubAttempts = 5;
constexpr uint64_t kStubRetryTicks = 300;

using ArenaQuery = bool (*)(uintptr_t address, uintptr_t* start, uintptr_t* end);
std::atomic<HostDonate> g_host_donate{nullptr};
std::atomic<void*> g_host_user{nullptr};
std::atomic<ArenaQuery> g_arena_query{nullptr};

detour::HostArena CurrentHostArena() {
    detour::HostArena arena;
    arena.donate = g_host_donate.load(std::memory_order_acquire);
    arena.user = g_host_user.load(std::memory_order_acquire);
    arena.next_used = g_arena_query.load(std::memory_order_acquire);
#if defined(_WIN32)
    if (arena.next_used == nullptr) {
        if (HMODULE libc = GetModuleHandleA("libc.prx")) {
            arena.next_used = reinterpret_cast<ArenaQuery>(reinterpret_cast<void*>(GetProcAddress(libc, "GuestArenaNextUsed_nid_no_patch")));
        }
    }
#endif
    return arena;
}

detour::NearWindow StubWindow(uintptr_t base) {
    uintptr_t first = UINTPTR_MAX;
    uintptr_t last = 0;
    for (const cheats::HookSite& hook : cheats::kHookSites) {
        first = std::min<uintptr_t>(first, base + hook.site.rva);
        last = std::max<uintptr_t>(last, base + hook.site.rva + hook.site.length);
    }
    return detour::ReachWindow(first, last, detour::kGranularity);
}

void WithdrawSites(RuntimeData& data, uint32_t* features, cheats::HookProblem problem, const char* why) {
    for (const cheats::HookSite& hook : cheats::kHookSites) {
        const uint32_t bit = cheats::FeatureBit(hook.feature);
        if ((*features & bit) == 0) continue;
        *features &= ~bit;
        data.hook_problem[static_cast<size_t>(hook.feature)] = problem;
        std::fprintf(stderr, "Cheats: %s withdrawn: %s (%s)\n", cheats::FeatureName(hook.feature),
                     cheats::HookProblemText(problem), why);
    }
}

bool AllocateStubsLocked(RuntimeData& data, uintptr_t base, uintptr_t image_end, uint32_t* features) {
    if (data.stubs != nullptr) return true;
    ++data.stub_attempts;
    const detour::HostArena arena = CurrentHostArena();
    detour::AllocationReport report;
    const detour::NearWindow window = StubWindow(base);
    data.stubs = detour::AllocateNear(window, image_end, kStubBlockBytes, &arena, &report);
    std::fprintf(stderr,
                 "Cheats: stub block attempt %u: window 0x%llx-0x%llx, %zu bytes, free regions %u, arena %s (donate %d, "
                 "query %d), arena candidates %u -> %s at 0x%llx%s%s (error %lu)\n",
                 data.stub_attempts, static_cast<unsigned long long>(window.low), static_cast<unsigned long long>(window.high),
                 report.bytes, report.free_regions, report.arena ? "usable" : "missing", arena.donate != nullptr,
                 arena.next_used != nullptr, report.arena_candidates, report.source,
                 static_cast<unsigned long long>(report.address), report.failure != nullptr ? ": " : "",
                 report.failure != nullptr ? report.failure : "", report.error);
    if (data.stubs != nullptr) return true;
    data.stub_retry_tick = data.tick + kStubRetryTicks;
    char why[160] = {};
    std::snprintf(why, sizeof(why), "%s, error %lu, attempt %u of %u", report.failure, report.error, data.stub_attempts,
                  kStubAttempts);
    WithdrawSites(data, features, cheats::HookProblem::Allocation, why);
    return false;
}

// Each detour cheat is offered only if every window of game code it relies on is the analysed one and
// its stubs are built within reach; a failure withdraws that cheat alone.
void VerifyHooksLocked(uintptr_t base, const ImageLayout& layout) {
    RuntimeData& data = Data();
    data.hook_features = 0;
    data.hook_ready.fill(false);
    data.hook_failed.fill(false);
    data.hook_problem.fill(cheats::HookProblem::None);
    data.detours = {};
    uint32_t features = (uint32_t{1} << cheats::kHookFeatureCount) - 1u;
    for (const cheats::HookCheck& check : cheats::kHookChecks) {
        if (HookCheckMatches(base, layout, check.bytes)) continue;
        if ((features & cheats::FeatureBit(check.feature)) != 0) {
            std::fprintf(stderr, "Cheats: %s withdrawn: signature mismatch (%s)\n", cheats::FeatureName(check.feature),
                         check.bytes.name);
            data.hook_problem[static_cast<size_t>(check.feature)] = cheats::HookProblem::Signature;
        }
        features &= ~cheats::FeatureBit(check.feature);
    }
    bool any_site = false;
    for (const cheats::HookSite& hook : cheats::kHookSites) any_site |= (features & cheats::FeatureBit(hook.feature)) != 0;
    if (any_site) AllocateStubsLocked(data, base, base + layout.size_of_image, &features);
    uint8_t* image = reinterpret_cast<uint8_t*>(base);
    for (size_t i = 0; i < cheats::kHookCount; ++i) {
        const cheats::HookSite& hook = cheats::kHookSites[i];
        if ((features & cheats::FeatureBit(hook.feature)) == 0) continue;
        uint8_t* stub = data.stubs + i * detour::kStubSize;
        const size_t size = detour::BuildStub(stub, detour::kStubSize, image, hook.site, kHookHandlers[i]);
        const bool prepared = size != 0 && detour::Prepare(&data.detours[i], image, hook.site, stub);
        const int state = prepared ? detour::State(data.detours[i]) : -1;
        if (!prepared || state != 0) {
            data.hook_problem[static_cast<size_t>(hook.feature)] =
                state == -1 && prepared ? cheats::HookProblem::Installation : cheats::HookProblem::Generation;
            std::fprintf(stderr, "Cheats: %s withdrawn: %s for the %s site (%s)\n", cheats::FeatureName(hook.feature),
                         cheats::HookProblemText(data.hook_problem[static_cast<size_t>(hook.feature)]), hook.name,
                         size == 0 ? "the stub does not fit or a jump is out of rel32 reach"
                         : !prepared ? "the site crosses an aligned block or the stub is out of reach"
                                     : "the site holds unexpected bytes");
            features &= ~cheats::FeatureBit(hook.feature);
        }
    }
    unsigned long seal_error = 0;
    if (data.stubs != nullptr && any_site && !detour::SealStubs(data.stubs, detour::kGranularity, &seal_error)) {
        char why[64] = {};
        std::snprintf(why, sizeof(why), "VirtualProtect error %lu", seal_error);
        WithdrawSites(data, &features, cheats::HookProblem::Protection, why);
    }
    for (size_t i = 0; i < cheats::kHookCount; ++i) {
        data.hook_ready[i] = (features & cheats::FeatureBit(cheats::kHookSites[i].feature)) != 0;
    }
    data.hook_features = features;
    g_hooks.image.store(base, std::memory_order_relaxed);
    g_hooks.image_end.store(base + layout.size_of_image, std::memory_order_relaxed);
    char names[128] = {};
    size_t used = 0;
    for (uint32_t f = 0; f < cheats::kHookFeatureCount; ++f) {
        if ((features & (uint32_t{1} << f)) == 0 || used >= sizeof(names)) continue;
        used += static_cast<size_t>(std::snprintf(names + used, sizeof(names) - used, "%s%s", used != 0 ? ", " : "",
                                                  cheats::FeatureName(static_cast<cheats::HookFeature>(f))));
    }
    std::fprintf(stderr, "Cheats: detour code verified for %s (%zu signatures)\n", used != 0 ? names : "nothing",
                 std::size(cheats::kHookChecks));
}

bool HookReady(const RuntimeData& data, cheats::HookFeature feature) {
    if ((data.hook_features & cheats::FeatureBit(feature)) == 0) return false;
    for (size_t i = 0; i < cheats::kHookCount; ++i) {
        if (cheats::kHookSites[i].feature == feature && (!data.hook_ready[i] || data.hook_failed[i])) return false;
    }
    return true;
}

// Installs or removes one detour; a site holding bytes nobody here wrote is left alone for good.
void SetHook(RuntimeData& data, cheats::HookId id, bool on) {
    const size_t i = static_cast<size_t>(id);
    if (!data.hook_ready[i] || data.hook_failed[i]) return;
    const int state = detour::State(data.detours[i]);
    if (state == (on ? 1 : 0)) return;
    unsigned long error = 0;
    const detour::WriteResult result = state < 0 ? detour::WriteResult::Mismatch : detour::Write(data.detours[i], on, &error);
    if (result != detour::WriteResult::Done) {
        data.hook_failed[i] = true;
        data.hook_problem[static_cast<size_t>(cheats::kHookSites[i].feature)] = cheats::HookProblem::Installation;
        std::fprintf(stderr, "Cheats: the %s detour could not be %s (%s, error %lu); its cheat is withdrawn\n",
                     cheats::kHookSites[i].name, on ? "installed" : "removed",
                     result == detour::WriteResult::Protect ? "page protection" : "unexpected bytes", error);
    }
}

// Every flag off first, so a thread already inside a stub passes straight through, then every site back.
void HooksOffLocked(RuntimeData& data) {
    g_hooks.air_on.store(false, std::memory_order_relaxed);
    g_hooks.no_clip_on.store(false, std::memory_order_relaxed);
    g_hooks.magnet_on.store(false, std::memory_order_relaxed);
    for (size_t i = 0; i < cheats::kHookCount; ++i) SetHook(data, static_cast<cheats::HookId>(i), false);
    {
        std::lock_guard lock(g_hooks.magnet_lock);
        g_hooks.magnet.Clear();
        g_hooks.magnet_pending.store(0, std::memory_order_relaxed);
    }
    std::lock_guard lock(g_hooks.air_lock);
    g_hooks.air = {};
    g_hooks.pending_ctrl = 0;
    g_hooks.pending_type = 0;
}

// Stub allocation that failed is tried again on a later refresh; nothing is installed meanwhile.
void RetryStubsLocked(RuntimeData& data, uintptr_t base) {
    if (data.stubs != nullptr || data.stub_attempts == 0 || data.stub_attempts >= kStubAttempts ||
        data.tick < data.stub_retry_tick) {
        return;
    }
    bool waiting = false;
    for (const cheats::HookProblem problem : data.hook_problem) waiting |= problem == cheats::HookProblem::Allocation;
    if (!waiting) return;
    ImageLayout layout;
    if (ReadImageLayout(base, &layout) != nullptr) return;
    VerifyHooksLocked(base, layout);
}

bool ImageVerified(uintptr_t base) {
    RuntimeData& data = Data();
    if (base == data.image_base && data.image != ImageState::Unknown) {
        return data.image == ImageState::Verified;
    }
    // Another image: the previous one's detours come out before they are forgotten.
    HooksOffLocked(data);
    data.hook_features = 0;
    data.hook_ready.fill(false);
    data.detours = {};
    data.stubs = nullptr;
    data.stub_attempts = 0;
    data.stub_retry_tick = 0;
    data.hook_problem.fill(cheats::HookProblem::None);
    data.image_base = base;
    ImageLayout layout;
    const ImageVerdict verdict = VerifyImage(base, layout);
    data.image = verdict.state;
    char name[64] = {};
    ExecutableName(name, sizeof(name));
    if (verdict.state == ImageState::Verified) {
        std::fprintf(stderr, "Cheats: executable %s verified: SizeOfImage 0x%x, %zu sections, %zu signatures\n", name,
                     layout.size_of_image, layout.count, std::size(cheats::kImageChecks));
        data.image_problem = nullptr;
        VerifyHooksLocked(base, layout);
        return true;
    }
    char detail[sizeof(data.detail)] = {};
    std::snprintf(detail, sizeof(detail), "%s (%s)", verdict.reason, verdict.item);
    if (data.image_problem != verdict.item) {
        std::fprintf(stderr, "Cheats: executable %s %s: %s, SizeOfImage 0x%x, %zu sections\n", name,
                     verdict.state == ImageState::Unknown ? "not readable yet" : "rejected", detail,
                     layout.size_of_image, layout.count);
        data.image_problem = verdict.item;
    }
    SetAvailability(cheats::Availability::ExecutableRejected, detail);
    return false;
}

bool CoinLoad(uintptr_t address, int32_t* value) {
    if (address == 0 || (address & 3u) != 0 || !MemoryReadable(nullptr, address, sizeof(int32_t))) {
        return false;
    }
    *value = std::atomic_ref<int32_t>(*reinterpret_cast<int32_t*>(address)).load(std::memory_order_relaxed);
    return true;
}

void RefreshCoinCounter(uintptr_t base, uint32_t* mask) {
    RuntimeData& data = Data();
    const uintptr_t manager = Global(base, cheats::kGameManagerRva);
    data.manager_root = manager;
    uintptr_t counter = 0;
    if (manager == 0) return;
    if (!MemoryReadable(nullptr, manager + kCoinCounterOffset, sizeof(counter)) ||
        !ReadU64(manager + kCoinCounterOffset, &counter) || counter == 0) {
        data.coin_counter = 0;
        data.previous_valid = false;
        data.coin_found.store(false, std::memory_order_relaxed);
        return;
    }
    const bool shape = (counter & 3u) == 0 && MemoryWritable(nullptr, counter, 8);
    int32_t total = 0;
    int32_t temp = 0;
    if (!shape || !CoinLoad(counter, &total) || !CoinLoad(counter + 4, &temp) || total < 0 ||
        total > cheats::kCoinCap || temp < 0 || temp > cheats::kCoinCap) {
        data.coin_counter = 0;
        data.previous_valid = false;
        data.coin_found.store(false, std::memory_order_relaxed);
        return;
    }
    if (!data.coin_started) {
        data.coin_started = true;
    }
    if (data.coin_counter != counter) {
        data.coin_counter = counter;
        data.previous_valid = false;
    }
    data.coin_found.store(true, std::memory_order_relaxed);
    *mask |= cheats::Bit(Cheat::CoinMultiplier);

}

bool EnvBuildUnsupported() {
    const char* title = std::getenv("ASTROHYBRID_GAME_TITLE_ID");
    const char* version = std::getenv("ASTROHYBRID_GAME_VERSION");
    if (title == nullptr || version == nullptr || title[0] == '\0' || version[0] == '\0') {
        return false;
    }
    return cheats::SupportedForBuild(title, version) == 0;
}

void ClearRoots(RuntimeData& data) {
    HooksOffLocked(data);
    for (ParamSlot* slot : AllSlots(data)) {
        slot->Restore();
        slot->Forget();
        slot->node = 0;
    }
    data.coin_counter = 0;
    data.previous_valid = false;
    data.coin_found.store(false, std::memory_order_relaxed);
    data.supported.store(0, std::memory_order_relaxed);
}

// Names the roots that are not usable yet, e.g. "Hero not built, coin counter missing".
void DescribeTree(const RuntimeData& data, char* out, size_t size) {
    size_t used = 0;
    out[0] = '\0';
    for (const RootState* root : {&data.hero, &data.move, &data.speed, &data.jump, &data.hover, &data.second_jump}) {
        if (root->Ok() || used >= size) continue;
        used += static_cast<size_t>(std::snprintf(out + used, size - used, "%s%s %s", used != 0 ? ", " : "", root->name, root->problem));
    }
    if (!data.coin_found.load(std::memory_order_relaxed) && used < size) {
        used += static_cast<size_t>(std::snprintf(out + used, size - used, "%scoin counter missing", used != 0 ? ", " : ""));
    }
    for (uint32_t f = 0; f < cheats::kHookFeatureCount && used < size; ++f) {
        if (data.hook_problem[f] == cheats::HookProblem::None) continue;
        used += static_cast<size_t>(std::snprintf(out + used, size - used, "%s%s %s", used != 0 ? ", " : "",
                                                  cheats::FeatureName(static_cast<cheats::HookFeature>(f)),
                                                  cheats::HookProblemText(data.hook_problem[f])));
    }
}

void RefreshLocked() {
    RuntimeData& data = Data();
    const uintptr_t base = ModuleBase();
    // Only the Windows PE produced by the relinker is verified; the Linux ELF layout is not.
    if (base == 0) {
        ClearRoots(data);
        SetAvailability(cheats::Availability::UnsupportedPlatform, "");
        return;
    }
    if (EnvBuildUnsupported()) {
        ClearRoots(data);
        char build[64] = {};
        std::snprintf(build, sizeof(build), "%s %s", std::getenv("ASTROHYBRID_GAME_TITLE_ID"),
                      std::getenv("ASTROHYBRID_GAME_VERSION"));
        SetAvailability(cheats::Availability::UnsupportedBuild, build);
        return;
    }
    if (!ImageVerified(base)) {
        ClearRoots(data);
        return;
    }
    RetryStubsLocked(data, base);
    uint32_t mask = 0;
    ProbeRoot(data.hero, Global(base, cheats::kHeroRva), true);
    ProbeRoot(data.move, Global(base, cheats::kHeroMoveRva), true);
    ProbeRoot(data.speed, Global(base, cheats::kHeroSpeedRva), true);
    ProbeRoot(data.jump, Global(base, cheats::kHeroJumpRva), true);
    ProbeRoot(data.hover, Global(base, cheats::kHoverRva), true);
    const uintptr_t hero = data.hero.Ok() ? data.hero.address : 0;
    const uintptr_t move = data.move.Ok() ? data.move.address : FindDirectChild(hero, cheats::kMoveHash);
    const uintptr_t speed = data.speed.Ok() ? data.speed.address : FindDirectChild(move, cheats::kSpeedHash);
    const uintptr_t jump = data.jump.Ok() ? data.jump.address : FindDirectChild(hero, cheats::kJumpHash);

    data.speed_base.Refresh(FindDirectChild(speed, cheats::kBaseSpeedHash));
    data.speed_max.Refresh(FindDirectChild(speed, cheats::kMaxSpeedHash));
    data.jump_min.Refresh(FindDirectChild(jump, cheats::kHeightMinHash));
    data.jump_max.Refresh(FindDirectChild(jump, cheats::kHeightMaxHash));
    data.jump_max_speed_y.Refresh(FindDirectChild(jump, cheats::kMaxSpeedYHash));

    const uintptr_t hover = data.hover.Ok() ? data.hover.address : 0;
    data.hover_duration.Refresh(hover != 0 ? FindChild(hover, cheats::kMaxDurationHash) : 0);
    data.hover_continuous.Refresh(hover != 0 ? FindChild(hover, cheats::kContinuousHash) : 0);

    const uintptr_t invincible = hero != 0 ? FindNested(hero, cheats::kDebugHash, cheats::kInvincibleHash) : 0;
    data.invincible.Refresh(invincible);

    if (data.speed_base.captured && data.speed_max.captured) mask |= cheats::Bit(Cheat::MovementSpeed);
    if (data.jump_min.captured && data.jump_max.captured) mask |= cheats::Bit(Cheat::JumpHeight);
    if (data.hover_duration.captured) mask |= cheats::Bit(Cheat::InfiniteGlide);
    if (data.invincible.captured) mask |= cheats::Bit(Cheat::InfiniteHealth);

    ProbeRoot(data.second_jump, Global(base, cheats::kSecondJumpRva), true);
    const uintptr_t second_jump = data.second_jump.Ok() ? data.second_jump.address : 0;
    data.second_jump_once.Refresh(FindDirectChild(second_jump, cheats::kOnlyOnceHash));
    if (data.second_jump_once.captured && HookReady(data, cheats::HookFeature::AirJumps)) {
        mask |= cheats::Bit(Cheat::InfiniteAirJumps);
    }
    // DoubleJump is read only when its own code is verified; without it air jumps keep the native height.
    const bool air_height = HookReady(data, cheats::HookFeature::AirJumpHeight);
    ProbeRoot(data.double_jump, air_height ? Global(base, cheats::kDoubleJumpRva) : 0, true);
    data.double_jump_velocity.Refresh(data.double_jump.Ok() ? FindDirectChild(data.double_jump.address, cheats::kVelocityYHash) : 0);

    if (hero != 0 && HookReady(data, cheats::HookFeature::NoClip)) mask |= cheats::Bit(Cheat::NoClip);
    if (hero != 0 && HookReady(data, cheats::HookFeature::CoinMagnet)) mask |= cheats::Bit(Cheat::CoinMagnet);

    RefreshCoinCounter(base, &mask);
    mask &= cheats::kAllCheats;

    data.supported.store(mask, std::memory_order_relaxed);
    char tree[sizeof(data.detail)] = {};
    if (mask != cheats::kAllCheats) DescribeTree(data, tree, sizeof(tree));
    SetAvailability(cheats::AvailabilityFor(mask), tree);
}

// True while every block the slots were resolved from is the one the game still holds.
bool RootsCurrent() {
    const uintptr_t base = ModuleBase();
    if (base == 0) return true;
    const RuntimeData& data = Data();
    if (data.image != ImageState::Verified) return true;
    return Global(base, cheats::kHeroRva) == data.hero.address &&
           Global(base, cheats::kHeroMoveRva) == data.move.address &&
           Global(base, cheats::kHeroSpeedRva) == data.speed.address &&
           Global(base, cheats::kHeroJumpRva) == data.jump.address &&
           Global(base, cheats::kHoverRva) == data.hover.address &&
           Global(base, cheats::kSecondJumpRva) == data.second_jump.address &&
           (!HookReady(data, cheats::HookFeature::AirJumpHeight) ||
            Global(base, cheats::kDoubleJumpRva) == data.double_jump.address) &&
           Global(base, cheats::kGameManagerRva) == data.manager_root;
}

int EffectiveLocked(Cheat cheat) {
    RuntimeData& data = Data();
    return cheats::GatedValue(cheat, data.session.Effective(cheat, data.saved[cheats::Index(cheat)]), false,
                              data.supported.load(std::memory_order_relaxed));
}

void ApplyScaled(ParamSlot& slot, bool on, float scale) {
    if (on) {
        slot.ApplyFloat(slot.original_float * scale);
    } else {
        slot.Restore();
    }
}

bool AnyCheatOn() {
    for (size_t i = 0; i < kCheatCount; ++i) {
        if (EffectiveLocked(static_cast<Cheat>(i)) != OffValue(static_cast<Cheat>(i))) return true;
    }
    return false;
}

void ApplyLocked() {
    RuntimeData& data = Data();
    // Every slot is resolved again right before it is written: a node is only touched while the
    // game still reads it through the same effective address.
    for (ParamSlot* slot : AllSlots(data)) {
        if (slot->node != 0) slot->Refresh(slot->node);
    }

    const int jump = EffectiveLocked(Cheat::JumpHeight);
    const float height_scale = jump == 0 ? 1.0f : cheats::SpeedMultiplier(jump);
    const float speed_y_scale = jump == 0 ? 1.0f : cheats::JumpVelocityScale(jump);
    ApplyScaled(data.jump_min, jump != 0, height_scale);
    ApplyScaled(data.jump_max, jump != 0, height_scale);
    ApplyScaled(data.jump_max_speed_y, jump != 0, speed_y_scale);

    const int speed = EffectiveLocked(Cheat::MovementSpeed);
    const float speed_scale = speed == 0 ? 1.0f : cheats::SpeedMultiplier(speed);
    ApplyScaled(data.speed_base, speed != 0, speed_scale);
    ApplyScaled(data.speed_max, speed != 0, speed_scale);

    if (EffectiveLocked(Cheat::InfiniteGlide) != 0) {
        data.hover_duration.ApplyFloat(kInfiniteHoverSeconds);
        data.hover_continuous.ApplyInt(1);
    } else {
        data.hover_duration.Restore();
        data.hover_continuous.Restore();
    }

    if (EffectiveLocked(Cheat::InfiniteHealth) != 0) {
        data.invincible.ApplyInt(1);
    } else {
        data.invincible.Restore();
    }

    // The game's own second-jump dispatcher: OnlyOnce off re-arms it in the air, and the detours pick the
    // native double jump for each new press and the native hover while the button stays held.
    const bool air = EffectiveLocked(Cheat::InfiniteAirJumps) != 0 && data.second_jump_once.captured;
    if (air) {
        data.second_jump_once.ApplyInt(0);
        g_hooks.air_on.store(true, std::memory_order_relaxed);
        SetHook(data, cheats::HookId::AirJumpGate, true);
        SetHook(data, cheats::HookId::AirJumpType, true);
    } else {
        if (g_hooks.air_on.exchange(false, std::memory_order_relaxed)) {
            std::lock_guard lock(g_hooks.air_lock);
            g_hooks.air = {};
            g_hooks.pending_ctrl = 0;
            g_hooks.pending_type = 0;
        }
        SetHook(data, cheats::HookId::AirJumpGate, false);
        SetHook(data, cheats::HookId::AirJumpType, false);
        data.second_jump_once.Restore();
    }
    // Jump Height reaches the air jumps through the double jump's own launch speed; other powers keep theirs.
    ApplyScaled(data.double_jump_velocity, air && jump != 0, speed_y_scale);

    // The detour is in the game's code only while No Clip is on; the flag goes first so a thread already
    // inside the stub passes straight through.
    const bool no_clip = EffectiveLocked(Cheat::NoClip) != 0;
    g_hooks.no_clip_on.store(no_clip, std::memory_order_relaxed);
    SetHook(data, cheats::HookId::NoClipCollision, no_clip);

    // Coins moved while the magnet was on go back the next time the game checks them; the detour stays
    // until every one of them is back or forgotten.
    const bool magnet = EffectiveLocked(Cheat::CoinMagnet) != 0;
    g_hooks.magnet_on.store(magnet, std::memory_order_relaxed);
    uint32_t pending = 0;
    {
        std::lock_guard lock(g_hooks.magnet_lock);
        g_hooks.magnet.Purge(g_hooks.tick.load(std::memory_order_relaxed), kMagnetForgetTicks);
        pending = static_cast<uint32_t>(g_hooks.magnet.Count());
        g_hooks.magnet_pending.store(pending, std::memory_order_relaxed);
    }
    SetHook(data, cheats::HookId::CoinMagnet, magnet || pending != 0);
}

// A pickup raises the pending count; the extra coins join it, and the game banks the whole amount
// itself, so the balance, the HUD and the save mirror stay consistent.
void CoinTickLocked() {
    RuntimeData& data = Data();
    if (data.coin_counter == 0 || !MemoryWritable(nullptr, data.coin_counter, 8)) return;
    int32_t total = 0;
    int32_t temp = 0;
    if (!CoinLoad(data.coin_counter, &total) || !CoinLoad(data.coin_counter + 4, &temp)) return;
    if (total < 0 || total > cheats::kCoinCap || temp < 0 || temp > cheats::kCoinCap) {
        data.previous_valid = false;
        return;
    }
    if (data.previous_valid && cheats::IsCoinPickup(data.previous_total, data.previous_temp, total, temp)) {
        const int delta = temp - data.previous_temp;
        const int multiplier = EffectiveLocked(Cheat::CoinMultiplier);
        const int extra = cheats::ExtraPendingCoins(total, temp, delta, multiplier);
        if (extra > 0) {
            std::atomic_ref<int32_t> temp_ref(*reinterpret_cast<int32_t*>(data.coin_counter + 4));
            int32_t expected = temp;
            if (!temp_ref.compare_exchange_strong(expected, temp + extra, std::memory_order_relaxed)) {
                data.previous_valid = false;
                return;
            }
            temp += extra;
        }
    }
    data.previous_total = total;
    data.previous_temp = temp;
    data.previous_valid = true;
}

void RestoreLocked() {
    RuntimeData& data = Data();
    HooksOffLocked(data);
    for (ParamSlot* slot : AllSlots(data)) slot->Restore();
    data.previous_valid = false;
    data.supported.store(0, std::memory_order_relaxed);
}

void InitializeLocked() {
    RuntimeData& data = Data();
    if (data.initialized) return;
    for (size_t i = 0; i < kCheatCount; ++i) {
        const Cheat cheat = static_cast<Cheat>(i);
        const char* value = Env(cheat);
        data.saved[i] = value == nullptr ? OffValue(cheat) : ValueFromSaved(cheat, value);
    }
    data.initialized = true;
    const char* title = std::getenv("ASTROHYBRID_GAME_TITLE_ID");
    const char* version = std::getenv("ASTROHYBRID_GAME_VERSION");
    std::fprintf(stderr, "Cheats: runtime %s, game %s %s, platform %s\n", kRuntimeId, title != nullptr ? title : "unknown",
                 version != nullptr ? version : "unknown", kPlatform);
}

// The thread that serializes every access. It only changes when the owner has exited, which proves
// it can no longer be inside a write.
bool OwnsThread(RuntimeData& data, uint32_t current, std::chrono::steady_clock::time_point now) {
    uint32_t owner = 0;
    if (data.game_thread.compare_exchange_strong(owner, current, std::memory_order_acq_rel)) {
        return true;
    }
    if (owner == current) return true;
    const int64_t now_ms = std::chrono::duration_cast<std::chrono::milliseconds>(now.time_since_epoch()).count();
    if (now_ms - data.owner_checked_ms.load(std::memory_order_relaxed) < kOwnerCheckInterval.count()) return false;
    data.owner_checked_ms.store(now_ms, std::memory_order_relaxed);
    if (ThreadAlive(owner) || !data.game_thread.compare_exchange_strong(owner, current, std::memory_order_acq_rel)) {
        return false;
    }
    std::fprintf(stderr, "Cheats: game thread %u exited; thread %u ticks the runtime now\n", owner, current);
    return true;
}

// Why one cheat is not offered; nullptr when it is.
const char* CheatReasonLocked(const RuntimeData& data, Cheat cheat) {
    if ((data.supported.load(std::memory_order_relaxed) & Bit(cheat)) != 0) return nullptr;
    const auto availability = static_cast<cheats::Availability>(data.availability.load(std::memory_order_relaxed));
    if (availability != cheats::Availability::Partial && availability != cheats::Availability::TreeNotReady &&
        availability != cheats::Availability::Ready) {
        return cheats::AvailabilityName(availability);
    }
    cheats::HookFeature feature{};
    if (cheats::HookFeatureOf(cheat, &feature) && data.hook_problem[static_cast<size_t>(feature)] != cheats::HookProblem::None) {
        return cheats::HookProblemText(data.hook_problem[static_cast<size_t>(feature)]);
    }
    if (cheat == Cheat::CoinMultiplier) return "unavailable in the current game state";
    return "parameter tree not ready";
}

// "Unavailable: Infinite Air Jumps, No Clip (stub allocation failed); Jump Height (parameter tree not ready)."
void GroupedReasonsLocked(const RuntimeData& data, char* out, size_t size) {
    std::array<const char*, kCheatCount> reasons{};
    for (size_t row = 0; row < kCheatCount; ++row) reasons[row] = CheatReasonLocked(data, CheatAtRow(row));
    size_t used = static_cast<size_t>(std::snprintf(out, size, "Unavailable:"));
    std::array<bool, kCheatCount> done{};
    bool first_group = true;
    for (size_t row = 0; row < kCheatCount && used < size; ++row) {
        if (reasons[row] == nullptr || done[row]) continue;
        bool first = true;
        for (size_t other = row; other < kCheatCount && used < size; ++other) {
            if (reasons[other] == nullptr || done[other] || std::strcmp(reasons[other], reasons[row]) != 0) continue;
            done[other] = true;
            used += static_cast<size_t>(std::snprintf(out + used, size - used, "%s%s", first ? (first_group ? " " : "; ") : ", ",
                                                      Info(CheatAtRow(other)).label));
            first = false;
        }
        if (used < size) used += static_cast<size_t>(std::snprintf(out + used, size - used, " (%s)", reasons[row]));
        first_group = false;
    }
    if (used < size) std::snprintf(out + used, size - used, ".");
}

} // namespace

void Initialize() {
    RuntimeData& data = Data();
    std::lock_guard lock(data.mutex);
    InitializeLocked();
}

void UseImageForTesting(uintptr_t base) {
#if defined(_WIN32)
    g_image_override.store(base, std::memory_order_relaxed);
#else
    (void) base;
#endif
}

void UseHostArena(HostDonate donate, void* user) {
    g_host_user.store(user, std::memory_order_release);
    g_host_donate.store(donate, std::memory_order_release);
}

void UseArenaQueryForTesting(bool (*next_used)(uintptr_t address, uintptr_t* start, uintptr_t* end)) {
    g_arena_query.store(next_used, std::memory_order_release);
}

// Runs on one guest thread that submits GPU work. Every write is a validated, aligned scalar store
// (or a CAS for coins) to a node resolved moments before, so other game threads never see a torn
// value and nothing is written to an object that is not provably live.
void GameThreadTick() {
    RuntimeData& data = Data();
    const auto now = std::chrono::steady_clock::now();
    if (!OwnsThread(data, CurrentThreadId(), now)) return;

    const bool pending = data.pending_apply.load(std::memory_order_relaxed) || data.stopping.load(std::memory_order_relaxed);
    if (!pending && now < data.next_tick) return;
    data.next_tick = now + kTickInterval;

    std::lock_guard lock(data.mutex);
    if (data.stopped) return;
    InitializeLocked();
    if (++data.tick == 1) std::fprintf(stderr, "Cheats: first game tick on thread %u\n", data.game_thread.load(std::memory_order_relaxed));
    g_hooks.tick.store(data.tick, std::memory_order_relaxed);
    if (data.stopping.load(std::memory_order_relaxed)) {
        data.stopped = true;
        RestoreLocked();
        SetAvailability(cheats::Availability::Stopped, "");
        return;
    }
    const bool refreshed = data.tick % kRefreshEveryTicks == 1 || !RootsCurrent();
    if (refreshed) RefreshLocked();
    const uint64_t every = AnyCheatOn() ? kApplyEveryTicks : kIdleApplyEveryTicks;
    if (data.pending_apply.exchange(false, std::memory_order_relaxed) || refreshed || data.tick % every == 0) {
        ApplyLocked();
    }
    CoinTickLocked();
}

// The host thread that shuts the bridge down does not own the game objects; the restore runs
// on the next game tick, if there is one.
void Shutdown() {
    Data().stopping.store(true, std::memory_order_relaxed);
}

bool Usable(Cheat cheat) {
    return (Data().supported.load(std::memory_order_relaxed) & Bit(cheat)) != 0;
}

int MenuValue(Cheat cheat) {
    RuntimeData& data = Data();
    std::lock_guard lock(data.mutex);
    return EffectiveLocked(cheat);
}

int Change(Cheat cheat, int direction) {
    RuntimeData& data = Data();
    std::lock_guard lock(data.mutex);
    InitializeLocked();
    if (!Usable(cheat)) return EffectiveLocked(cheat);
    const int saved = data.saved[Index(cheat)];
    data.session.Change(cheat, saved, direction);
    data.pending_apply.store(true, std::memory_order_relaxed);
    const int value = EffectiveLocked(cheat);
    return value;
}

void ResetAll() {
    RuntimeData& data = Data();
    std::lock_guard lock(data.mutex);
    InitializeLocked();
    for (size_t i = 0; i < kCheatCount; ++i) {
        const Cheat cheat = static_cast<Cheat>(i);
        data.session.Set(cheat, data.saved[i], OffValue(cheat));
    }
    data.pending_apply.store(true, std::memory_order_relaxed);
}

uint32_t SupportedMask() {
    return Data().supported.load(std::memory_order_relaxed);
}

const char* ValueText(Cheat cheat) {
    if (!Usable(cheat)) return kUnavailable;
    return Label(cheat, MenuValue(cheat));
}

cheats::Availability Status() {
    return static_cast<cheats::Availability>(Data().availability.load(std::memory_order_relaxed));
}

void CheatStatusLine(Cheat cheat, char* out, size_t size) {
    RuntimeData& data = Data();
    std::lock_guard lock(data.mutex);
    const char* reason = CheatReasonLocked(data, cheat);
    if (reason == nullptr) {
        out[0] = '\0';
        return;
    }
    std::snprintf(out, size, "%s: %s.", Info(cheat).label, reason);
}

void StatusLine(char* out, size_t size) {
    RuntimeData& data = Data();
    std::lock_guard lock(data.mutex);
    const cheats::Availability availability = Status();
    const char* detail = data.detail;
    switch (availability) {
    case cheats::Availability::Ready:
        std::snprintf(out, size, "Every cheat is available.");
        break;
    case cheats::Availability::TreeNotReady:
    case cheats::Availability::Partial:
        GroupedReasonsLocked(data, out, size);
        break;
    case cheats::Availability::UnsupportedBuild:
        std::snprintf(out, size, "Unsupported game build (%s). Cheats stay Off.", detail);
        break;
    case cheats::Availability::ExecutableRejected:
        std::snprintf(out, size, "Executable verification failed: %s. Cheats stay Off.", detail);
        break;
    case cheats::Availability::UnsupportedPlatform:
        std::snprintf(out, size, "Unsupported platform: cheats are verified only for the Windows executable.");
        break;
    case cheats::Availability::NotStarted:
        std::snprintf(out, size, "Runtime initialization failed: the game has not ticked the cheat runtime yet.");
        break;
    case cheats::Availability::Stopped:
        std::snprintf(out, size, "Runtime stopped. Cheats stay Off.");
        break;
    }
}

bool CoinCounterFound() {
    return Data().coin_found.load(std::memory_order_relaxed);
}

uint32_t HookFeatures() {
    RuntimeData& data = Data();
    std::lock_guard lock(data.mutex);
    return data.hook_features;
}

uint32_t GameThread() {
    return Data().game_thread.load(std::memory_order_relaxed);
}

bool Stopped() {
    RuntimeData& data = Data();
    std::lock_guard lock(data.mutex);
    return data.stopped;
}

} // namespace astro::cheats::runtime
