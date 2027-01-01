// Pure logic and verified binary constants for Infinite Time, Timer Multiplier and One Hit Kill.
#pragma once

#include <atomic>
#include <cmath>
#include <cstddef>
#include <cstdint>

namespace astro::cheats {

// Verified FNV-1a type hashes stored in each actor's reflection table ([obj+0xe0] -> +0xc0, count at +0xd8).
inline constexpr uint32_t kTypeHashEnemy = 0x3be6834bu;
inline constexpr uint32_t kTypeHashHero = 0x9b67a879u;
inline constexpr uint32_t kTypeHashPlayer = 0x1c70fc20u;
inline constexpr uint32_t kTypeHashPhysicalObject = 0x126bbcb7u;
inline constexpr uint32_t kTypeHashBot = 0xd9cb851eu;
inline constexpr uint32_t kTypeHashLostBot = 0xdf534278u;
inline constexpr uint32_t kTypeHashNpc = 0x86f4c930u;

inline constexpr int32_t kMaxTypeHashes = 64;
inline constexpr int32_t kOneHitKillDamage = 9999;

// PriTimeAttackManager2 and Bird FSM offsets (PPSA21567 01.019.000).
inline constexpr uintptr_t kTimeAttackElapsedOffset = 0x760;
inline constexpr uintptr_t kTimeAttackFinishedFlagOffset = 0x764;
inline constexpr uintptr_t kTimeAttackNativeTaintOffset = 0x765;
inline constexpr uintptr_t kTimeAttackResultOkOffset = 0x793;
inline constexpr uintptr_t kTimeAttackBirdStateOffset = 0x78;
inline constexpr uintptr_t kTimeAttackBirdElapsedOffset = 0x88;

inline constexpr uint32_t kTimeAttackBirdStateWaiting = 0u;
inline constexpr uint32_t kTimeAttackBirdStateRacing = 1u;
inline constexpr uint32_t kTimeAttackBirdStateLanding = 2u;
inline constexpr uint32_t kTimeAttackBirdStateFinished = 3u;
inline constexpr float kMinPositiveFinishSeconds = 0.001f;

// SendDamage stack copy of DamageInfo.damage_amount ([rbp-0x7c]) and GorillaBoss Eye HP ([rbx+0x2738]).
inline constexpr uintptr_t kSendDamageAmountFrame = 0x7c;
inline constexpr uintptr_t kGorillaEyeHpOffset = 0x2738;

// Reflection table offsets on game objects and handles.
inline constexpr uintptr_t kHandleAliveFlagOffset = 0x2;
inline constexpr uintptr_t kHandleObjectOffset = 0x8;
inline constexpr uintptr_t kObjectTypeInfoOffset = 0xe0;
inline constexpr uintptr_t kTypeInfoHashesOffset = 0xc0;
inline constexpr uintptr_t kTypeInfoCountOffset = 0xd8;

constexpr bool ValidTimerMultiplier(int multiplier) {
    return multiplier == 1 || multiplier == 2 || multiplier == 5 || multiplier == 10;
}

constexpr bool TimerCheatActive(bool infinite_time, int multiplier) {
    return infinite_time || (ValidTimerMultiplier(multiplier) && multiplier > 1);
}

// Infinite Time takes priority over Timer Multiplier.
constexpr float TimerDeltaScale(bool infinite_time, int multiplier) {
    if (infinite_time) return 0.0f;
    if (!ValidTimerMultiplier(multiplier) || multiplier <= 1) return 1.0f;
    return 1.0f / static_cast<float>(multiplier);
}

inline float ScaleTimerDelta(float dt, bool infinite_time, int multiplier) {
    if (!std::isfinite(dt) || dt <= 0.0f) return dt;
    if (infinite_time) return 0.0f;
    if (!ValidTimerMultiplier(multiplier) || multiplier <= 1) return dt;
    return dt / static_cast<float>(multiplier);
}

inline float AdvanceChallengeTimer(float current, float dt, bool infinite_time, int multiplier) {
    if (!std::isfinite(current) || !std::isfinite(dt) || dt <= 0.0f) return current;
    if (infinite_time) return current;
    return current + ScaleTimerDelta(dt, false, multiplier);
}

// Preserves a strictly positive finish time on Infinite Time runs using the native final-frame delta
// so downstream completion consumers never see a 0.0s sentinel result.
inline float AdvanceFinishTimer(float current, float dt, bool infinite_time, int multiplier) {
    if (!infinite_time) return AdvanceChallengeTimer(current, dt, false, multiplier);
    if (std::isfinite(current) && current > 0.0f) return current;
    if (std::isfinite(dt) && dt > 0.0f) return dt;
    return kMinPositiveFinishSeconds;
}

// Bird post-race landing (state 2) interpolates via the same FSM timer; only scale active racing (state 1).
constexpr bool ShouldScaleBirdTimer(uint32_t bird_state, bool race_active, bool infinite_time, int multiplier) {
    return bird_state == kTimeAttackBirdStateRacing && race_active && TimerCheatActive(infinite_time, multiplier);
}

// Tracks run taint and active-race state so assisted runs stay blocked even if cheats are toggled Off at 0.0s.
class LeaderboardGuard {
public:
    void OnRaceStart(uintptr_t manager, bool cheat_active) {
        manager_.store(manager, std::memory_order_relaxed);
        race_active_.store(true, std::memory_order_relaxed);
        dirty_.store(cheat_active, std::memory_order_release);
    }

    void OnTimerTick(uintptr_t manager, float current_time, bool cheat_active) {
        (void) current_time;
        const uintptr_t previous = manager_.load(std::memory_order_relaxed);
        if (manager != 0 && previous != 0 && manager != previous) {
            dirty_.store(cheat_active, std::memory_order_release);
        } else if (cheat_active) {
            dirty_.store(true, std::memory_order_release);
        }
        if (manager != 0) manager_.store(manager, std::memory_order_relaxed);
        race_active_.store(true, std::memory_order_relaxed);
    }

    void OnTimerTick(float current_time, bool cheat_active) {
        OnTimerTick(0, current_time, cheat_active);
    }

    void OnRaceFinish(uintptr_t manager, bool cheat_active) {
        if (cheat_active) dirty_.store(true, std::memory_order_release);
        if (manager != 0) manager_.store(manager, std::memory_order_relaxed);
        race_active_.store(false, std::memory_order_relaxed);
    }

    bool ShouldBlock(uintptr_t manager, bool cheat_active) const {
        if (cheat_active) return true;
        if (!dirty_.load(std::memory_order_acquire)) return false;
        const uintptr_t tracked = manager_.load(std::memory_order_relaxed);
        return manager == 0 || tracked == 0 || manager == tracked;
    }

    bool ShouldBlock(bool cheat_active) const {
        return ShouldBlock(0, cheat_active);
    }

    bool OnRecordScore(uintptr_t manager, bool cheat_active) {
        const bool block = ShouldBlock(manager, cheat_active);
        race_active_.store(false, std::memory_order_relaxed);
        dirty_.store(false, std::memory_order_release);
        return block;
    }

    void OnLevelExit() { Reset(); }

    bool Dirty() const { return dirty_.load(std::memory_order_acquire); }
    bool RaceActive() const { return race_active_.load(std::memory_order_relaxed); }
    uintptr_t Manager() const { return manager_.load(std::memory_order_relaxed); }

    void Reset() {
        dirty_.store(false, std::memory_order_release);
        race_active_.store(false, std::memory_order_relaxed);
        manager_.store(0, std::memory_order_relaxed);
    }

private:
    std::atomic<bool> dirty_{false};
    std::atomic<bool> race_active_{false};
    std::atomic<uintptr_t> manager_{0};
};

constexpr bool HasTypeHash(const uint32_t* hashes, int32_t count, uint32_t needle) {
    if (hashes == nullptr || count <= 0 || count > kMaxTypeHashes) return false;
    for (int32_t i = 0; i < count; ++i) {
        if (hashes[i] == needle) return true;
    }
    return false;
}

constexpr bool IsPlayerAttacker(const uint32_t* hashes, int32_t count) {
    return HasTypeHash(hashes, count, kTypeHashHero) || HasTypeHash(hashes, count, kTypeHashPlayer);
}

// Only hostile Enemy entities qualify; Astro, Bots, NPCs and PhysicalObjects (puzzles/props) are strictly excluded.
constexpr bool IsOneHitKillTarget(const uint32_t* hashes, int32_t count) {
    if (!HasTypeHash(hashes, count, kTypeHashEnemy)) return false;
    if (HasTypeHash(hashes, count, kTypeHashHero)) return false;
    if (HasTypeHash(hashes, count, kTypeHashPlayer)) return false;
    if (HasTypeHash(hashes, count, kTypeHashPhysicalObject)) return false;
    if (HasTypeHash(hashes, count, kTypeHashBot)) return false;
    if (HasTypeHash(hashes, count, kTypeHashLostBot)) return false;
    if (HasTypeHash(hashes, count, kTypeHashNpc)) return false;
    return true;
}

constexpr int32_t OneHitKillDamageAmount(int32_t original_damage, bool on, bool player_attacker, bool enemy_target) {
    if (!on || !player_attacker || !enemy_target || original_damage <= 0) return original_damage;
    return original_damage < kOneHitKillDamage ? kOneHitKillDamage : original_damage;
}

// Completes a valid boss weak-point hit so the game's own <= 0 check runs the native phase transition.
constexpr int32_t OneHitKillBossPartHp(int32_t hp_after_hit, bool on) {
    if (!on || hp_after_hit <= 0) return hp_after_hit;
    return 0;
}

// Verified PPSA21567 01.019.000 code windows for timer and combat detours.
inline constexpr uint8_t kTimeAttackStart21567[] = {
    0x48, 0x8b, 0x5f, 0x08,
    0xc6, 0x83, 0x64, 0x07, 0x00, 0x00, 0x00,
    0xc7, 0x83, 0x60, 0x07, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00};
inline constexpr uint8_t kTimeAttackTick21567[] = {
    0xc5, 0xfa, 0x58, 0x8b, 0x60, 0x07, 0x00, 0x00,
    0xc5, 0xfa, 0x11, 0x8b, 0x60, 0x07, 0x00, 0x00};
inline constexpr uint8_t kTimeAttackFinishTick21567[] = {
    0xc5, 0xfa, 0x58, 0x8b, 0x60, 0x07, 0x00, 0x00,
    0x48, 0x89, 0xdf,
    0xc5, 0xfa, 0x11, 0x8b, 0x60, 0x07, 0x00, 0x00,
    0xe8, 0x0c, 0xa5, 0xff, 0xff};
inline constexpr uint8_t kTimeAttackBirdTick21567[] = {
    0xc5, 0xfa, 0x10, 0x45, 0xc0,
    0xc4, 0xc1, 0x7a, 0x58, 0x86, 0x88, 0x00, 0x00, 0x00,
    0x48, 0x83, 0x7d, 0xa8, 0x00,
    0xc4, 0xc1, 0x7a, 0x11, 0x86, 0x88, 0x00, 0x00, 0x00};
inline constexpr uint8_t kTimeAttackRecordScore21567[] = {
    0xc6, 0x87, 0x93, 0x07, 0x00, 0x00, 0x01,
    0x48, 0x89, 0xfb,
    0x80, 0xbf, 0x65, 0x07, 0x00, 0x00, 0x00,
    0x74, 0x0d,
    0x48, 0x89, 0xdf,
    0xe8, 0x98, 0xdc, 0xff, 0xff,
    0xe9, 0xe8, 0x00, 0x00, 0x00};
inline constexpr uint8_t kSendDamageCopy21567[] = {
    0xc5, 0xfc, 0x10, 0x45, 0x90,
    0xc5, 0xfc, 0x10, 0x4d, 0xa4,
    0x48, 0x89, 0x9d, 0xb0, 0xfe, 0xff, 0xff,
    0xc5, 0xfc, 0x11, 0x85, 0xc0, 0xfe, 0xff, 0xff,
    0xc5, 0xfc, 0x11, 0x8d, 0xd4, 0xfe, 0xff, 0xff};
inline constexpr uint8_t kGorillaEyeHp21567[] = {
    0x41, 0x8b, 0x46, 0x28,
    0x29, 0x83, 0x38, 0x27, 0x00, 0x00,
    0x0f, 0xb6, 0x05, 0xe0, 0xde, 0xa3, 0x0b,
    0x84, 0xc0, 0x0f, 0x84, 0x7f, 0x11, 0x00, 0x00};

} // namespace astro::cheats
