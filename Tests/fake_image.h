// A synthetic relinked executable for the headless runtime tests: a PE image on Windows, an ELF
// image (program headers at the base, segments at the same RVAs) on Linux.
#pragma once

#include "hybrid/cheats/astro_hooks.h"

#if defined(_WIN32)
#include <windows.h>
#else
#include <elf.h>
#include <sys/mman.h>
#include <unistd.h>
#endif

#include <chrono>
#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <string>
#include <thread>

namespace fake_image {

namespace cheats = astro::cheats;

// SizeOfImage of the relinked executable without and with Intel conversion (.amdstub).
constexpr uint32_t kAmdImageSize = 0x1068b000u;
constexpr uint32_t kIntelImageSize = 0x107b3000u;

constexpr uint32_t kCodeRva = 0x00010000u;
constexpr uint32_t kCodeSize = 0x074be000u;
constexpr uint32_t kDataRva = 0x08e6c000u;
constexpr uint32_t kDataSize = 0x06689000u;

enum class Access : uint8_t { None, Read, ReadWrite, ReadExecute, ReadWriteExecute, Unknown };

inline void SetEnv(const char* name, const char* value) {
#if defined(_WIN32)
    _putenv_s(name, value != nullptr ? value : "");
#else
    if (value != nullptr) setenv(name, value, 1);
    else unsetenv(name);
#endif
}

inline void SleepMs(int ms) {
    std::this_thread::sleep_for(std::chrono::milliseconds(ms));
}

inline uintptr_t PageOf(uintptr_t address) {
    return address & ~uintptr_t{0xfff};
}

// Reserves inaccessible address space, at `at` when it is nonzero (and only there).
inline uint8_t* Reserve(uintptr_t at, size_t size) {
#if defined(_WIN32)
    return static_cast<uint8_t*>(VirtualAlloc(reinterpret_cast<void*>(at), size, MEM_RESERVE, PAGE_NOACCESS));
#else
#ifndef MAP_FIXED_NOREPLACE
    constexpr int MAP_FIXED_NOREPLACE = 0x100000;
#endif
    void* block = mmap(reinterpret_cast<void*>(at), size, PROT_NONE,
                       MAP_PRIVATE | MAP_ANONYMOUS | MAP_NORESERVE | (at != 0 ? MAP_FIXED_NOREPLACE : 0), -1, 0);
    if (block == MAP_FAILED) return nullptr;
    if (at != 0 && block != reinterpret_cast<void*>(at)) {
        munmap(block, size);
        return nullptr;
    }
    return static_cast<uint8_t*>(block);
#endif
}

inline void Release(void* block, size_t size) {
#if defined(_WIN32)
    (void) size;
    VirtualFree(block, 0, MEM_RELEASE);
#else
    munmap(block, size);
#endif
}

inline bool Protect(uintptr_t start, size_t size, Access access) {
    const uintptr_t first = PageOf(start);
    const size_t length = start + size - first;
#if defined(_WIN32)
    DWORD protect = PAGE_NOACCESS;
    switch (access) {
    case Access::Read: protect = PAGE_READONLY; break;
    case Access::ReadWrite: protect = PAGE_READWRITE; break;
    case Access::ReadExecute: protect = PAGE_EXECUTE_READ; break;
    case Access::ReadWriteExecute: protect = PAGE_EXECUTE_READWRITE; break;
    default: break;
    }
    if (access == Access::None) return VirtualFree(reinterpret_cast<void*>(first), length, MEM_DECOMMIT) != 0;
    if (VirtualAlloc(reinterpret_cast<void*>(first), length, MEM_COMMIT, PAGE_READWRITE) == nullptr) return false;
    DWORD old = 0;
    return VirtualProtect(reinterpret_cast<void*>(first), length, protect, &old) != 0;
#else
    int prot = PROT_NONE;
    switch (access) {
    case Access::Read: prot = PROT_READ; break;
    case Access::ReadWrite: prot = PROT_READ | PROT_WRITE; break;
    case Access::ReadExecute: prot = PROT_READ | PROT_EXEC; break;
    case Access::ReadWriteExecute: prot = PROT_READ | PROT_WRITE | PROT_EXEC; break;
    default: break;
    }
    return mprotect(reinterpret_cast<void*>(first), (length + 0xfff) & ~size_t{0xfff}, prot) == 0;
#endif
}

inline Access AccessOf(uintptr_t address) {
#if defined(_WIN32)
    MEMORY_BASIC_INFORMATION info{};
    if (VirtualQuery(reinterpret_cast<LPCVOID>(address), &info, sizeof(info)) == 0) return Access::Unknown;
    if (info.State != MEM_COMMIT) return Access::None;
    switch (info.Protect & 0xffu) {
    case PAGE_NOACCESS: return Access::None;
    case PAGE_READONLY: return Access::Read;
    case PAGE_READWRITE: return Access::ReadWrite;
    case PAGE_EXECUTE_READ: return Access::ReadExecute;
    case PAGE_EXECUTE_READWRITE: return Access::ReadWriteExecute;
    default: return Access::Unknown;
    }
#else
    cheats::detour::internal::Maps maps;
    const cheats::detour::internal::Mapping* mapping = maps.Load() ? maps.Find(address) : nullptr;
    if (mapping == nullptr) return Access::Unknown;
    switch (mapping->prot) {
    case PROT_NONE: return Access::None;
    case PROT_READ: return Access::Read;
    case PROT_READ | PROT_WRITE: return Access::ReadWrite;
    case PROT_READ | PROT_EXEC: return Access::ReadExecute;
    case PROT_READ | PROT_WRITE | PROT_EXEC: return Access::ReadWriteExecute;
    default: return Access::Unknown;
    }
#endif
}

// The game's version string of each profile.
inline const char* VersionOf(const cheats::BuildProfile& profile) {
    return profile.title == "PPSA21564" ? "01.007.000" : "01.019.000";
}

inline const cheats::BuildProfile* ProfileNamed(std::string_view title) {
    for (const cheats::BuildProfile& profile : cheats::kProfiles) {
        if (profile.title == title) return &profile;
    }
    return nullptr;
}

// The target of the rel32 branch that ends a check window (a tail jump).
inline uint32_t TailTarget(const cheats::ImageBytes& check) {
    int32_t displacement = 0;
    std::memcpy(&displacement, check.bytes.data() + check.bytes.size() - 4, 4);
    return static_cast<uint32_t>(static_cast<int64_t>(check.rva) + static_cast<int64_t>(check.bytes.size()) + displacement);
}

// The target of a call/jmp rel32 site.
inline uint32_t BranchTarget(const cheats::detour::Site& site) {
    int32_t displacement = 0;
    std::memcpy(&displacement, site.original.data() + 1, 4);
    return static_cast<uint32_t>(static_cast<int64_t>(site.rva) + site.length + displacement);
}

// The synthetic executable: headers with the game's code and data ranges, the code the runtime compares
// and the global pointers, committed page by page inside a reserved range.
struct FakeImage {
    static constexpr uint32_t kReserved = 0x10223000u;
    const cheats::BuildProfile& profile;
    uint8_t* base = nullptr;
    size_t reserved = 0;

    // `at` places the image at a fixed address, as the loader places the relinked executable. The image
    // carries `build`'s code; the runtime decides on its own which profile it matches.
    explicit FakeImage(const cheats::BuildProfile& build, uint32_t size_of_image = kAmdImageSize, uintptr_t at = 0)
        : profile(build) {
        reserved = size_of_image > kReserved ? size_of_image : kReserved;
        base = Reserve(at, reserved);
        if (base == nullptr) return;
        Commit(0, 0x1000);
        WriteHeaders(size_of_image);
        for (const cheats::ImageBytes& check : profile.image_checks) Place(check);
        for (const cheats::HookCheck& check : profile.hook_checks) {
            if (cheats::Present(check)) Place(check.bytes);
        }
        const cheats::BuildGlobals& g = profile.globals;
        for (const uint32_t rva : {g.hero, g.move, g.speed, g.jump, g.hover, g.game_manager, g.second_jump, profile.double_jump}) {
            Commit(rva, 8);
        }
    }

    FakeImage(const FakeImage&) = delete;
    FakeImage& operator=(const FakeImage&) = delete;

#if defined(_WIN32)
    void WriteHeaders(uint32_t size_of_image) {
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
        sections[0].VirtualAddress = kCodeRva;
        sections[0].Misc.VirtualSize = kCodeSize;
        sections[0].Characteristics = IMAGE_SCN_CNT_CODE | IMAGE_SCN_MEM_EXECUTE | IMAGE_SCN_MEM_READ;
        sections[1].VirtualAddress = kDataRva;
        sections[1].Misc.VirtualSize = kDataSize;
        sections[1].Characteristics = IMAGE_SCN_CNT_INITIALIZED_DATA | IMAGE_SCN_MEM_READ | IMAGE_SCN_MEM_WRITE;
        if (intel) {
            std::memcpy(sections[2].Name, ".amdstub", 8);
            sections[2].VirtualAddress = kAmdImageSize;
            sections[2].Misc.VirtualSize = kIntelImageSize - kAmdImageSize;
            sections[2].Characteristics = IMAGE_SCN_CNT_CODE | IMAGE_SCN_MEM_EXECUTE | IMAGE_SCN_MEM_READ;
        }
    }

    // The data section turns executable: a layout the runtime must refuse.
    void MarkDataExecutable() {
        IMAGE_FIRST_SECTION(reinterpret_cast<IMAGE_NT_HEADERS64*>(base + 0x80))[1].Characteristics |= IMAGE_SCN_MEM_EXECUTE;
    }
#else
    // As the relinked ELF maps them: ET_EXEC with absolute addresses, code R+X, data R+W; the data
    // segment's end stands for SizeOfImage.
    void WriteHeaders(uint32_t size_of_image) {
        auto* header = reinterpret_cast<Elf64_Ehdr*>(base);
        std::memcpy(header->e_ident, ELFMAG, SELFMAG);
        header->e_ident[EI_CLASS] = ELFCLASS64;
        header->e_ident[EI_DATA] = ELFDATA2LSB;
        header->e_ident[EI_VERSION] = EV_CURRENT;
        header->e_type = ET_EXEC;
        header->e_machine = EM_X86_64;
        header->e_version = EV_CURRENT;
        header->e_phoff = sizeof(Elf64_Ehdr);
        header->e_ehsize = sizeof(Elf64_Ehdr);
        header->e_phentsize = sizeof(Elf64_Phdr);
        header->e_phnum = 2;
        auto* segments = reinterpret_cast<Elf64_Phdr*>(base + sizeof(Elf64_Ehdr));
        segments[0] = Elf64_Phdr{PT_LOAD, PF_R | PF_X, 0, Address(kCodeRva), Address(kCodeRva), kCodeSize, kCodeSize, 0x4000};
        const uint64_t data = size_of_image - kDataRva;
        segments[1] = Elf64_Phdr{PT_LOAD, PF_R | PF_W, 0, Address(kDataRva), Address(kDataRva), data, data, 0x4000};
    }

    void MarkDataExecutable() { reinterpret_cast<Elf64_Phdr*>(base + sizeof(Elf64_Ehdr))[1].p_flags |= PF_X; }
#endif

    uint64_t Address(uint32_t rva) const { return reinterpret_cast<uintptr_t>(base) + rva; }

    void Place(const cheats::ImageBytes& check) {
        Commit(check.rva, 16 + check.bytes.size());
        std::memcpy(base + check.rva, check.bytes.data(), check.bytes.size());
        if (check.global_rva != 0) {
            const int32_t displacement = static_cast<int32_t>(check.global_rva) - static_cast<int32_t>(check.rva + 7);
            std::memcpy(base + check.rva + 3, &displacement, sizeof(displacement));
        }
    }

    const cheats::detour::Site& SiteOf(cheats::HookId id) const { return cheats::Site(profile, id).site; }

    // 1 the site jumps to a stub, 0 it holds the game's instruction, -1 anything else.
    int Hook(cheats::HookId id) const {
        const cheats::detour::Site& site = SiteOf(id);
        if (!cheats::Present(site)) return 0;
        const uint8_t* at = base + site.rva;
        if (std::memcmp(at, site.original.data(), site.length) == 0) return 0;
        return at[0] == 0xe9 ? 1 : -1;
    }

    bool NoHook() const {
        for (size_t i = 0; i < cheats::kHookCount; ++i) {
            if (Hook(static_cast<cheats::HookId>(i)) != 0) return false;
        }
        return true;
    }

    ~FakeImage() {
        if (base != nullptr) Release(base, reserved);
    }

    uintptr_t Base() const { return reinterpret_cast<uintptr_t>(base); }

    // Pages already committed keep their protection.
    void Commit(uint32_t rva, size_t length) {
        const uintptr_t end = Base() + rva + length;
        for (uintptr_t page = PageOf(Base() + rva); page < end; page += 0x1000) {
            if (AccessOf(page) == Access::None) Protect(page, 0x1000, Access::ReadWrite);
        }
    }

    void Decommit(uint32_t rva) { Protect(PageOf(Base() + rva), 0x1000, Access::None); }

    void SetGlobal(uint32_t rva, uintptr_t value) { std::memcpy(base + rva, &value, sizeof(value)); }
};

} // namespace fake_image
