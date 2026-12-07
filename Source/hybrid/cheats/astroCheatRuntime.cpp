#include "astroCheatRuntime.h"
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
#include <psapi.h>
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
using Clock = std::chrono::steady_clock;

#if defined(_WIN32)
constexpr char kPlatform[] = "windows";
#elif defined(__linux__)
constexpr char kPlatform[] = "linux";
#else
constexpr char kPlatform[] = "other";
#endif

struct CounterSet {
    std::atomic<uint64_t> ticks{0};
    std::atomic<uint64_t> discoveries{0};
    std::atomic<uint64_t> memory_queries{0};
    std::atomic<uint64_t> guest_reads{0};
    std::atomic<uint64_t> guest_writes{0};
    std::atomic<uint64_t> restores{0};
};
CounterSet g_counters;

void Count(std::atomic<uint64_t>& counter) {
    counter.fetch_add(1, std::memory_order_relaxed);
}

int64_t NowMs(Clock::time_point now) {
    return std::chrono::duration_cast<std::chrono::milliseconds>(now.time_since_epoch()).count();
}

#if defined(_WIN32)

constexpr uintptr_t kPageSize = 0x1000;

struct QueriedRegion {
    uintptr_t begin = 0;
    uintptr_t end = 0;
    bool readable = false;
    bool writable = false;
};

// Answers are reused only within one tick of the thread that asked: a tick reads many fields of a few
// pages, and a page's protection can change between ticks.
struct QueryCache {
    std::array<QueriedRegion, 8> regions{};
    size_t count = 0;
    size_t next = 0;
    bool active = false;
};
thread_local QueryCache t_query_cache;

class QueryCacheScope {
public:
    QueryCacheScope() {
        t_query_cache.count = 0;
        t_query_cache.next = 0;
        t_query_cache.active = true;
    }
    ~QueryCacheScope() {
        t_query_cache.active = false;
        t_query_cache.count = 0;
    }
    QueryCacheScope(const QueryCacheScope&) = delete;
    QueryCacheScope& operator=(const QueryCacheScope&) = delete;
};

bool QueryRegion(uintptr_t address, QueriedRegion* region) {
    QueryCache& cache = t_query_cache;
    if (cache.active) {
        for (size_t i = 0; i < cache.count; ++i) {
            if (address >= cache.regions[i].begin && address < cache.regions[i].end) {
                *region = cache.regions[i];
                return true;
            }
        }
    }
    Count(g_counters.memory_queries);
    QueriedRegion found;
    DWORD protection = 0;
    // VirtualQuery sizes the whole region page by page, milliseconds on the guest heap. A resident page
    // reports its own protection; any other one (NOACCESS, guard, paged out) asks VirtualQuery.
    PSAPI_WORKING_SET_EX_INFORMATION page{};
    page.VirtualAddress = reinterpret_cast<PVOID>(address & ~uintptr_t{kPageSize - 1});
    if (K32QueryWorkingSetEx(GetCurrentProcess(), &page, sizeof(page)) && page.VirtualAttributes.Valid != 0 &&
        page.VirtualAttributes.Bad == 0) {
        found.begin = reinterpret_cast<uintptr_t>(page.VirtualAddress);
        found.end = found.begin + kPageSize;
        protection = static_cast<DWORD>(page.VirtualAttributes.Win32Protection);
    } else {
        MEMORY_BASIC_INFORMATION info;
        if (VirtualQuery(reinterpret_cast<LPCVOID>(address), &info, sizeof(info)) == 0) return false;
        found.begin = reinterpret_cast<uintptr_t>(info.BaseAddress);
        found.end = found.begin + info.RegionSize;
        protection = info.State == MEM_COMMIT ? info.Protect : PAGE_NOACCESS;
    }
    found.readable = protection != 0 && (protection & (PAGE_NOACCESS | PAGE_GUARD)) == 0;
    const DWORD protect = protection & 0xffu;
    found.writable = found.readable && (protect == PAGE_READWRITE || protect == PAGE_WRITECOPY ||
                                        protect == PAGE_EXECUTE_READWRITE || protect == PAGE_EXECUTE_WRITECOPY);
    if (cache.active) {
        cache.regions[cache.next] = found;
        cache.next = (cache.next + 1) % cache.regions.size();
        cache.count = (std::min)(cache.count + 1, cache.regions.size());
    }
    *region = found;
    return true;
}

bool RangeAllowed(uintptr_t address, size_t size, bool write) {
    size_t left = size;
    uintptr_t cursor = address;
    while (left != 0) {
        QueriedRegion region;
        if (!QueryRegion(cursor, &region)) return false;
        if (!(write ? region.writable : region.readable)) return false;
        if (cursor < region.begin || cursor >= region.end) return false;
        const size_t chunk = static_cast<size_t>(std::min<uintptr_t>(left, region.end - cursor));
        cursor += chunk;
        left -= chunk;
    }
    return true;
}

bool MemoryReadable(void*, uintptr_t address, size_t size) {
    Count(g_counters.guest_reads);
    return RangeAllowed(address, size, false);
}

bool MemoryWritable(void*, uintptr_t address, size_t size) {
    return RangeAllowed(address, size, true);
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
    bool amdstub = false;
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
        if (std::memcmp(headers[i].Name, ".amdstub", 8) == 0) layout->amdstub = true;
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

struct QueryCacheScope {
    QueryCacheScope() {}
};

struct MapRange {
    uintptr_t begin;
    uintptr_t end;
    bool readable;
    bool writable;
};

std::mutex g_maps_mutex;
std::vector<MapRange> g_maps;

void RefreshMaps() {
    Count(g_counters.memory_queries);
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
    Count(g_counters.guest_reads);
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
    bool amdstub = false;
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

struct QueryCacheScope {
    QueryCacheScope() {}
};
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
// The submit NIDs run several times per frame; upkeep needs far less.
constexpr auto kTickInterval = std::chrono::milliseconds(10);
// Coins are polled every tick so pickups stay distinct; the parameters are re-applied less often.
constexpr auto kApplyInterval = std::chrono::milliseconds(30);
constexpr auto kOwnerCheckInterval = std::chrono::milliseconds(250);
constexpr auto kMenuRefreshInterval = std::chrono::milliseconds(500);
constexpr auto kMenuQuiet = std::chrono::milliseconds(1000);
constexpr auto kRetryFirst = std::chrono::milliseconds(250);
constexpr auto kRetryLongest = std::chrono::milliseconds(2000);

constexpr uint32_t kParamCheats =
    cheats::Bit(Cheat::JumpHeight) | cheats::Bit(Cheat::InfiniteGlide) | cheats::Bit(Cheat::InfiniteHealth) |
    cheats::Bit(Cheat::MovementSpeed);
constexpr uint32_t kAllCheats = (uint32_t{1} << kCheatCount) - 1u;

// What the next game tick must do. Producers set event bits with fetch_or and the tick takes them with
// fetch_and, so a request made while a tick runs is kept for the next one. kWorkUpkeep is a level only
// the tick sets, while a cheat is chosen or a written value still needs its restore.
enum : uint32_t {
    kWorkStart = 1u << 0,
    kWorkApply = 1u << 1,
    kWorkEvaluate = 1u << 2,
    kWorkMenu = 1u << 3,
    kWorkStop = 1u << 4,
    kWorkUpkeep = 1u << 8,
};
constexpr uint32_t kWorkEvents = kWorkStart | kWorkApply | kWorkEvaluate | kWorkMenu | kWorkStop;

// Read by every guest submit; zero means there is nothing to do.
std::atomic<uint32_t> g_work{kWorkStart};

// One tweakable value of the game's parameter tree and what is known about it.
struct ParamSlot {
    const char* name = "";
    ParamKind kind = ParamKind::Float;
    uint32_t hash = 0;
    uintptr_t node = 0;
    uintptr_t address = 0;
    float original_float = 0.0f;
    float written_float = 0.0f;
    int32_t original_bool = 0;
    int32_t written_bool = 0;
    bool captured = false;
    bool applied = false;

    bool IsFloat() const { return kind == ParamKind::Float; }

    bool ReadValue(uintptr_t at, float* number, int32_t* flag) const {
        return IsFloat() ? cheats::ReadParamFloat(g_memory, at, number) : cheats::ReadParamBool(g_memory, at, flag);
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
        Count(g_counters.restores);
        if (StillAt()) {
            if (IsFloat()) {
                float value = 0.0f;
                if (cheats::ReadParamFloat(g_memory, address, &value) && value == written_float &&
                    cheats::WriteParamFloat(g_memory, address, original_float)) {
                    Count(g_counters.guest_writes);
                }
            } else {
                int32_t value = 0;
                if (cheats::ReadParamBool(g_memory, address, &value) && value == written_bool &&
                    cheats::WriteParamBool(g_memory, address, original_bool)) {
                    Count(g_counters.guest_writes);
                }
            }
        }
        applied = false;
    }

    // Re-reads the node's identity before trusting it again, so a node that was replaced in place is
    // dropped instead of written.
    bool Refresh(uintptr_t found_node) {
        node = found_node;
        if (found_node == 0) {
            Restore();
            Forget();
            return false;
        }
        uint32_t found_hash = 0;
        uint8_t found_kind = 0;
        if (!cheats::ReadParamField(g_memory, found_node + cheats::kParamHash, &found_hash) || found_hash != hash ||
            !cheats::ReadParamField(g_memory, found_node + cheats::kParamKind, &found_kind) ||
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
        int32_t flag = 0;
        if (!ReadValue(address, &number, &flag) || (IsFloat() && !PlausibleFloat(number))) {
            captured = false;
            applied = false;
            return false;
        }
        if (IsFloat()) {
            if (!captured || (applied && number != written_float)) original_float = number;
        } else if (!captured || (applied && flag != written_bool)) {
            original_bool = flag;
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
        if (current == value) {
            written_float = value;
            applied = true;
        } else if (cheats::WriteParamFloat(g_memory, address, value)) {
            Count(g_counters.guest_writes);
            written_float = value;
            applied = true;
        }
    }

    void ApplyBool(int32_t value) {
        if (!captured || !StillAt()) return;
        float unused = 0.0f;
        int32_t current = 0;
        if (!ReadValue(address, &unused, &current)) {
            applied = false;
            return;
        }
        if (applied && current != written_bool) original_bool = current;
        if (current == value) {
            written_bool = value;
            applied = true;
        } else if (cheats::WriteParamBool(g_memory, address, value)) {
            Count(g_counters.guest_writes);
            written_bool = value;
            applied = true;
        }
    }
};

enum class ImageState : uint8_t { Unknown, Verified, Rejected };

// Whether guest memory may be read at all: the platform, the game build and the executable decide.
enum class Gate : uint8_t { NotEvaluated, Open, Retry, Closed };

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
    std::atomic<bool> configured{false};
    bool stopped = false;
    Clock::time_point next_tick{};
    uint64_t tick = 0;

    Gate gate = Gate::NotEvaluated;
    Clock::time_point gate_retry_at{};
    uintptr_t image_base = 0;
    ImageState image = ImageState::Unknown;
    const char* image_problem = nullptr;
    Clock::time_point image_retry_at{};

    bool tree_checked = false;
    bool tree_stale = false;
    uintptr_t tree_base = 0;
    Clock::time_point discover_at{};
    Clock::duration discover_backoff = kRetryFirst;
    Clock::time_point apply_at{};
    Clock::time_point menu_seen{};
    Clock::time_point menu_refresh_at{};

    std::atomic<uint8_t> availability{static_cast<uint8_t>(cheats::Availability::NotStarted)};
    char detail[160] = {};
    uint32_t logged_mask = 0;

    RootState hero{"Hero", cheats::kHeroHash};
    RootState move{"Move", cheats::kMoveHash};
    RootState speed{"Speed", cheats::kSpeedHash};
    RootState jump{"Jump", cheats::kJumpHash};
    RootState hover{"Hover", cheats::kHoverHash};

    ParamSlot speed_base{"speed_base", ParamKind::Float, cheats::kBaseSpeedHash};
    ParamSlot speed_max{"speed_max", ParamKind::Float, cheats::kMaxSpeedHash};
    ParamSlot jump_min{"jump_min", ParamKind::Float, cheats::kHeightMinHash};
    ParamSlot jump_max{"jump_max", ParamKind::Float, cheats::kHeightMaxHash};
    ParamSlot jump_max_speed_y{"jump_max_speed_y", ParamKind::Float, cheats::kMaxSpeedYHash};
    ParamSlot hover_duration{"hover_duration", ParamKind::Float, cheats::kMaxDurationHash};
    ParamSlot hover_continuous{"hover_continuous", ParamKind::Bool, cheats::kContinuousHash};
    ParamSlot invincible{"invincible", ParamKind::Bool, cheats::kInvincibleHash};

    uintptr_t coin_counter = 0;
    int previous_total = 0;
    int previous_temp = 0;
    bool previous_valid = false;
};

RuntimeData& Data() {
    static RuntimeData data;
    return data;
}

std::array<ParamSlot*, 8> AllSlots(RuntimeData& data) {
    return {&data.speed_base, &data.speed_max, &data.jump_min, &data.jump_max, &data.jump_max_speed_y,
            &data.hover_duration, &data.hover_continuous, &data.invincible};
}

struct CheatSlots {
    std::array<ParamSlot*, 3> slots{};
    size_t count = 0;
};

CheatSlots SlotsOf(RuntimeData& data, Cheat cheat) {
    switch (cheat) {
    case Cheat::JumpHeight: return {{&data.jump_min, &data.jump_max, &data.jump_max_speed_y}, 3};
    case Cheat::InfiniteGlide: return {{&data.hover_duration, &data.hover_continuous}, 2};
    case Cheat::InfiniteHealth: return {{&data.invincible}, 1};
    case Cheat::MovementSpeed: return {{&data.speed_base, &data.speed_max}, 2};
    case Cheat::CoinMultiplier: break;
    }
    return {};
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

const char* ConversionText(const ImageLayout& layout) {
    return layout.amdstub ? "Intel conversion (.amdstub)" : "no Intel conversion (no .amdstub)";
}

bool ImageVerified(uintptr_t base, Clock::time_point now) {
    RuntimeData& data = Data();
    if (base == data.image_base && data.image != ImageState::Unknown) {
        return data.image == ImageState::Verified;
    }
    if (base == data.image_base && now < data.image_retry_at) return false;
    data.image_base = base;
    ImageLayout layout;
    const ImageVerdict verdict = VerifyImage(base, layout);
    data.image = verdict.state;
    char name[64] = {};
    ExecutableName(name, sizeof(name));
    if (verdict.state == ImageState::Verified) {
        std::fprintf(stderr, "Cheats: executable %s verified: SizeOfImage 0x%x, %zu sections, %s, %zu signatures\n", name,
                     layout.size_of_image, layout.count, ConversionText(layout), std::size(cheats::kImageChecks));
        data.image_problem = nullptr;
        return true;
    }
    data.image_retry_at = now + kRetryFirst;
    char detail[sizeof(data.detail)] = {};
    std::snprintf(detail, sizeof(detail), "%s (%s)", verdict.reason, verdict.item);
    if (data.image_problem != verdict.item) {
        std::fprintf(stderr, "Cheats: executable %s %s: %s, SizeOfImage 0x%x, %zu sections, %s\n", name,
                     verdict.state == ImageState::Unknown ? "not readable yet" : "rejected", detail,
                     layout.size_of_image, layout.count, ConversionText(layout));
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

void LoseCoinCounter(RuntimeData& data) {
    data.coin_counter = 0;
    data.previous_valid = false;
    data.coin_found.store(false, std::memory_order_relaxed);
}

// The GameManager global is re-pointed by every level's update, so the counter is followed through it
// on each use instead of being treated as a root of the parameter tree.
void ProbeCoinCounter(uintptr_t base) {
    RuntimeData& data = Data();
    const uintptr_t manager = Global(base, cheats::kGameManagerRva);
    uintptr_t counter = 0;
    if (manager == 0 || !ReadU64(manager + kCoinCounterOffset, &counter) || counter == 0) {
        LoseCoinCounter(data);
        return;
    }
    const bool shape = (counter & 3u) == 0 && MemoryWritable(nullptr, counter, 8);
    int32_t total = 0;
    int32_t temp = 0;
    if (!shape || !CoinLoad(counter, &total) || !CoinLoad(counter + 4, &temp) || total < 0 ||
        total > cheats::kCoinCap || temp < 0 || temp > cheats::kCoinCap) {
        LoseCoinCounter(data);
        return;
    }
    if (data.coin_counter != counter) {
        data.coin_counter = counter;
        data.previous_valid = false;
    }
    data.coin_found.store(true, std::memory_order_relaxed);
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
    for (ParamSlot* slot : AllSlots(data)) {
        slot->Restore();
        slot->Forget();
        slot->node = 0;
    }
    LoseCoinCounter(data);
    data.supported.store(0, std::memory_order_relaxed);
    data.tree_checked = false;
}

uint32_t ResolvedMask(RuntimeData& data);

// Names what is not usable yet, e.g. "Hero not built, Invincibility value not found".
void DescribeTree(RuntimeData& data, char* out, size_t size) {
    size_t used = 0;
    out[0] = '\0';
    const auto add = [&](const char* first, const char* second) {
        if (used >= size) return;
        used += static_cast<size_t>(std::snprintf(out + used, size - used, "%s%s %s", used != 0 ? ", " : "", first, second));
    };
    bool roots_ok = true;
    for (const RootState* root : {&data.hero, &data.move, &data.speed, &data.jump, &data.hover}) {
        if (root->Ok()) continue;
        roots_ok = false;
        add(root->name, root->problem);
    }
    if (!data.coin_found.load(std::memory_order_relaxed)) add("coin counter", "missing");
    if (!roots_ok) return;
    const uint32_t mask = ResolvedMask(data);
    for (size_t i = 0; i < kCheatCount; ++i) {
        const Cheat cheat = static_cast<Cheat>(i);
        if ((kParamCheats & Bit(cheat)) != 0 && (mask & Bit(cheat)) == 0) add(Info(cheat).label, "value not found");
    }
}

uint32_t ResolvedMask(RuntimeData& data) {
    uint32_t mask = 0;
    if (data.speed_base.captured && data.speed_max.captured) mask |= cheats::Bit(Cheat::MovementSpeed);
    if (data.jump_min.captured && data.jump_max.captured) mask |= cheats::Bit(Cheat::JumpHeight);
    if (data.hover_duration.captured) mask |= cheats::Bit(Cheat::InfiniteGlide);
    if (data.invincible.captured) mask |= cheats::Bit(Cheat::InfiniteHealth);
    if (data.coin_found.load(std::memory_order_relaxed)) mask |= cheats::Bit(Cheat::CoinMultiplier);
    return mask;
}

void PublishLocked(RuntimeData& data, bool force) {
    const uint32_t mask = ResolvedMask(data);
    if (!force && mask == data.supported.load(std::memory_order_relaxed)) return;
    data.supported.store(mask, std::memory_order_relaxed);
    char tree[sizeof(data.detail)] = {};
    if (mask != kAllCheats) DescribeTree(data, tree, sizeof(tree));
    SetAvailability(cheats::AvailabilityFor(mask), tree);
}

Gate EvaluateGateLocked(Clock::time_point now, bool discovering) {
    RuntimeData& data = Data();
    const uintptr_t base = ModuleBase();
    // Only the Windows PE produced by the relinker is verified; the Linux ELF layout is not.
    if (base == 0) {
        ClearRoots(data);
        SetAvailability(cheats::Availability::UnsupportedPlatform, "");
        return Gate::Closed;
    }
    if (EnvBuildUnsupported()) {
        ClearRoots(data);
        char build[64] = {};
        std::snprintf(build, sizeof(build), "%s %s", std::getenv("ASTROHYBRID_GAME_TITLE_ID"),
                      std::getenv("ASTROHYBRID_GAME_VERSION"));
        SetAvailability(cheats::Availability::UnsupportedBuild, build);
        return Gate::Closed;
    }
    if (!ImageVerified(base, now)) {
        ClearRoots(data);
        return data.image == ImageState::Unknown ? Gate::Retry : Gate::Closed;
    }
    if (base != data.tree_base) {
        ClearRoots(data);
        data.tree_base = base;
    }
    if (!data.tree_checked && !discovering) {
        data.supported.store(0, std::memory_order_relaxed);
        SetAvailability(cheats::Availability::NotChecked, "idle until a cheat is on or F10 opens");
    }
    return Gate::Open;
}

// Walks the whole tree, so it runs only when a root moves or a slot is still missing, never on a timer.
void DiscoverLocked(uintptr_t base) {
    RuntimeData& data = Data();
    Count(g_counters.discoveries);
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

    ProbeCoinCounter(base);
    data.tree_checked = true;
    data.tree_stale = false;
    PublishLocked(data, true);
}

// True while every root the slots were resolved from is the one the game still holds. These globals are
// function-local statics of the game, so they change only when a block is built or torn down.
bool RootsCurrent(uintptr_t base) {
    const RuntimeData& data = Data();
    return Global(base, cheats::kHeroRva) == data.hero.address &&
           Global(base, cheats::kHeroMoveRva) == data.move.address &&
           Global(base, cheats::kHeroSpeedRva) == data.speed.address &&
           Global(base, cheats::kHeroJumpRva) == data.jump.address &&
           Global(base, cheats::kHoverRva) == data.hover.address;
}

int EffectiveValue(Cheat cheat) {
    RuntimeData& data = Data();
    return cheats::GatedValue(cheat, data.session.Effective(cheat, data.saved[cheats::Index(cheat)]), false,
                              data.supported.load(std::memory_order_relaxed));
}

// The cheats the player chose, before the availability gate: a cheat waiting for its block counts.
uint32_t RequestedMask(RuntimeData& data) {
    uint32_t mask = 0;
    for (size_t i = 0; i < kCheatCount; ++i) {
        const Cheat cheat = static_cast<Cheat>(i);
        if (!IsOff(cheat, data.session.Effective(cheat, data.saved[i]))) mask |= Bit(cheat);
    }
    return mask;
}

// The cheats with a value the game still holds from us, which must be put back.
uint32_t AppliedMask(RuntimeData& data) {
    uint32_t mask = 0;
    for (size_t i = 0; i < kCheatCount; ++i) {
        const CheatSlots group = SlotsOf(data, static_cast<Cheat>(i));
        for (size_t s = 0; s < group.count; ++s) {
            if (group.slots[s]->applied) mask |= Bit(static_cast<Cheat>(i));
        }
    }
    return mask;
}

void ApplyScaled(ParamSlot& slot, bool on, float scale) {
    if (on) {
        slot.ApplyFloat(slot.original_float * scale);
    } else {
        slot.Restore();
    }
}

// Every slot is resolved again right before it is written: a node is only touched while the game still
// reads it through the same effective address. Only the cheats in `wanted` are read at all.
void ApplyLocked(uint32_t wanted) {
    RuntimeData& data = Data();
    for (size_t i = 0; i < kCheatCount; ++i) {
        if ((wanted & Bit(static_cast<Cheat>(i))) == 0) continue;
        const CheatSlots group = SlotsOf(data, static_cast<Cheat>(i));
        for (size_t s = 0; s < group.count; ++s) {
            ParamSlot& slot = *group.slots[s];
            if (slot.node != 0 && !slot.Refresh(slot.node)) data.tree_stale = true;
        }
    }
    PublishLocked(data, false);

    if ((wanted & Bit(Cheat::JumpHeight)) != 0) {
        const int jump = EffectiveValue(Cheat::JumpHeight);
        const float height_scale = jump == 0 ? 1.0f : cheats::SpeedMultiplier(jump);
        const float speed_y_scale = jump == 0 ? 1.0f : cheats::JumpVelocityScale(jump);
        ApplyScaled(data.jump_min, jump != 0, height_scale);
        ApplyScaled(data.jump_max, jump != 0, height_scale);
        ApplyScaled(data.jump_max_speed_y, jump != 0, speed_y_scale);
    }
    if ((wanted & Bit(Cheat::MovementSpeed)) != 0) {
        const int speed = EffectiveValue(Cheat::MovementSpeed);
        const float speed_scale = speed == 0 ? 1.0f : cheats::SpeedMultiplier(speed);
        ApplyScaled(data.speed_base, speed != 0, speed_scale);
        ApplyScaled(data.speed_max, speed != 0, speed_scale);
    }
    if ((wanted & Bit(Cheat::InfiniteGlide)) != 0) {
        if (EffectiveValue(Cheat::InfiniteGlide) != 0) {
            data.hover_duration.ApplyFloat(kInfiniteHoverSeconds);
            data.hover_continuous.ApplyBool(1);
        } else {
            data.hover_duration.Restore();
            data.hover_continuous.Restore();
        }
    }
    if ((wanted & Bit(Cheat::InfiniteHealth)) != 0) {
        if (EffectiveValue(Cheat::InfiniteHealth) != 0) {
            data.invincible.ApplyBool(1);
        } else {
            data.invincible.Restore();
        }
    }
}

// Re-reads the identity of every resolved slot for the menu, without walking the tree.
void ValidateLocked() {
    RuntimeData& data = Data();
    for (ParamSlot* slot : AllSlots(data)) {
        if (slot->node != 0 && !slot->Refresh(slot->node)) data.tree_stale = true;
    }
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
        const int multiplier = EffectiveValue(Cheat::CoinMultiplier);
        const int extra = cheats::ExtraPendingCoins(total, temp, delta, multiplier);
        if (extra > 0) {
            std::atomic_ref<int32_t> temp_ref(*reinterpret_cast<int32_t*>(data.coin_counter + 4));
            int32_t expected = temp;
            if (!temp_ref.compare_exchange_strong(expected, temp + extra, std::memory_order_relaxed)) {
                data.previous_valid = false;
                return;
            }
            Count(g_counters.guest_writes);
            temp += extra;
        }
    }
    data.previous_total = total;
    data.previous_temp = temp;
    data.previous_valid = true;
}

void RestoreLocked() {
    RuntimeData& data = Data();
    for (ParamSlot* slot : AllSlots(data)) slot->Restore();
    data.previous_valid = false;
    data.supported.store(0, std::memory_order_relaxed);
}

void InitializeLocked() {
    RuntimeData& data = Data();
    if (data.configured.load(std::memory_order_relaxed)) return;
    for (size_t i = 0; i < kCheatCount; ++i) {
        const Cheat cheat = static_cast<Cheat>(i);
        const char* value = Env(cheat);
        data.saved[i] = value == nullptr ? OffValue(cheat) : ValueFromSaved(cheat, value);
    }
    data.configured.store(true, std::memory_order_release);
    const char* title = std::getenv("ASTROHYBRID_GAME_TITLE_ID");
    const char* version = std::getenv("ASTROHYBRID_GAME_VERSION");
    std::fprintf(stderr, "Cheats: runtime %s, game %s %s, platform %s\n", kRuntimeId, title != nullptr ? title : "unknown",
                 version != nullptr ? version : "unknown", kPlatform);
}

// The thread that serializes every access. It only changes when the owner has exited, which proves
// it can no longer be inside a write.
bool OwnsThread(RuntimeData& data, uint32_t current, Clock::time_point now) {
    uint32_t owner = 0;
    if (data.game_thread.compare_exchange_strong(owner, current, std::memory_order_acq_rel)) {
        return true;
    }
    if (owner == current) return true;
    const int64_t now_ms = NowMs(now);
    if (now_ms - data.owner_checked_ms.load(std::memory_order_relaxed) < kOwnerCheckInterval.count()) return false;
    data.owner_checked_ms.store(now_ms, std::memory_order_relaxed);
    if (ThreadAlive(owner) || !data.game_thread.compare_exchange_strong(owner, current, std::memory_order_acq_rel)) {
        return false;
    }
    std::fprintf(stderr, "Cheats: game thread %u exited; thread %u ticks the runtime now\n", owner, current);
    return true;
}

void SetUpkeep(bool on) {
    if (on) {
        g_work.fetch_or(kWorkUpkeep, std::memory_order_release);
    } else {
        g_work.fetch_and(~kWorkUpkeep, std::memory_order_release);
    }
}

void TickLocked(uint32_t events, Clock::time_point now) {
    RuntimeData& data = Data();
    if (data.stopped) {
        SetUpkeep(false);
        return;
    }
    InitializeLocked();
    Count(g_counters.ticks);
    if (++data.tick == 1) std::fprintf(stderr, "Cheats: first game tick on thread %u\n", data.game_thread.load(std::memory_order_relaxed));
    if ((events & kWorkStop) != 0) {
        data.stopped = true;
        RestoreLocked();
        SetAvailability(cheats::Availability::Stopped, "");
        SetUpkeep(false);
        return;
    }

    bool menu_refresh = false;
    if ((events & kWorkMenu) != 0) {
        menu_refresh = now - data.menu_seen > kMenuQuiet || now >= data.menu_refresh_at;
        data.menu_seen = now;
        if (menu_refresh) data.menu_refresh_at = now + kMenuRefreshInterval;
    }
    const uint32_t requested = RequestedMask(data);
    const uint32_t applied = AppliedMask(data);
    const bool consumer = menu_refresh || requested != 0 || applied != 0;

    const bool evaluate = (events & (kWorkStart | kWorkEvaluate)) != 0 || menu_refresh ||
                          data.gate == Gate::NotEvaluated || (data.gate == Gate::Retry && consumer && now >= data.gate_retry_at);
    if (evaluate) {
        data.gate = EvaluateGateLocked(now, consumer);
        if (data.gate == Gate::Retry) data.gate_retry_at = now + kRetryFirst;
    }
    if (data.gate != Gate::Open) {
        SetUpkeep(data.gate == Gate::Retry && requested != 0);
        return;
    }
    if (!consumer) {
        SetUpkeep(false);
        return;
    }

    const uintptr_t base = data.tree_base;
    const uint32_t params = (requested & kParamCheats) | applied;
    const uint32_t missing = (requested & kParamCheats) & ~ResolvedMask(data);
    const bool apply_due = params != 0 && ((events & kWorkApply) != 0 || evaluate || now >= data.apply_at);
    const char* reason = nullptr;
    if (!data.tree_checked) {
        reason = "first check";
    } else if ((menu_refresh || apply_due) && !RootsCurrent(base)) {
        reason = "root changed";
        data.discover_backoff = kRetryFirst;
    } else if (menu_refresh && (data.tree_stale || (ResolvedMask(data) & kParamCheats) != kParamCheats)) {
        reason = "menu";
    } else if ((data.tree_stale || missing != 0) && apply_due && now >= data.discover_at) {
        reason = "retry";
        data.discover_at = now + data.discover_backoff;
        data.discover_backoff = std::min<Clock::duration>(data.discover_backoff * 2, kRetryLongest);
    }
    if (reason != nullptr) {
        DiscoverLocked(base);
        if (((requested & kParamCheats) & ~ResolvedMask(data)) == 0) data.discover_backoff = kRetryFirst;
    } else if (menu_refresh) {
        ValidateLocked();
    }

    if (params != 0 && (apply_due || reason != nullptr)) {
        data.apply_at = now + kApplyInterval;
        ApplyLocked(params);
    }
    if (menu_refresh || (requested & Bit(Cheat::CoinMultiplier)) != 0) {
        if (reason == nullptr) ProbeCoinCounter(base);
        PublishLocked(data, menu_refresh && reason == nullptr);
        if (EffectiveValue(Cheat::CoinMultiplier) != OffValue(Cheat::CoinMultiplier)) {
            CoinTickLocked();
        } else {
            data.previous_valid = false;
        }
    }
    SetUpkeep(requested != 0 || AppliedMask(data) != 0);
}

void TickSlow() {
    RuntimeData& data = Data();
    const auto now = Clock::now();
    if (!OwnsThread(data, CurrentThreadId(), now)) return;
    if ((g_work.load(std::memory_order_acquire) & kWorkEvents) == 0 && now < data.next_tick) return;
    data.next_tick = now + kTickInterval;

    std::lock_guard lock(data.mutex);
    QueryCacheScope cache;
    const uint32_t events = g_work.fetch_and(~kWorkEvents, std::memory_order_acq_rel) & kWorkEvents;
    TickLocked(events, now);
}

} // namespace

void Initialize() {
    RuntimeData& data = Data();
    // The presenter calls this every frame; the game thread may hold the mutex during a tick.
    if (data.configured.load(std::memory_order_acquire)) return;
    std::lock_guard lock(data.mutex);
    InitializeLocked();
}

void UseImageForTesting(uintptr_t base) {
#if defined(_WIN32)
    g_image_override.store(base, std::memory_order_relaxed);
#else
    (void) base;
#endif
    RuntimeData& data = Data();
    std::lock_guard lock(data.mutex);
    g_work.fetch_or(kWorkEvaluate, std::memory_order_release);
}

// Runs on the guest threads that submit GPU work, several times per frame. With no work pending it is
// one atomic load; otherwise one submitting thread serializes every access. Every write is a validated,
// aligned scalar store (or a CAS for coins) to a node resolved moments before, so other game threads
// never see a torn value and nothing is written to an object that is not provably live.
void GameThreadTick() {
    if (g_work.load(std::memory_order_acquire) == 0) return;
    TickSlow();
}

// The host thread that shuts the bridge down does not own the game objects; the restore runs
// on the next game tick, if there is one.
void Shutdown() {
    g_work.fetch_or(kWorkStop, std::memory_order_release);
}

void MenuShown() {
    if ((g_work.load(std::memory_order_relaxed) & kWorkMenu) == 0) g_work.fetch_or(kWorkMenu, std::memory_order_release);
}

bool Usable(Cheat cheat) {
    return (Data().supported.load(std::memory_order_relaxed) & Bit(cheat)) != 0;
}

// The open menu asks for every row each frame. The session and the mask are atomics and the saved
// values are fixed before `configured` is published, so the presenter never waits for a game tick.
int MenuValue(Cheat cheat) {
    if (!Data().configured.load(std::memory_order_acquire)) return OffValue(cheat);
    return EffectiveValue(cheat);
}

int Change(Cheat cheat, int direction) {
    RuntimeData& data = Data();
    std::lock_guard lock(data.mutex);
    InitializeLocked();
    if (!Usable(cheat)) return EffectiveValue(cheat);
    const int saved = data.saved[Index(cheat)];
    data.session.Change(cheat, saved, direction);
    g_work.fetch_or(kWorkApply, std::memory_order_release);
    return EffectiveValue(cheat);
}

void ResetAll() {
    RuntimeData& data = Data();
    std::lock_guard lock(data.mutex);
    InitializeLocked();
    for (size_t i = 0; i < kCheatCount; ++i) {
        const Cheat cheat = static_cast<Cheat>(i);
        data.session.Set(cheat, data.saved[i], OffValue(cheat));
    }
    g_work.fetch_or(kWorkApply, std::memory_order_release);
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

void StatusLine(char* out, size_t size) {
    if (size == 0) return;
    RuntimeData& data = Data();
    // Asked every frame by the presenter: while a tick holds the lock, the previous line is shown again.
    thread_local std::array<char, 192> previous{};
    std::unique_lock lock(data.mutex, std::try_to_lock);
    if (!lock.owns_lock()) {
        std::snprintf(out, size, "%s", previous.data());
        return;
    }
    const char* detail = data.detail;
    switch (Status()) {
    case cheats::Availability::Ready:
        out[0] = '\0';
        break;
    case cheats::Availability::NotChecked:
        std::snprintf(out, size, "Checking which cheats this level offers...");
        break;
    case cheats::Availability::TreeNotReady:
    case cheats::Availability::Partial:
        std::snprintf(out, size, "Parameter tree not ready: the remaining cheats unlock in a level.");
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
    std::snprintf(previous.data(), previous.size(), "%s", out);
}

bool CoinCounterFound() {
    return Data().coin_found.load(std::memory_order_relaxed);
}

uint32_t GameThread() {
    return Data().game_thread.load(std::memory_order_relaxed);
}

bool Stopped() {
    RuntimeData& data = Data();
    std::lock_guard lock(data.mutex);
    return data.stopped;
}

WorkCounters Counters() {
    WorkCounters counters;
    counters.ticks = g_counters.ticks.load(std::memory_order_relaxed);
    counters.discoveries = g_counters.discoveries.load(std::memory_order_relaxed);
    counters.memory_queries = g_counters.memory_queries.load(std::memory_order_relaxed);
    counters.guest_reads = g_counters.guest_reads.load(std::memory_order_relaxed);
    counters.guest_writes = g_counters.guest_writes.load(std::memory_order_relaxed);
    counters.restores = g_counters.restores.load(std::memory_order_relaxed);
    return counters;
}

uint32_t PendingWork() {
    return g_work.load(std::memory_order_acquire);
}

} // namespace astro::cheats::runtime
