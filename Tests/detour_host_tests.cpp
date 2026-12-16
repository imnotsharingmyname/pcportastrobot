// The detour stubs under the address-space conditions of the AstroHybrid process: the relinked
// executable at its fixed base with its real SizeOfImage, and AnyPS5's guest arena holding every free
// range below 0xFC00000000 (placeholders on Windows, PROT_NONE mappings on Linux). The allocator, the
// stubs and the runtime are production code. Argument: the build whose sites are used.
#define NOMINMAX
#include "hybrid/cheats/astroCheatRuntime.h"
#include "hybrid/cheats/astro_hooks.h"
#include "fake_image.h"

#if defined(_WIN32)
#include <windows.h>
#else
#include <cerrno>
#include <sys/mman.h>
#endif

#include <algorithm>
#include <array>
#include <atomic>
#include <chrono>
#include <cstddef>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <iterator>
#include <map>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

using astro::cheats::Cheat;
namespace cheats = astro::cheats;
namespace detour = astro::cheats::detour;
namespace runtime = astro::cheats::runtime;

using fake_image::Access;

#if defined(_WIN32)
#ifndef MEM_RESERVE_PLACEHOLDER
#define MEM_RESERVE_PLACEHOLDER 0x00040000
#endif
#ifndef MEM_PRESERVE_PLACEHOLDER
#define MEM_PRESERVE_PLACEHOLDER 0x00000002
#endif
#endif

namespace {

int g_failures = 0;

void Check(bool condition, const char* name) {
    if (!condition) {
        std::fprintf(stdout, "FAIL: %s\n", name);
        ++g_failures;
    }
}

constexpr uintptr_t kImageBase = 0x3f0000;
const cheats::BuildProfile* g_profile = &cheats::kProfiles[0];

// AnyPS5 GuestArena (Tools/AnyPS5/core/libs/prx/libc/src/GuestArena.cpp): the constructor turns every
// free range of [0x10000, 0xFC00000000) into placeholders on Windows and PROT_NONE MAP_NORESERVE mappings
// on Linux, where the host's own mappings count as used; DonateAt and NextUsed work on its bookkeeping
// (on Linux DonateAt only records the range). Ported with the same system calls; guest mapping is left out.
class HostArena {
public:
    static constexpr uintptr_t kStart = 0x10000;
    static constexpr uintptr_t kEnd = 0xFC00000000ull;

#if defined(_WIN32)
    bool Reserve() {
        using Allocate2 = PVOID(WINAPI*)(HANDLE, PVOID, SIZE_T, ULONG, ULONG, void*, ULONG);
        const auto allocate = reinterpret_cast<Allocate2>(
            reinterpret_cast<void*>(GetProcAddress(GetModuleHandleW(L"kernelbase.dll"), "VirtualAlloc2")));
        if (allocate == nullptr) return false;
        for (uintptr_t cursor = kStart; cursor < kEnd;) {
            MEMORY_BASIC_INFORMATION info{};
            if (VirtualQuery(reinterpret_cast<LPCVOID>(cursor), &info, sizeof(info)) == 0) return false;
            const uintptr_t region_end = std::min(kEnd, reinterpret_cast<uintptr_t>(info.BaseAddress) + info.RegionSize);
            const uintptr_t first = info.State == MEM_FREE ? std::min(region_end, AlignUp(cursor)) : region_end;
            const uintptr_t last = std::max(first, region_end & ~(kGranularity - 1));
            if (first < last && allocate(GetCurrentProcess(), reinterpret_cast<void*>(first), last - first,
                                         MEM_RESERVE | MEM_RESERVE_PLACEHOLDER, PAGE_NOACCESS, nullptr, 0) == nullptr) {
                return false;
            }
            if (cursor < first) used_.emplace(cursor, first);
            if (last < region_end) used_.emplace(last, region_end);
            cursor = region_end;
        }
        return true;
    }

    uintptr_t DonateAt(uintptr_t address, size_t bytes) {
        std::lock_guard lock(lock_);
        ++donation_requests;
        if (refuse.load()) return 0;
        for (uintptr_t cursor = address; cursor < address + bytes;) {
            MEMORY_BASIC_INFORMATION info{};
            if (VirtualQuery(reinterpret_cast<LPCVOID>(cursor), &info, sizeof(info)) == 0 || info.State != MEM_RESERVE) return 0;
            cursor = reinterpret_cast<uintptr_t>(info.BaseAddress) + info.RegionSize;
        }
        for (uintptr_t cursor = address; cursor < address + bytes;) {
            MEMORY_BASIC_INFORMATION info{};
            if (VirtualQuery(reinterpret_cast<LPCVOID>(cursor), &info, sizeof(info)) == 0) return 0;
            const auto region_start = reinterpret_cast<uintptr_t>(info.AllocationBase);
            const auto placeholder_end = reinterpret_cast<uintptr_t>(info.BaseAddress) + info.RegionSize;
            const auto region_end = std::min(address + bytes, placeholder_end);
            const auto piece_start = std::max(cursor, region_start);
            if ((region_start != piece_start || placeholder_end != region_end) &&
                !VirtualFree(reinterpret_cast<void*>(piece_start), region_end - piece_start, MEM_RELEASE | MEM_PRESERVE_PLACEHOLDER)) {
                return 0;
            }
            cursor = region_end;
        }
        if (used_.find(address) == used_.end()) used_.emplace(address, address + bytes);
        donated.push_back(address);
        return address;
    }
#else
    bool Reserve() {
        cheats::detour::internal::Maps maps;
        if (!maps.Load()) return false;
        for (const cheats::detour::internal::Mapping& mapping : maps.list) {
            if (mapping.end <= kStart || mapping.begin >= kEnd) continue;
            used_.emplace(std::max(mapping.begin, kStart), std::min(mapping.end, kEnd));
        }
        std::vector<std::pair<uintptr_t, uintptr_t>> occupied;
        uintptr_t cursor = kStart;
        for (const auto& [used_start, used_end] : used_) {
            if (used_start > cursor && !ReserveGap(cursor, std::min(used_start, kEnd), occupied)) return false;
            cursor = std::max(cursor, used_end);
            if (cursor >= kEnd) break;
        }
        if (cursor < kEnd && !ReserveGap(cursor, kEnd, occupied)) return false;
        for (const auto& [from, to] : occupied) used_.emplace(from, to);
        return true;
    }

    uintptr_t DonateAt(uintptr_t address, size_t bytes) {
        std::lock_guard lock(lock_);
        ++donation_requests;
        if (refuse.load()) return 0;
        if (used_.find(address) == used_.end()) used_.emplace(address, address + bytes);
        donated.push_back(address);
        return address;
    }
#endif

    bool NextUsed(uintptr_t address, uintptr_t* start, uintptr_t* end) {
        std::lock_guard lock(lock_);
        auto it = used_.upper_bound(address);
        if (it != used_.begin() && std::prev(it)->second > address) --it;
        if (it == used_.end()) return false;
        *start = it->first;
        *end = it->second;
        return true;
    }

    // A guest allocation: the arena records it and leaves the placeholder until the guest commits it.
    void Claim(uintptr_t start, size_t bytes) {
        std::lock_guard lock(lock_);
        used_.emplace(start, start + bytes);
    }

    std::atomic<bool> refuse{false};
    std::atomic<int> donation_requests{0};
    std::vector<uintptr_t> donated;

private:
    static constexpr uintptr_t kGranularity = 0x10000;
    static uintptr_t AlignUp(uintptr_t value) { return (value + kGranularity - 1) & ~(kGranularity - 1); }

#if !defined(_WIN32)
    static bool ReserveGap(uintptr_t from, uintptr_t to, std::vector<std::pair<uintptr_t, uintptr_t>>& occupied) {
#ifndef MAP_FIXED_NOREPLACE
        constexpr int MAP_FIXED_NOREPLACE = 0x100000;
#endif
        constexpr uintptr_t kChunk = uintptr_t{1} << 30;
        for (uintptr_t cursor = from; cursor < to; cursor += kChunk) {
            const uintptr_t end = std::min(cursor + kChunk, to);
            void* placed = mmap(reinterpret_cast<void*>(cursor), end - cursor, PROT_NONE,
                                MAP_PRIVATE | MAP_ANONYMOUS | MAP_NORESERVE | MAP_FIXED_NOREPLACE, -1, 0);
            if (placed == reinterpret_cast<void*>(cursor)) continue;
            if (placed != MAP_FAILED) {
                munmap(placed, end - cursor);
                return false;
            }
            if (errno != EEXIST) return false;
            occupied.emplace_back(cursor, end);
        }
        return true;
    }
#endif

    std::mutex lock_;
    std::map<uintptr_t, uintptr_t> used_;
};

HostArena g_arena;

int Donate(void*, uint64_t size, uint64_t* base) {
    if (base == nullptr || *base == 0) return -1;
    const uintptr_t donated = g_arena.DonateAt(static_cast<uintptr_t>(*base), static_cast<size_t>(size));
    if (donated == 0) return -1;
    *base = donated;
    return 0;
}

bool NextUsed(uintptr_t address, uintptr_t* start, uintptr_t* end) {
    return g_arena.NextUsed(address, start, end);
}

// F10 stays open, as while the player reads why the detour cheats are unavailable.
void Pump(int ticks) {
    for (int i = 0; i < ticks; ++i) {
        std::this_thread::sleep_for(std::chrono::milliseconds(11));
        runtime::MenuShown();
        runtime::GameThreadTick();
    }
}

template <typename Done>
bool PumpUntil(Done done, int ticks = 400) {
    for (int i = 0; i < ticks; ++i) {
        if (done()) return true;
        Pump(1);
    }
    return done();
}

std::string CheatText(Cheat cheat) {
    char text[256] = {};
    runtime::CheatStatusLine(cheat, text, sizeof(text));
    return text;
}

std::string StatusText() {
    char text[320] = {};
    runtime::StatusLine(text, sizeof(text));
    return text;
}

Access Protection(uintptr_t address) {
    return fake_image::AccessOf(address);
}

uint32_t FreeRegionsIn(detour::NearWindow window) {
    uint32_t free = 0;
#if defined(_WIN32)
    for (uintptr_t cursor = window.low; cursor < window.high;) {
        MEMORY_BASIC_INFORMATION info{};
        if (VirtualQuery(reinterpret_cast<LPCVOID>(cursor), &info, sizeof(info)) == 0) break;
        if (info.State == MEM_FREE && info.RegionSize >= 0x10000) ++free;
        cursor = reinterpret_cast<uintptr_t>(info.BaseAddress) + info.RegionSize;
    }
#else
    cheats::detour::internal::Maps maps;
    if (!maps.Load()) return 0;
    uintptr_t gap = window.low;
    for (size_t i = 0; i <= maps.list.size() && gap < window.high; ++i) {
        const uintptr_t gap_end = std::min(i < maps.list.size() ? maps.list[i].begin : window.high, window.high);
        if (gap_end > gap && gap_end - gap >= 0x10000) ++free;
        if (i < maps.list.size()) gap = std::max(gap, maps.list[i].end);
    }
#endif
    return free;
}

detour::NearWindow SiteWindow(uintptr_t base) {
    uintptr_t first = UINTPTR_MAX, last = 0;
    for (const cheats::HookSite& hook : g_profile->sites) {
        if (!cheats::Present(hook.site)) continue;
        first = std::min<uintptr_t>(first, base + hook.site.rva);
        last = std::max<uintptr_t>(last, base + hook.site.rva + hook.site.length);
    }
    return detour::ReachWindow(first, last, 0x10000);
}

// Every register and flag the game's code may hold, in and out of a detoured instruction.
struct alignas(16) Registers {
    uint64_t gpr[15];  // rax rbx rcx rdx rsi rdi rbp r8 .. r15
    uint64_t flags;
    uint8_t xmm[16][16];
};
static_assert(offsetof(Registers, flags) == 0x78 && offsetof(Registers, xmm) == 0x80);

} // namespace

// Loads every register from `in`, calls `site`, stores every register into `out`. The body takes its
// arguments in rcx, rdx, r8 (Windows x64); the SysV entry moves them there first. It saves the callee-saved
// registers of both conventions.
extern "C" void astro_test_call_site(const Registers* in, Registers* out, const void* site);
asm(R"(
    .att_syntax prefix
    .text
    .globl astro_test_call_site
astro_test_call_site:
)"
#if !defined(_WIN32)
R"(
    movq %rdx, %r8
    movq %rsi, %rdx
    movq %rdi, %rcx
)"
#endif
R"(
    pushq %rbx
    pushq %rbp
    pushq %rsi
    pushq %rdi
    pushq %r12
    pushq %r13
    pushq %r14
    pushq %r15
    subq $0xb8, %rsp
    movdqu %xmm6, 0x00(%rsp)
    movdqu %xmm7, 0x10(%rsp)
    movdqu %xmm8, 0x20(%rsp)
    movdqu %xmm9, 0x30(%rsp)
    movdqu %xmm10, 0x40(%rsp)
    movdqu %xmm11, 0x50(%rsp)
    movdqu %xmm12, 0x60(%rsp)
    movdqu %xmm13, 0x70(%rsp)
    movdqu %xmm14, 0x80(%rsp)
    movdqu %xmm15, 0x90(%rsp)
    movq %rdx, 0xa0(%rsp)
    movq %r8, 0xa8(%rsp)
    movdqa 0x080(%rcx), %xmm0
    movdqa 0x090(%rcx), %xmm1
    movdqa 0x0a0(%rcx), %xmm2
    movdqa 0x0b0(%rcx), %xmm3
    movdqa 0x0c0(%rcx), %xmm4
    movdqa 0x0d0(%rcx), %xmm5
    movdqa 0x0e0(%rcx), %xmm6
    movdqa 0x0f0(%rcx), %xmm7
    movdqa 0x100(%rcx), %xmm8
    movdqa 0x110(%rcx), %xmm9
    movdqa 0x120(%rcx), %xmm10
    movdqa 0x130(%rcx), %xmm11
    movdqa 0x140(%rcx), %xmm12
    movdqa 0x150(%rcx), %xmm13
    movdqa 0x160(%rcx), %xmm14
    movdqa 0x170(%rcx), %xmm15
    pushq 0x78(%rcx)
    popfq
    movq 0x00(%rcx), %rax
    movq 0x08(%rcx), %rbx
    movq 0x18(%rcx), %rdx
    movq 0x20(%rcx), %rsi
    movq 0x28(%rcx), %rdi
    movq 0x30(%rcx), %rbp
    movq 0x38(%rcx), %r8
    movq 0x40(%rcx), %r9
    movq 0x48(%rcx), %r10
    movq 0x50(%rcx), %r11
    movq 0x58(%rcx), %r12
    movq 0x60(%rcx), %r13
    movq 0x68(%rcx), %r14
    movq 0x70(%rcx), %r15
    movq 0x10(%rcx), %rcx
    callq *0xa8(%rsp)
    pushfq
    pushq %rax
    movq 0xb0(%rsp), %rax
    movq %rbx, 0x08(%rax)
    movq %rcx, 0x10(%rax)
    movq %rdx, 0x18(%rax)
    movq %rsi, 0x20(%rax)
    movq %rdi, 0x28(%rax)
    movq %rbp, 0x30(%rax)
    movq %r8, 0x38(%rax)
    movq %r9, 0x40(%rax)
    movq %r10, 0x48(%rax)
    movq %r11, 0x50(%rax)
    movq %r12, 0x58(%rax)
    movq %r13, 0x60(%rax)
    movq %r14, 0x68(%rax)
    movq %r15, 0x70(%rax)
    popq %rbx
    movq %rbx, 0x00(%rax)
    popq %rbx
    movq %rbx, 0x78(%rax)
    movdqa %xmm0, 0x080(%rax)
    movdqa %xmm1, 0x090(%rax)
    movdqa %xmm2, 0x0a0(%rax)
    movdqa %xmm3, 0x0b0(%rax)
    movdqa %xmm4, 0x0c0(%rax)
    movdqa %xmm5, 0x0d0(%rax)
    movdqa %xmm6, 0x0e0(%rax)
    movdqa %xmm7, 0x0f0(%rax)
    movdqa %xmm8, 0x100(%rax)
    movdqa %xmm9, 0x110(%rax)
    movdqa %xmm10, 0x120(%rax)
    movdqa %xmm11, 0x130(%rax)
    movdqa %xmm12, 0x140(%rax)
    movdqa %xmm13, 0x150(%rax)
    movdqa %xmm14, 0x160(%rax)
    movdqa %xmm15, 0x170(%rax)
    movdqu 0x00(%rsp), %xmm6
    movdqu 0x10(%rsp), %xmm7
    movdqu 0x20(%rsp), %xmm8
    movdqu 0x30(%rsp), %xmm9
    movdqu 0x40(%rsp), %xmm10
    movdqu 0x50(%rsp), %xmm11
    movdqu 0x60(%rsp), %xmm12
    movdqu 0x70(%rsp), %xmm13
    movdqu 0x80(%rsp), %xmm14
    movdqu 0x90(%rsp), %xmm15
    addq $0xb8, %rsp
    popq %r15
    popq %r14
    popq %r13
    popq %r12
    popq %rdi
    popq %rsi
    popq %rbp
    popq %rbx
    retq
)");

namespace {

std::atomic<int> g_handler_calls{0};
std::atomic<int> g_handler_skip{0};
std::atomic<uint64_t> g_seen_rax{0};

// A handler that leaves every register it may use dirty, as a real one compiled for SysV can.
ASTRO_SYSV int ClobberHandler(detour::Context* context, detour::Vector*) {
    g_handler_calls.fetch_add(1, std::memory_order_relaxed);
    g_seen_rax.store(context->rax, std::memory_order_relaxed);
    asm volatile(
        "movq $-1, %%rax\n\tmovq $-1, %%rcx\n\tmovq $-1, %%rdx\n\tmovq $-1, %%rsi\n\tmovq $-1, %%rdi\n\t"
        "movq $-1, %%r8\n\tmovq $-1, %%r9\n\tmovq $-1, %%r10\n\tmovq $-1, %%r11\n\t"
        "vpcmpeqd %%ymm0, %%ymm0, %%ymm0\n\tvpcmpeqd %%ymm1, %%ymm1, %%ymm1\n\tvpcmpeqd %%ymm2, %%ymm2, %%ymm2\n\t"
        "vpcmpeqd %%ymm3, %%ymm3, %%ymm3\n\tvpcmpeqd %%ymm4, %%ymm4, %%ymm4\n\tvpcmpeqd %%ymm5, %%ymm5, %%ymm5\n\t"
        "vpcmpeqd %%ymm6, %%ymm6, %%ymm6\n\tvpcmpeqd %%ymm7, %%ymm7, %%ymm7\n\tvpcmpeqd %%ymm8, %%ymm8, %%ymm8\n\t"
        "vpcmpeqd %%ymm9, %%ymm9, %%ymm9\n\tvpcmpeqd %%ymm10, %%ymm10, %%ymm10\n\tvpcmpeqd %%ymm11, %%ymm11, %%ymm11\n\t"
        "vpcmpeqd %%ymm12, %%ymm12, %%ymm12\n\tvpcmpeqd %%ymm13, %%ymm13, %%ymm13\n\tvpcmpeqd %%ymm14, %%ymm14, %%ymm14\n\t"
        "vpcmpeqd %%ymm15, %%ymm15, %%ymm15\n\tcmpq %%rax, %%rcx\n\tvzeroupper"
        ::: "rax", "rcx", "rdx", "rsi", "rdi", "r8", "r9", "r10", "r11", "xmm0", "xmm1", "xmm2", "xmm3", "xmm4", "xmm5",
        "xmm6", "xmm7", "xmm8", "xmm9", "xmm10", "xmm11", "xmm12", "xmm13", "xmm14", "xmm15", "cc", "memory");
    return g_handler_skip.load(std::memory_order_relaxed);
}

ASTRO_SYSV int CountHandler(detour::Context*, detour::Vector*) {
    g_handler_calls.fetch_add(1, std::memory_order_relaxed);
    return 0;
}

Registers Sample() {
    Registers in{};
    for (int i = 0; i < 15; ++i) in.gpr[i] = 0x0101010101010101ull * static_cast<uint64_t>(i + 1) + 0x1234;
    in.flags = 0x202 | 0x1 | 0x4 | 0x80 | 0x800;  // IF, CF, PF, SF, OF
    for (int r = 0; r < 16; ++r) {
        for (int b = 0; b < 16; ++b) in.xmm[r][b] = static_cast<uint8_t>(r * 16 + b + 1);
    }
    return in;
}

constexpr uint64_t kStatusFlags = 0x8d5;

bool SameRegisters(const Registers& a, const Registers& b, int skip_gpr = -1) {
    for (int i = 0; i < 15; ++i) {
        if (i != skip_gpr && a.gpr[i] != b.gpr[i]) return false;
    }
    return std::memcmp(a.xmm, b.xmm, sizeof(a.xmm)) == 0;
}

// The synthetic code the engine detours: `nopl 0(%rax,%rax,1); ret` and `add rax, 0x11111111; ret`.
constexpr uint32_t kNopSiteRva = 0x00100000u;
constexpr uint32_t kAddSiteRva = 0x00100020u;

void TestEngine(fake_image::FakeImage& image, detour::NearWindow window) {
    const detour::HostArena arena{NextUsed, Donate, nullptr};
    detour::AllocationReport report;
    uint8_t* stubs = detour::AllocateNear(window, image.Base() + fake_image::kIntelImageSize, 3 * detour::kStubSize, &arena, &report);
    Check(stubs != nullptr && std::string(report.source) == "host arena donation", "the engine gets a second block from the arena");
    if (stubs == nullptr) return;

    image.Commit(kNopSiteRva, 0x40);
    const uint8_t nop_site[] = {0x0f, 0x1f, 0x44, 0x00, 0x00, 0xc3};
    const uint8_t add_site[] = {0x48, 0x05, 0x11, 0x11, 0x11, 0x11, 0xc3};
    std::memcpy(image.base + kNopSiteRva, nop_site, sizeof(nop_site));
    std::memcpy(image.base + kAddSiteRva, add_site, sizeof(add_site));
    fake_image::Protect(image.Base() + kNopSiteRva, 0x1000, Access::ReadExecute);
#if defined(_WIN32)
    FlushInstructionCache(GetCurrentProcess(), image.base + kNopSiteRva, 0x40);
#endif

    const detour::Site nop{kNopSiteRva, 5, -1, 0, {0x0f, 0x1f, 0x44, 0x00, 0x00}};
    const detour::Site add{kAddSiteRva, 6, -1, 0, {0x48, 0x05, 0x11, 0x11, 0x11, 0x11}};
    uint8_t* const count_stub = stubs + 2 * detour::kStubSize;
    Check(detour::BuildStub(stubs, detour::kStubSize, image.base, nop, ClobberHandler) != 0 &&
              detour::BuildStub(stubs + detour::kStubSize, detour::kStubSize, image.base, add, ClobberHandler) != 0 &&
              detour::BuildStub(count_stub, detour::kStubSize, image.base, nop, CountHandler) != 0,
          "stubs build in the donated block");
    detour::Detour nop_detour, add_detour, counting;
    Check(detour::Prepare(&nop_detour, image.base, nop, stubs) &&
              detour::Prepare(&add_detour, image.base, add, stubs + detour::kStubSize) &&
              detour::Prepare(&counting, image.base, nop, count_stub),
          "the sites reach the donated block");
    unsigned long error = 0;
    Check(detour::SealStubs(stubs, 0x10000, &error) && Protection(reinterpret_cast<uintptr_t>(stubs)) == Access::ReadExecute,
          "the block is sealed read-execute, never read-write-execute");

    const Registers in = Sample();
    Registers out{}, plain{};
    astro_test_call_site(&in, &plain, image.base + kAddSiteRva);

    Check(detour::Write(nop_detour, true, &error) == detour::WriteResult::Done, "install the nop detour");
    Check(Protection(image.Base() + kNopSiteRva) == Access::ReadExecute, "the code page keeps its read-execute protection");
    g_handler_skip = 0;
    g_handler_calls = 0;
    astro_test_call_site(&in, &out, image.base + kNopSiteRva);
    Check(g_handler_calls == 1 && g_seen_rax == in.gpr[0], "the handler runs and sees the game's registers");
    Check(SameRegisters(in, out) && (out.flags & kStatusFlags) == (in.flags & kStatusFlags),
          "every register, flag and vector survives a handler that clobbers them");

    Check(detour::Write(add_detour, true, &error) == detour::WriteResult::Done, "install the add detour");
    astro_test_call_site(&in, &out, image.base + kAddSiteRva);
    Check(SameRegisters(plain, out) && (out.flags & kStatusFlags) == (plain.flags & kStatusFlags),
          "the relocated instruction gives the game's own result and flags");
    g_handler_skip = 1;
    astro_test_call_site(&in, &out, image.base + kAddSiteRva);
    Check(SameRegisters(in, out) && (out.flags & kStatusFlags) == (in.flags & kStatusFlags),
          "a skipped instruction leaves registers and flags as they were");
    g_handler_skip = 0;
    Check(detour::Write(add_detour, false, &error) == detour::WriteResult::Done && detour::State(add_detour) == 0,
          "remove the add detour");
    Check(detour::Write(nop_detour, false, &error) == detour::WriteResult::Done && detour::State(nop_detour) == 0,
          "remove the nop detour");

    // Threads keep running the site while it is installed and removed again and again.
    std::atomic<bool> stop{false};
    std::atomic<uint64_t> runs{0};
    std::vector<std::thread> workers;
    const auto site = reinterpret_cast<void (*)()>(image.base + kNopSiteRva);
    for (int t = 0; t < 4; ++t) {
        workers.emplace_back([&] {
            while (!stop.load(std::memory_order_relaxed)) {
                site();
                runs.fetch_add(1, std::memory_order_relaxed);
            }
        });
    }
    g_handler_calls = 0;
    int swaps = 0;
    for (int i = 0; i < 2000; ++i) {
        swaps += detour::Write(counting, true, &error) == detour::WriteResult::Done;
        std::this_thread::yield();
        swaps += detour::Write(counting, false, &error) == detour::WriteResult::Done;
    }
    stop = true;
    for (std::thread& worker : workers) worker.join();
    Check(swaps == 4000, "4000 installs and removals while four threads run the site");
    Check(g_handler_calls > 0 && runs > 0, "the threads ran through both the stub and the original instruction");
    Check(detour::State(counting) == 0 && Protection(image.Base() + kNopSiteRva) == Access::ReadExecute,
          "the site ends original and read-execute");
    std::printf("ENGINE|stub block 0x%llx|site 0x%llx|distance %lld|runs %llu|handler %d\n",
                static_cast<unsigned long long>(reinterpret_cast<uintptr_t>(stubs)),
                static_cast<unsigned long long>(image.Base() + kNopSiteRva),
                static_cast<long long>(reinterpret_cast<uintptr_t>(stubs) - (image.Base() + kNopSiteRva)),
                static_cast<unsigned long long>(runs.load()), g_handler_calls.load());
}

// The game sites of the three cheats at once: installed together, then removed together.
void TestGameSites(fake_image::FakeImage& image, uint8_t* stubs) {
    std::array<detour::Detour, cheats::kHookCount> detours{};
    bool prepared = true;
    int present = 0;
    for (size_t i = 0; i < cheats::kHookCount; ++i) {
        if (!cheats::Present(g_profile->sites[i].site)) continue;
        ++present;
        prepared &= detour::Prepare(&detours[i], image.base, g_profile->sites[i].site, stubs + i * detour::kStubSize);
    }
    Check(prepared, "all game sites reach the runtime's block");
    unsigned long error = 0;
    int done = 0;
    const auto write_all = [&](bool on) {
        for (size_t i = 0; i < cheats::kHookCount; ++i) {
            if (cheats::Present(g_profile->sites[i].site)) done += detour::Write(detours[i], on, &error) == detour::WriteResult::Done;
        }
    };
    write_all(true);
    for (size_t i = 0; i < cheats::kHookCount; ++i) {
        if (cheats::Present(g_profile->sites[i].site)) done += image.Hook(static_cast<cheats::HookId>(i)) == 1;
    }
    write_all(false);
    Check(done == 3 * present && image.NoHook(), "all game detour sites install together and come back");
    for (const cheats::HookSite& hook : g_profile->sites) {
        if (!cheats::Present(hook.site)) continue;
        Check(Protection(image.Base() + hook.site.rva) == Access::ReadExecute, "each game code page keeps read-execute");
    }
}

} // namespace

int main(int argc, char** argv) {
    if (argc > 1) g_profile = fake_image::ProfileNamed(argv[1]);
    if (g_profile == nullptr) {
        std::printf("FAIL: no profile for %s\n", argv[1]);
        return 1;
    }
    std::printf("Detour host tests for %.*s on %s\n", static_cast<int>(g_profile->title.size()), g_profile->title.data(),
#if defined(_WIN32)
                "Windows"
#else
                "Linux"
#endif
    );
    fake_image::SetEnv("ASTROHYBRID_GAME_TITLE_ID", std::string(g_profile->title).c_str());
    fake_image::SetEnv("ASTROHYBRID_GAME_VERSION", fake_image::VersionOf(*g_profile));

    fake_image::FakeImage image(*g_profile, fake_image::kIntelImageSize, kImageBase);
    if (image.Base() != kImageBase) {
        std::printf("FAIL: the executable range 0x%llx + 0x%x is taken in this process\n",
                    static_cast<unsigned long long>(kImageBase), fake_image::kIntelImageSize);
        return 1;
    }
    for (const cheats::HookSite& hook : g_profile->sites) {
        if (!cheats::Present(hook.site)) continue;
        fake_image::Protect(image.Base() + hook.site.rva, 1, Access::ReadExecute);
    }
    const uintptr_t image_end = image.Base() + fake_image::kIntelImageSize;
    const detour::NearWindow window = SiteWindow(image.Base());
    const uint32_t free_before = FreeRegionsIn(window);
    Check(g_arena.Reserve(), "the host arena reserves the guest address space");
    const uint32_t free_after = FreeRegionsIn(window);
    Check(free_before > 0 && free_after == 0, "the arena leaves no free range within rel32 of the sites");
    // The guest already holds the first ranges after the executable.
    const uintptr_t first_block = (image_end + 0xffff) & ~uintptr_t{0xffff};
    g_arena.Claim(first_block, 0x20000);

    detour::AllocationReport report;
    Check(detour::AllocateNear(window, image_end, cheats::kHookCount * detour::kStubSize, nullptr, &report) == nullptr &&
              report.free_regions == 0 && report.address == 0,
          "without the host arena no stub block is found: the build 052 failure");

    runtime::Initialize();
    runtime::UseImageForTesting(image.Base());
    const uint32_t height_only = cheats::FeatureBit(cheats::HookFeature::AirJumpHeight);
    Check(PumpUntil([&] { return runtime::HookFeatures() == height_only; }), "as in build 052, only air jump height is left");
    Check(CheatText(Cheat::InfiniteAirJumps) == "Infinite Air Jumps: stub allocation failed.", "F10 names the allocation failure");
    const std::string expected_alloc =
        g_profile->title == "PPSA21564"
            ? "Infinite Air Jumps, No Clip, Coin Magnet (stub allocation failed)"
            : "Infinite Air Jumps, No Clip, Coin Magnet, Infinite Time, Extra Time, One Hit Kill (stub allocation failed)";
    Check(StatusText().find(expected_alloc) != std::string::npos &&
              StatusText().find("Unlock All Planets & Levels") == std::string::npos,
          "the F10 summary groups the F10 detour cheats and omits launcher-only Unlock All");
    if (g_profile->title == "PPSA21564") {
        Check(StatusText().find("Infinite Time, Extra Time, One Hit Kill (unsupported game build)") != std::string::npos,
              "PPSA21564 groups timer and combat cheats as unsupported build");
    }
    Check(CheatText(Cheat::UnlockAllLevels) == "Unlock All Planets & Levels: stub allocation failed.",
          "the runtime reports why Unlock All is unavailable");
    Check(CheatText(Cheat::JumpHeight) == "Jump Height: parameter tree not ready.", "a tree cheat keeps its own reason");

    runtime::UseArenaQueryForTesting(NextUsed);
    runtime::UseHostArena(Donate, nullptr);
    g_arena.refuse = true;
    Pump(330);
    Check(runtime::HookFeatures() == height_only && g_arena.donation_requests > 0,
          "a refused donation is a transient failure: still withdrawn, retried later");
    g_arena.refuse = false;
    Check(PumpUntil([] { return runtime::HookFeatures() == (uint32_t{1} << cheats::kHookFeatureCount) - 1u; }, 400),
          "the retry gets a block: every detour feature verified");
    Check(CheatText(Cheat::InfiniteAirJumps) == "Infinite Air Jumps: parameter tree not ready.",
          "with stubs ready the cheat only waits for the level");
    Check(g_arena.donated.size() == 1, "one donation for every stub");

    if (!g_arena.donated.empty()) {
        const uintptr_t block = g_arena.donated.front();
        uintptr_t start = 0, end = 0;
        Check(block >= first_block + 0x20000 && block >= window.low && block <= window.high,
              "the block skips the guest's ranges and stays within rel32 of every site");
        Check(NextUsed(block, &start, &end) && start == block && end == block + 0x10000, "the arena keeps the block for good");
#if defined(_WIN32)
        MEMORY_BASIC_INFORMATION info{};
        VirtualQuery(reinterpret_cast<LPCVOID>(block), &info, sizeof(info));
        Check(info.State == MEM_COMMIT && info.Type == MEM_PRIVATE && info.Protect == PAGE_EXECUTE_READ,
              "the block is committed and sealed read-execute");
#else
        cheats::detour::internal::Maps maps;
        const cheats::detour::internal::Mapping* mapping = maps.Load() ? maps.Find(block) : nullptr;
        Check(mapping != nullptr && mapping->begin <= block && mapping->end >= block + 0x10000 && mapping->private_anonymous &&
                  mapping->prot == (PROT_READ | PROT_EXEC),
              "the reservation became private memory, sealed read-execute");
#endif
        std::printf("HOST|image 0x%llx-0x%llx|window 0x%llx-0x%llx|free in reach %u -> %u|stub block 0x%llx|farthest site %lld\n",
                    static_cast<unsigned long long>(image.Base()), static_cast<unsigned long long>(image_end),
                    static_cast<unsigned long long>(window.low), static_cast<unsigned long long>(window.high), free_before,
                    free_after, static_cast<unsigned long long>(block),
                    static_cast<long long>(block - (image.Base() + image.SiteOf(cheats::HookId::CoinMagnet).rva)));
        TestGameSites(image, reinterpret_cast<uint8_t*>(block));
    }
    TestEngine(image, window);

    runtime::Shutdown();
    Pump(2);
    if (g_failures != 0) {
        std::printf("%d detour host test(s) failed\n", g_failures);
        return 1;
    }
    std::printf("Detour host tests passed\n");
    return 0;
}
