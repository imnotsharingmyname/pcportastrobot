// One-instruction detours. A site is one game instruction inside one aligned 16-byte block; while
// its cheat needs it, the instruction becomes a jump to a stub, and the original bytes come back
// afterwards. Each change is one locked 16-byte compare-and-swap, so a thread running the game's
// code sees either the original instruction or the jump, never a mix.
#pragma once

#include <array>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <mutex>

#if defined(_WIN32)
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#else
#include <cerrno>
#include <cstdio>
#include <sys/mman.h>
#include <sys/syscall.h>
#include <unistd.h>
#include <vector>
#endif

// The game's code is SysV even on Windows; the stub calls its handler the same way.
#define ASTRO_SYSV __attribute__((sysv_abi))

namespace astro::cheats::detour {

inline constexpr size_t kAtomicBlock = 16;
inline constexpr size_t kStubSize = 512;

struct Site {
    uint32_t rva = 0;
    uint8_t length = 0;          // bytes the jump replaces: exactly the instruction
    int8_t rip_displacement = -1;  // offset of a rel32 operand to move with the copy, -1 for none
    uint8_t relative_branch = 0;   // a call/jmp rel32 whose displacement starts at byte 1
    std::array<uint8_t, kAtomicBlock> original{};
    bool skip_returns = false;
};

// What a stub saves before it calls its handler, lowest address first. The handler may change any
// register; `skip` comes from its return value: nonzero skips the original instruction.
struct Context {
    uint64_t r15, r14, r13, r12, r11, r10, r9, r8, rdi, rsi, rbp, rbx, rdx, rcx, rax, rflags, skip;
};

// One saved ymm register; f[0..3] is the xmm part.
struct Vector {
    float f[8];
};

using Handler = int(ASTRO_SYSV*)(Context* context, Vector* vectors);

namespace internal {

struct Emit {
    uint8_t* at;
    uint8_t* end;

    void Bytes(const uint8_t* data, size_t size) {
        if (at != nullptr && static_cast<size_t>(end - at) >= size) {
            std::memcpy(at, data, size);
            at += size;
        } else {
            at = nullptr;
        }
    }

    template <typename... T>
    void Op(T... values) {
        const uint8_t data[] = {static_cast<uint8_t>(values)...};
        Bytes(data, sizeof(data));
    }

    void U32(uint32_t value) {
        const uint8_t data[4] = {static_cast<uint8_t>(value), static_cast<uint8_t>(value >> 8),
                                 static_cast<uint8_t>(value >> 16), static_cast<uint8_t>(value >> 24)};
        Bytes(data, 4);
    }
};

inline bool Rel32(const uint8_t* from_end, const uint8_t* to, int32_t* out) {
    const int64_t distance = static_cast<int64_t>(reinterpret_cast<intptr_t>(to) - reinterpret_cast<intptr_t>(from_end));
    if (distance < INT32_MIN || distance > INT32_MAX) return false;
    *out = static_cast<int32_t>(distance);
    return true;
}

inline bool Jmp(Emit& e, const uint8_t* target) {
    int32_t distance = 0;
    if (e.at == nullptr || !Rel32(e.at + 5, target, &distance)) return false;
    e.Op(0xe9);
    e.U32(static_cast<uint32_t>(distance));
    return e.at != nullptr;
}

// vmovdqu [rsp + i*32], ymm_i (or the load): the handler may clobber every vector register.
inline void Vectors(Emit& e, bool load) {
    for (int i = 0; i < 16; ++i) {
        e.Op(0xc5, i < 8 ? 0xfe : 0x7e, load ? 0x6f : 0x7f, 0x84 | ((i & 7) << 3), 0x24);
        e.U32(static_cast<uint32_t>(i * 32));
    }
}

} // namespace internal

// Writes the stub of `site` at `stub`, reached by a rel32 jump from the site and jumping back the same
// way. Returns its size, or 0 when `capacity` is too small or either jump is out of rel32 reach.
inline size_t BuildStub(uint8_t* stub, size_t capacity, const uint8_t* image, const Site& site, Handler handler) {
    using internal::Emit;
    if (stub == nullptr || image == nullptr || handler == nullptr || site.length < 5 || site.length > kAtomicBlock) return 0;
    if (site.skip_returns && (site.relative_branch == 0 || site.length != 5 || site.original[0] != 0xe9)) return 0;
    Emit e{stub, stub + capacity};
    const uint8_t* back = image + site.rva + site.length;
    e.Op(0x48, 0x8d, 0x64, 0x24, 0x80);  // lea rsp, [rsp - 0x80]: the red zone stays untouched
    e.Op(0x6a, 0x00);                    // push 0: skip
    e.Op(0x9c);                          // pushfq
    e.Op(0x50, 0x51, 0x52, 0x53, 0x55, 0x56, 0x57, 0x41, 0x50, 0x41, 0x51, 0x41, 0x52, 0x41, 0x53, 0x41, 0x54, 0x41,
         0x55, 0x41, 0x56, 0x41, 0x57);
    e.Op(0x48, 0x89, 0xe3);                          // mov rbx, rsp
    e.Op(0x48, 0x83, 0xe4, 0xe0);                    // and rsp, -32
    e.Op(0x48, 0x81, 0xec, 0x00, 0x02, 0x00, 0x00);  // sub rsp, 0x200
    internal::Vectors(e, false);
    e.Op(0x48, 0x89, 0xdf);  // mov rdi, rbx
    e.Op(0x48, 0x89, 0xe6);  // mov rsi, rsp
    e.Op(0xff, 0x15);        // call [rip + slot]
    uint8_t* slot_disp = e.at;
    e.U32(0);
    e.Op(0x88, 0x83);  // mov [rbx + skip], al
    e.U32(static_cast<uint32_t>(offsetof(Context, skip)));
    internal::Vectors(e, true);
    e.Op(0x48, 0x89, 0xdc);        // mov rsp, rbx
    e.Op(0x80, 0xbc, 0x24);        // cmp byte [rsp + skip], 0
    e.U32(static_cast<uint32_t>(offsetof(Context, skip)));
    e.Op(0x00);
    e.Op(0x41, 0x5f, 0x41, 0x5e, 0x41, 0x5d, 0x41, 0x5c, 0x41, 0x5b, 0x41, 0x5a, 0x41, 0x59, 0x41, 0x58, 0x5f, 0x5e,
         0x5d, 0x5b, 0x5a, 0x59, 0x58);
    e.Op(0x0f, 0x85);  // jne skipped: pop leaves the flags of the cmp
    uint8_t* skip_disp = e.at;
    e.U32(0);
    e.Op(0x9d);                                            // popfq
    e.Op(0x48, 0x8d, 0xa4, 0x24, 0x88, 0x00, 0x00, 0x00);  // lea rsp, [rsp + 0x88]
    uint8_t* copy = e.at;
    e.Bytes(site.original.data(), site.length);
    if (e.at == nullptr) return 0;
    if (site.rip_displacement >= 0 || site.relative_branch != 0) {
        const unsigned at = site.relative_branch != 0 ? 1u : static_cast<unsigned>(site.rip_displacement);
        if (at + 4 > site.length) return 0;
        int32_t old = 0;
        std::memcpy(&old, copy + at, 4);
        const int64_t moved = static_cast<int64_t>(old) +
                              (reinterpret_cast<intptr_t>(image + site.rva) - reinterpret_cast<intptr_t>(copy));
        if (moved < INT32_MIN || moved > INT32_MAX) return 0;
        const int32_t value = static_cast<int32_t>(moved);
        std::memcpy(copy + at, &value, 4);
    }
    if (!internal::Jmp(e, back)) return 0;
    uint8_t* skipped = e.at;
    e.Op(0x9d);
    e.Op(0x48, 0x8d, 0xa4, 0x24, 0x88, 0x00, 0x00, 0x00);
    if (site.skip_returns) {
        e.Op(0xc3);
    } else if (!internal::Jmp(e, back)) {
        return 0;
    }
    while (e.at != nullptr && (reinterpret_cast<uintptr_t>(e.at) & 7u) != 0) e.Op(0xcc);
    uint8_t* slot = e.at;
    e.Bytes(reinterpret_cast<const uint8_t*>(&handler), sizeof(handler));
    if (e.at == nullptr) return 0;
    int32_t distance = 0;
    if (!internal::Rel32(skip_disp + 4, skipped, &distance)) return 0;
    std::memcpy(skip_disp, &distance, 4);
    if (!internal::Rel32(slot_disp + 4, slot, &distance)) return 0;
    std::memcpy(slot_disp, &distance, 4);
    return static_cast<size_t>(e.at - stub);
}

struct Detour {
    uint8_t* at = nullptr;
    uint8_t length = 0;
    std::array<uint8_t, kAtomicBlock> original{};
    std::array<uint8_t, kAtomicBlock> patched{};
};

// The jump the site gets while installed. False when the site crosses an aligned block or the stub
// is out of reach.
inline bool Prepare(Detour* detour, uint8_t* image, const Site& site, const uint8_t* stub) {
    if (detour == nullptr || image == nullptr || stub == nullptr || site.length < 5 || site.length > kAtomicBlock) return false;
    uint8_t* at = image + site.rva;
    if (reinterpret_cast<uintptr_t>(at) % kAtomicBlock + site.length > kAtomicBlock) return false;
    int32_t distance = 0;
    if (!internal::Rel32(at + 5, stub, &distance)) return false;
    *detour = Detour{};
    detour->at = at;
    detour->length = site.length;
    std::memcpy(detour->original.data(), site.original.data(), site.length);
    detour->patched[0] = 0xe9;
    std::memcpy(detour->patched.data() + 1, &distance, 4);
    for (size_t i = 5; i < site.length; ++i) detour->patched[i] = 0xcc;
    return true;
}

namespace internal {

inline std::mutex& WriteLock() {
    static std::mutex lock;
    return lock;
}

inline unsigned long LastError() {
#if defined(_WIN32)
    return GetLastError();
#else
    return static_cast<unsigned long>(errno);
#endif
}

#if !defined(_WIN32)

// One line of /proc/self/maps.
struct Mapping {
    uintptr_t begin = 0;
    uintptr_t end = 0;
    int prot = 0;
    bool private_anonymous = false;
};

struct Maps {
    std::vector<Mapping> list;

    bool Load() {
        list.clear();
        FILE* file = std::fopen("/proc/self/maps", "r");
        if (file == nullptr) return false;
        char line[512];
        bool line_start = true;
        while (std::fgets(line, sizeof(line), file) != nullptr) {
            const bool whole = std::strchr(line, '\n') != nullptr;
            if (line_start) {
                unsigned long long begin = 0, end = 0, offset = 0, inode = 0;
                char perms[8] = {};
                char device[16] = {};
                int path_at = 0;
                if (std::sscanf(line, "%llx-%llx %7s %llx %15s %llu %n", &begin, &end, perms, &offset, device, &inode,
                                &path_at) >= 6 && end > begin) {
                    Mapping mapping;
                    mapping.begin = static_cast<uintptr_t>(begin);
                    mapping.end = static_cast<uintptr_t>(end);
                    mapping.prot = (perms[0] == 'r' ? PROT_READ : 0) | (perms[1] == 'w' ? PROT_WRITE : 0) |
                                   (perms[2] == 'x' ? PROT_EXEC : 0);
                    const char* path = path_at > 0 ? line + path_at : "";
                    mapping.private_anonymous = perms[3] == 'p' && inode == 0 &&
                                                (path[0] == '\0' || path[0] == '\n' || std::strncmp(path, "[anon:", 6) == 0);
                    list.push_back(mapping);
                }
            }
            line_start = whole;
        }
        std::fclose(file);
        return true;
    }

    const Mapping* Find(uintptr_t address) const {
        for (const Mapping& mapping : list) {
            if (address >= mapping.begin && address < mapping.end) return &mapping;
        }
        return nullptr;
    }

    // Every byte is an inaccessible private anonymous reservation (AnyPS5's arena on Linux).
    bool Reserved(uintptr_t start, size_t bytes) const {
        for (uintptr_t cursor = start; cursor < start + bytes;) {
            const Mapping* mapping = Find(cursor);
            if (mapping == nullptr || mapping->prot != 0 || !mapping->private_anonymous) return false;
            cursor = mapping->end;
        }
        return true;
    }
};

// Cross-modifying code: every other thread of the process serializes before it fetches code again.
inline void SyncCores() {
#if defined(SYS_membarrier)
    constexpr int kPrivateExpeditedSyncCore = 1 << 5;
    constexpr int kRegisterPrivateExpeditedSyncCore = 1 << 6;
    static const bool registered = syscall(SYS_membarrier, kRegisterPrivateExpeditedSyncCore, 0, 0) == 0;
    if (registered) syscall(SYS_membarrier, kPrivateExpeditedSyncCore, 0, 0);
#endif
}

#endif

// Opens the page of `block` for the write and puts its own protection back afterwards; other threads
// may be running code on that page meanwhile, so it stays executable.
inline bool Writable(void* block, bool enable, unsigned long* saved) {
#if defined(_WIN32)
    DWORD old = 0;
    if (!VirtualProtect(block, kAtomicBlock, enable ? PAGE_EXECUTE_READWRITE : static_cast<DWORD>(*saved), &old)) return false;
    if (enable) *saved = old;
    return true;
#else
    const uintptr_t page = static_cast<uintptr_t>(sysconf(_SC_PAGESIZE));
    void* start = reinterpret_cast<void*>(reinterpret_cast<uintptr_t>(block) & ~(page - 1));
    if (enable) {
        Maps maps;
        const Mapping* mapping = maps.Load() ? maps.Find(reinterpret_cast<uintptr_t>(block)) : nullptr;
        if (mapping == nullptr) {
            errno = ENOMEM;
            return false;
        }
        *saved = static_cast<unsigned long>(mapping->prot);
        return mprotect(start, page, PROT_READ | PROT_WRITE | PROT_EXEC) == 0;
    }
    return mprotect(start, page, static_cast<int>(*saved)) == 0;
#endif
}

inline bool Swap16(volatile void* block, const uint8_t* expected, const uint8_t* desired) {
    uint64_t old_lo = 0, old_hi = 0, new_lo = 0, new_hi = 0;
    std::memcpy(&old_lo, expected, 8);
    std::memcpy(&old_hi, expected + 8, 8);
    std::memcpy(&new_lo, desired, 8);
    std::memcpy(&new_hi, desired + 8, 8);
    unsigned char swapped = 0;
    __asm__ __volatile__("lock cmpxchg16b %1\n\tsete %0"
                         : "=q"(swapped), "+m"(*static_cast<volatile uint64_t(*)[2]>(block)), "+a"(old_lo), "+d"(old_hi)
                         : "b"(new_lo), "c"(new_hi)
                         : "memory", "cc");
    return swapped != 0;
}

} // namespace internal

// 1 installed, 0 original, -1 neither (bytes nobody here wrote).
inline int State(const Detour& detour) {
    if (detour.at == nullptr) return -1;
    if (std::memcmp(detour.at, detour.patched.data(), detour.length) == 0) return 1;
    if (std::memcmp(detour.at, detour.original.data(), detour.length) == 0) return 0;
    return -1;
}

enum class WriteResult : uint8_t { Done, Mismatch, Protect };

// Installs (or with install false restores) one detour; refused, writing nothing, unless the site
// holds exactly the bytes of the other state.
inline WriteResult Write(const Detour& detour, bool install, unsigned long* error = nullptr) {
    if (detour.at == nullptr) return WriteResult::Mismatch;
    uint8_t* block = reinterpret_cast<uint8_t*>(reinterpret_cast<uintptr_t>(detour.at) & ~uintptr_t{kAtomicBlock - 1});
    const size_t offset = static_cast<size_t>(detour.at - block);
    const uint8_t* from = install ? detour.original.data() : detour.patched.data();
    const uint8_t* to = install ? detour.patched.data() : detour.original.data();
    std::lock_guard lock(internal::WriteLock());
    unsigned long saved = 0;
    if (!internal::Writable(block, true, &saved)) {
        if (error != nullptr) *error = internal::LastError();
        return WriteResult::Protect;
    }
    WriteResult result = WriteResult::Mismatch;
    alignas(16) uint8_t expected[kAtomicBlock];
    alignas(16) uint8_t desired[kAtomicBlock];
    std::memcpy(expected, block, sizeof(expected));
    if (std::memcmp(expected + offset, from, detour.length) == 0) {
        std::memcpy(desired, expected, sizeof(desired));
        std::memcpy(desired + offset, to, detour.length);
        if (internal::Swap16(block, expected, desired)) result = WriteResult::Done;
    }
    if (!internal::Writable(block, false, &saved) && error != nullptr) *error = internal::LastError();
#if defined(_WIN32)
    FlushInstructionCache(GetCurrentProcess(), block, kAtomicBlock);
    // Cross-modifying code: every other core serializes before it can fetch the changed block again.
    FlushProcessWriteBuffers();
#else
    internal::SyncCores();
#endif
    return result;
}

inline constexpr uintptr_t kGranularity = 0x10000;
inline constexpr uintptr_t kLowestAddress = 0x10000;

// Where a block of stubs may start so that every site and every byte of the block stay within rel32
// of each other.
struct NearWindow {
    uintptr_t low = 0;
    uintptr_t high = 0;
};

inline NearWindow ReachWindow(uintptr_t first_site, uintptr_t last_site_end, size_t block) {
    constexpr uintptr_t kReach = 0x7fff0000;
    NearWindow window;
    window.low = last_site_end > kReach + kLowestAddress ? last_site_end - kReach : kLowestAddress;
    window.high = first_site + kReach - block;
    return window;
}

// The host's guest address arena (AnyPS5 GuestArena). Under AnyPS5 it reserves every free range below
// the PS5 application limit as placeholders (PROT_NONE mappings on Linux), so no free range is left near the image; a range it
// has not handed out can be claimed through its own donation, which keeps the guest off it for good.
struct HostArena {
    bool (*next_used)(uintptr_t address, uintptr_t* start, uintptr_t* end) = nullptr;
    int (*donate)(void* user, uint64_t size, uint64_t* base) = nullptr;
    void* user = nullptr;

    bool Usable() const { return next_used != nullptr && donate != nullptr; }
};

// What one allocation attempt saw, for the log.
struct AllocationReport {
    NearWindow window;
    uintptr_t address = 0;
    size_t bytes = 0;
    uint32_t free_regions = 0;
    uint32_t arena_candidates = 0;
    bool arena = false;
    const char* source = "none";
    const char* failure = "no free or arena range within rel32 reach";
    unsigned long error = 0;
};

#if defined(_WIN32)
namespace internal {

inline uintptr_t AlignUp(uintptr_t value) {
    return (value + kGranularity - 1) & ~(kGranularity - 1);
}

inline uint8_t* FreeRange(uintptr_t from, uintptr_t to, size_t bytes, AllocationReport* report) {
    for (uintptr_t cursor = AlignUp(from); cursor < to && bytes <= to - cursor;) {
        MEMORY_BASIC_INFORMATION info;
        if (VirtualQuery(reinterpret_cast<LPCVOID>(cursor), &info, sizeof(info)) == 0) return nullptr;
        const uintptr_t region_end = reinterpret_cast<uintptr_t>(info.BaseAddress) + info.RegionSize;
        if (info.State == MEM_FREE) ++report->free_regions;
        if (info.State == MEM_FREE && region_end - cursor >= bytes) {
            void* block = VirtualAlloc(reinterpret_cast<void*>(cursor), bytes, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE);
            if (block != nullptr) return static_cast<uint8_t*>(block);
            report->error = GetLastError();
        }
        cursor = AlignUp(region_end);
    }
    return nullptr;
}

inline bool ReservedSpan(uintptr_t start, size_t bytes) {
    for (uintptr_t cursor = start; cursor < start + bytes;) {
        MEMORY_BASIC_INFORMATION info;
        if (VirtualQuery(reinterpret_cast<LPCVOID>(cursor), &info, sizeof(info)) == 0 || info.State != MEM_RESERVE ||
            info.Type != MEM_PRIVATE) {
            return false;
        }
        cursor = reinterpret_cast<uintptr_t>(info.BaseAddress) + info.RegionSize;
    }
    return true;
}

// The donated range is a placeholder of exactly these bounds. VirtualAlloc2 replaces it in place, so no
// other allocation can take the address; the release-and-allocate fallback for a Windows without
// VirtualAlloc2 does not have that guarantee.
inline bool CommitPlaceholder(uintptr_t start, size_t bytes, AllocationReport* report) {
    constexpr ULONG kReplacePlaceholder = 0x00004000;
    using VirtualAlloc2Fn = PVOID(WINAPI*)(HANDLE, PVOID, SIZE_T, ULONG, ULONG, void*, ULONG);
    static const auto allocate2 = reinterpret_cast<VirtualAlloc2Fn>(
        reinterpret_cast<void*>(GetProcAddress(GetModuleHandleW(L"kernelbase.dll"), "VirtualAlloc2")));
    void* at = reinterpret_cast<void*>(start);
    if (allocate2 != nullptr) {
        if (allocate2(GetCurrentProcess(), at, bytes, MEM_RESERVE | MEM_COMMIT | kReplacePlaceholder, PAGE_READWRITE, nullptr, 0) == at) {
            return true;
        }
        report->error = GetLastError();
        report->failure = "the donated placeholder could not be committed (VirtualAlloc2)";
        return false;
    }
    if (VirtualFree(at, 0, MEM_RELEASE) && VirtualAlloc(at, bytes, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE) == at) return true;
    report->error = GetLastError();
    report->failure = "the donated placeholder could not be committed (VirtualAlloc)";
    return false;
}

inline uint8_t* ArenaRange(const HostArena& arena, uintptr_t from, uintptr_t to, size_t bytes, AllocationReport* report) {
    // A host that refuses several ranges in a row refuses them all; the caller retries later.
    int refusals = 0;
    for (uintptr_t cursor = AlignUp(from); cursor < to && bytes <= to - cursor;) {
        ++report->arena_candidates;
        uintptr_t used_start = 0, used_end = 0;
        if (arena.next_used(cursor, &used_start, &used_end) && used_start < cursor + bytes) {
            cursor = AlignUp(used_end > cursor ? used_end : cursor + 1);
            continue;
        }
        if (!ReservedSpan(cursor, bytes)) {
            cursor += kGranularity;
            continue;
        }
        uint64_t base = cursor;
        if (arena.donate(arena.user, bytes, &base) != 0 || base != cursor) {
            report->failure = "the host arena refused the donation";
            if (++refusals == 4) return nullptr;
            cursor += kGranularity;
            continue;
        }
        // The arena may have handed out an overlapping range between the query and the donation.
        if (!arena.next_used(cursor, &used_start, &used_end) || used_start != cursor || used_end != cursor + bytes ||
            (arena.next_used(cursor + bytes - 1, &used_start, &used_end) && used_start != cursor)) {
            report->failure = "the arena range changed during the donation";
            return nullptr;
        }
        return CommitPlaceholder(cursor, bytes, report) ? reinterpret_cast<uint8_t*>(cursor) : nullptr;
    }
    return nullptr;
}

} // namespace internal
#else
namespace internal {

inline uintptr_t AlignUp(uintptr_t value) {
    return (value + kGranularity - 1) & ~(kGranularity - 1);
}

// MAP_FIXED_NOREPLACE never takes an address something else holds; a kernel without it treats the
// address as a hint, so any other answer is given back.
inline uint8_t* FreeRange(uintptr_t from, uintptr_t to, size_t bytes, AllocationReport* report) {
#ifndef MAP_FIXED_NOREPLACE
    constexpr int MAP_FIXED_NOREPLACE = 0x100000;
#endif
    Maps maps;
    if (!maps.Load()) {
        report->error = LastError();
        return nullptr;
    }
    uintptr_t gap = kLowestAddress;
    for (size_t i = 0; i <= maps.list.size(); ++i) {
        const uintptr_t gap_end = i < maps.list.size() ? maps.list[i].begin : to;
        const uintptr_t start = AlignUp(gap > from ? gap : from);
        const uintptr_t end = gap_end < to ? gap_end : to;
        if (start < end && end - start >= kGranularity) ++report->free_regions;
        if (start < end && end - start >= bytes) {
            void* at = mmap(reinterpret_cast<void*>(start), bytes, PROT_READ | PROT_WRITE,
                            MAP_PRIVATE | MAP_ANONYMOUS | MAP_FIXED_NOREPLACE, -1, 0);
            if (at == reinterpret_cast<void*>(start)) return static_cast<uint8_t*>(at);
            report->error = at == MAP_FAILED ? LastError() : 0;
            if (at != MAP_FAILED) munmap(at, bytes);
        }
        if (i < maps.list.size() && maps.list[i].end > gap) gap = maps.list[i].end;
        if (gap >= to) break;
    }
    return nullptr;
}

// On Linux the arena holds its ranges as PROT_NONE reservations and maps guest memory over them with
// MAP_FIXED; a donation only records the range, so the reservation is turned into memory in place.
inline uint8_t* ArenaRange(const HostArena& arena, uintptr_t from, uintptr_t to, size_t bytes, AllocationReport* report) {
    Maps maps;
    if (!maps.Load()) {
        report->error = LastError();
        return nullptr;
    }
    int refusals = 0;
    for (uintptr_t cursor = AlignUp(from); cursor < to && bytes <= to - cursor;) {
        ++report->arena_candidates;
        uintptr_t used_start = 0, used_end = 0;
        if (arena.next_used(cursor, &used_start, &used_end) && used_start < cursor + bytes) {
            cursor = AlignUp(used_end > cursor ? used_end : cursor + 1);
            continue;
        }
        if (!maps.Reserved(cursor, bytes)) {
            cursor += kGranularity;
            continue;
        }
        uint64_t base = cursor;
        if (arena.donate(arena.user, bytes, &base) != 0 || base != cursor) {
            report->failure = "the host arena refused the donation";
            if (++refusals == 4) return nullptr;
            cursor += kGranularity;
            continue;
        }
        if (!arena.next_used(cursor, &used_start, &used_end) || used_start != cursor || used_end != cursor + bytes ||
            (arena.next_used(cursor + bytes - 1, &used_start, &used_end) && used_start != cursor)) {
            report->failure = "the arena range changed during the donation";
            return nullptr;
        }
        if (!maps.Load() || !maps.Reserved(cursor, bytes)) {
            report->failure = "the donated range is no longer a reservation";
            return nullptr;
        }
        void* at = mmap(reinterpret_cast<void*>(cursor), bytes, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS | MAP_FIXED, -1, 0);
        if (at != reinterpret_cast<void*>(cursor)) {
            report->error = LastError();
            report->failure = "the donated reservation could not be mapped";
            return nullptr;
        }
        return static_cast<uint8_t*>(at);
    }
    return nullptr;
}

} // namespace internal
#endif

// A writable block for stubs inside `window`, nearest to `prefer` first: a free range, or else one the
// host arena donates. Blocks are never freed: a thread may still be inside a stub after its detour is
// removed.
inline uint8_t* AllocateNear(NearWindow window, uintptr_t prefer, size_t size, const HostArena* arena,
                             AllocationReport* report) {
    AllocationReport ignored;
    if (report == nullptr) report = &ignored;
    *report = AllocationReport{};
    report->window = window;
    report->bytes = (size + kGranularity - 1) & ~(kGranularity - 1);
    report->arena = arena != nullptr && arena->Usable();
#if defined(_WIN32)
    if (window.high <= window.low || report->bytes == 0) {
        report->failure = "no rel32 window";
        return nullptr;
    }
    if (prefer < window.low || prefer > window.high) prefer = window.low;
    const size_t bytes = report->bytes;
    uint8_t* block = internal::FreeRange(prefer, window.high, bytes, report);
    if (block == nullptr) block = internal::FreeRange(window.low, prefer, bytes, report);
    if (block != nullptr) {
        report->source = "free range";
    } else if (report->arena) {
        block = internal::ArenaRange(*arena, prefer, window.high, bytes, report);
        if (block == nullptr) block = internal::ArenaRange(*arena, window.low, prefer, bytes, report);
        if (block != nullptr) report->source = "host arena donation";
    }
    if (block != nullptr) {
        report->address = reinterpret_cast<uintptr_t>(block);
        report->failure = nullptr;
    }
    return block;
#else
    if (window.high <= window.low || report->bytes == 0) {
        report->failure = "no rel32 window";
        return nullptr;
    }
    if (prefer < window.low || prefer > window.high) prefer = window.low;
    const size_t bytes = report->bytes;
    uint8_t* block = nullptr;
    if (arena != nullptr && arena->next_used != nullptr) {
        // The guest maps over any range its arena does not hold as used, so only a donated range is safe.
        if (report->arena) {
            block = internal::ArenaRange(*arena, prefer, window.high, bytes, report);
            if (block == nullptr) block = internal::ArenaRange(*arena, window.low, prefer, bytes, report);
            if (block != nullptr) report->source = "host arena donation";
        } else {
            report->failure = "the host arena accepts no donation";
        }
    } else {
        block = internal::FreeRange(prefer, window.high, bytes, report);
        if (block == nullptr) block = internal::FreeRange(window.low, prefer, bytes, report);
        if (block != nullptr) report->source = "free range";
    }
    if (block != nullptr) {
        report->address = reinterpret_cast<uintptr_t>(block);
        report->failure = nullptr;
    }
    return block;
#endif
}

// Built stubs lose write access before any site can jump to them.
inline bool SealStubs(uint8_t* stubs, size_t size, unsigned long* error = nullptr) {
#if defined(_WIN32)
    DWORD old = 0;
    if (!VirtualProtect(stubs, size, PAGE_EXECUTE_READ, &old)) {
        if (error != nullptr) *error = GetLastError();
        return false;
    }
    FlushInstructionCache(GetCurrentProcess(), stubs, size);
    return true;
#else
    if (mprotect(stubs, size, PROT_READ | PROT_EXEC) != 0) {
        if (error != nullptr) *error = internal::LastError();
        return false;
    }
    internal::SyncCores();
    return true;
#endif
}

} // namespace astro::cheats::detour
