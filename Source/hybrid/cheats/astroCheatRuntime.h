// The cheat state shared by the F10 menu and the runtime readers. The saved values come from
// the launcher environment; F10 changes are session-only.
#pragma once

#include "astro_cheats.h"

#include <cstdint>

namespace astro::cheats::runtime {

void Initialize();
// Headless tests point the runtime at a synthetic image instead of the process executable.
void UseImageForTesting(uintptr_t base);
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
// What the F10 menu shows while a cheat is unavailable; empty once all five are.
void StatusLine(char* out, size_t size);

bool CoinCounterFound();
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
