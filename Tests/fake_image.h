// A synthetic relinked executable for the headless runtime tests.
#pragma once

#include "hybrid/cheats/astro_hooks.h"

#include <windows.h>

#include <cstdint>
#include <cstring>

namespace fake_image {

namespace cheats = astro::cheats;

// SizeOfImage of the relinked executable without and with Intel conversion (.amdstub).
constexpr uint32_t kAmdImageSize = 0x1068b000u;
constexpr uint32_t kIntelImageSize = 0x107b3000u;

// The synthetic executable: x64 headers with the game's code and data sections, the code the runtime
// compares and the global pointers, committed page by page inside a reserved range.
struct FakeImage {
    static constexpr uint32_t kReserved = 0x10223000u;
    uint8_t* base = nullptr;

    // `at` places the image at a fixed address, as the loader places the relinked executable.
    explicit FakeImage(uint32_t size_of_image = kAmdImageSize, uintptr_t at = 0) {
        base = static_cast<uint8_t*>(VirtualAlloc(reinterpret_cast<void*>(at), size_of_image > kReserved ? size_of_image : kReserved,
                                                  MEM_RESERVE, PAGE_NOACCESS));
        if (base == nullptr) return;
        Commit(0, 0x1000);
        auto* dos = reinterpret_cast<IMAGE_DOS_HEADER*>(base);
        dos->e_magic = IMAGE_DOS_SIGNATURE;
        dos->e_lfanew = 0x80;
        auto* nt = reinterpret_cast<IMAGE_NT_HEADERS64*>(base + 0x80);
        nt->Signature = IMAGE_NT_SIGNATURE;
        nt->FileHeader.Machine = IMAGE_FILE_MACHINE_AMD64;
        nt->FileHeader.NumberOfSections = 2;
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
        for (const cheats::ImageBytes& check : cheats::kImageChecks) Place(check);
        for (const cheats::HookCheck& check : cheats::kHookChecks) Place(check.bytes);
        for (const uint32_t rva : {cheats::kHeroRva, cheats::kHeroMoveRva, cheats::kHeroSpeedRva,
                                   cheats::kHeroJumpRva, cheats::kHoverRva, cheats::kGameManagerRva,
                                   cheats::kSecondJumpRva, cheats::kDoubleJumpRva}) {
            Commit(rva, 8);
        }
    }

    void Place(const cheats::ImageBytes& check) {
        Commit(check.rva, 16 + check.bytes.size());
        std::memcpy(base + check.rva, check.bytes.data(), check.bytes.size());
        if (check.global_rva != 0) {
            const int32_t displacement = static_cast<int32_t>(check.global_rva) - static_cast<int32_t>(check.rva + 7);
            std::memcpy(base + check.rva + 3, &displacement, sizeof(displacement));
        }
    }

    // 1 the site jumps to a stub, 0 it holds the game's instruction, -1 anything else.
    int Hook(cheats::HookId id) const {
        const cheats::detour::Site& site = cheats::Site(id).site;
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

    ~FakeImage() { VirtualFree(base, 0, MEM_RELEASE); }

    uintptr_t Base() const { return reinterpret_cast<uintptr_t>(base); }

    void Commit(uint32_t rva, size_t length) {
        const uintptr_t start = (reinterpret_cast<uintptr_t>(base) + rva) & ~uintptr_t{0xfff};
        const uintptr_t end = reinterpret_cast<uintptr_t>(base) + rva + length;
        VirtualAlloc(reinterpret_cast<void*>(start), end - start, MEM_COMMIT, PAGE_READWRITE);
    }

    void SetGlobal(uint32_t rva, uintptr_t value) { std::memcpy(base + rva, &value, sizeof(value)); }
};

} // namespace fake_image
