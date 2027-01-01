// The cheat state shared by the F10 menu and the runtime readers. The saved values come from
// the launcher environment; F10 changes are session-only.
#pragma once

#include "astro_cheats.h"

#include <cstdint>

namespace astro::cheats::runtime {

void Initialize();
// Headless tests point the runtime at a synthetic image instead of the process executable.
void UseImageForTesting(uintptr_t base);
// Headless tests stand in for a relaunch with another launcher value.
void UseLauncherValueForTesting(Cheat cheat, int value);
// The host's donate_guest_range callback; detour stubs need it when the host arena holds every range
// near the executable.
using HostDonate = int (*)(void* user, uint64_t size, uint64_t* base);
void UseHostArena(HostDonate donate, void* user);
// Headless tests stand in for AnyPS5's GuestArenaNextUsed export.
void UseArenaQueryForTesting(bool (*next_used)(uintptr_t address, uintptr_t* start, uintptr_t* end));
// Called by the guest's GPU submit NIDs; one submitting thread serializes every game access.
// While no cheat is chosen, nothing is applied and the menu is closed, it only reads one atomic.
void GameThreadTick();
// Restores on the next game tick and stops the runtime.
void Shutdown();
// The open F10 menu calls this every frame so the next tick refreshes what it shows.
void MenuShown();

bool Usable(Cheat cheat);
int MenuValue(Cheat cheat);
int Change(Cheat cheat, int direction);
void ResetAll();
uint32_t SupportedMask();
const char* ValueText(Cheat cheat);
Availability Status();
// What the F10 menu shows about the cheats that are unavailable, grouped by reason.
void StatusLine(char* out, size_t size);
// Why one cheat is unavailable; empty when it is usable.
void CheatStatusLine(Cheat cheat, char* out, size_t size);

bool CoinCounterFound();
// The detour features (HookFeature bits) whose code and stubs were verified for this image.
uint32_t HookFeatures();
uint32_t GameThread();
bool Stopped();

// Totals since the process started; the headless tests prove from them what a tick did.
struct WorkCounters {
    uint64_t ticks = 0;
    uint64_t discoveries = 0;
    uint64_t memory_queries = 0;
    uint64_t guest_reads = 0;
    uint64_t guest_writes = 0;
    uint64_t restores = 0;
};
WorkCounters Counters();
// Zero when a game tick has nothing to do.
uint32_t PendingWork();

} // namespace astro::cheats::runtime
