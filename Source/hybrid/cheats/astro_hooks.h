// The game code the detour cheats rely on, the profile of each supported build and the decisions the
// handlers make. RVAs are from the image base 0x3f0000; a check that fails withdraws only its own cheat.
#pragma once

#include "hybrid/cheats/astro_cheats.h"
#include "hybrid/cheats/astro_detour.h"

#include <array>
#include <atomic>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <iterator>

namespace astro::cheats {

enum class HookFeature : uint8_t { AirJumps, AirJumpHeight, NoClip, CoinMagnet };
inline constexpr size_t kHookFeatureCount = 4;

constexpr uint32_t FeatureBit(HookFeature feature) {
    return uint32_t{1} << static_cast<uint32_t>(feature);
}

constexpr const char* FeatureName(HookFeature feature) {
    switch (feature) {
    case HookFeature::AirJumps: return "air jumps";
    case HookFeature::AirJumpHeight: return "air jump height";
    case HookFeature::NoClip: return "no clip";
    case HookFeature::CoinMagnet: return "coin magnet";
    }
    return "unknown";
}

enum class HookProblem : uint8_t { None, Signature, Allocation, Generation, Protection, Installation };

constexpr const char* HookProblemText(HookProblem problem) {
    switch (problem) {
    case HookProblem::None: return "";
    case HookProblem::Signature: return "signature verification failed";
    case HookProblem::Allocation: return "stub allocation failed";
    case HookProblem::Generation: return "stub generation failed";
    case HookProblem::Protection: return "stub protection failed";
    case HookProblem::Installation: return "detour installation failed";
    }
    return "unknown";
}

// The detour feature a cheat depends on, if any.
constexpr bool HookFeatureOf(Cheat cheat, HookFeature* feature) {
    switch (cheat) {
    case Cheat::InfiniteAirJumps: *feature = HookFeature::AirJumps; return true;
    case Cheat::NoClip: *feature = HookFeature::NoClip; return true;
    case Cheat::CoinMagnet: *feature = HookFeature::CoinMagnet; return true;
    default: return false;
    }
}

struct HookCheck {
    HookFeature feature;
    ImageBytes bytes;
};

// Hero input flags the second-jump dispatcher and the hover read: the jump press of this frame and the
// button still being held (the hover ends when the held flag drops).
inline constexpr uintptr_t kHeroJumpPressed = 0x73d;
inline constexpr uintptr_t kHeroJumpHeld = 0x73e;
// HeroSecondJumpType::kHover; kDoubleJump is kSecondJumpDoubleJump.
inline constexpr int32_t kSecondJumpHover = 1;

// PriCoin::CheckPlayerGot keeps the coin position at [rbp-0x60] and the squared reach (hero radius
// plus coin radius) at [rbp-0x40] when it compares them with the hero position in xmm0.
inline constexpr uintptr_t kCoinPositionFrame = 0x60;
inline constexpr uintptr_t kCoinReachFrame = 0x40;

// PriCoin's methods and their vtable slots: a coin is recognised by all three.
struct CoinLayout {
    uint32_t get_position_rva;
    uint32_t set_position_rva;
    uint32_t check_player_got_rva;
    uint32_t get_position_slot;
    uint32_t set_position_slot;
    uint32_t check_player_got_slot;
};

inline constexpr CoinLayout kCoin21567{0x0033ccd0u, 0x0033ccf0u, 0x05d0e080u, 0x108, 0x110, 0x298};
inline constexpr CoinLayout kCoin21564{0x0033c770u, 0x0033c790u, 0x05d35e30u, 0x100, 0x108, 0x288};

// The target position the hero's collision step was given sits at [rbp-0x140] until its resolver calls
// return; the resolver slides the velocity at controller+0x60 along the same hits.
inline constexpr uintptr_t kHeroCollisionRequested = 0x140;
inline constexpr uintptr_t kControllerVelocity = 0x60;

inline constexpr uint32_t kDoubleJumpRva = 0x0f2a8928u;
inline constexpr uint32_t kDoubleJumpHash = ParamHash("DoubleJump");
inline constexpr uint32_t kVelocityYHash = ParamHash("VelocityY");

inline constexpr uint8_t kAirJumpGate[] = {0x41, 0x80, 0xbf, 0x3d, 0x07, 0x00, 0x00, 0x00, 0x75, 0x05, 0x45, 0x84, 0xf6, 0x75, 0x12};
inline constexpr uint8_t kDispatcherHero[] = {0x4c, 0x8b, 0x7f, 0x08};
inline constexpr uint8_t kSecondJumpTypeCall[] = {0xe8, 0x7a, 0x03, 0x00, 0x00};
inline constexpr uint8_t kHoverHeldCheck[] = {0x41, 0x80, 0xbd, 0x3e, 0x07, 0x00, 0x00, 0x00, 0x75, 0x13};
inline constexpr uint8_t kStoreMemberR15At50[] = {0x4d, 0x89, 0x7e, 0x50};
inline constexpr uint8_t kVelocityYGetter[] = {0x48, 0x8b, 0x05, 0x7e, 0xbf, 0xf3, 0x0a, 0x48, 0x8b, 0x40, 0x50, 0xf6, 0x40, 0x25, 0x01};
// The hero's collision step (the function at 0x060f8490) takes the target position of this frame by pointer
// and returns it clipped by what it hit; Y is up. Each window below is code of that path.
inline constexpr uint8_t kHeroVelocityRead[] = {
    0xc5, 0xf8, 0x10, 0x8b, 0x90, 0x0c, 0x00, 0x00, 0xc5, 0xfa, 0x10, 0x93, 0x94, 0x0c, 0x00, 0x00, 0x48, 0x89, 0xdf, 0xc5,
    0xfa, 0x11, 0x85, 0x2c, 0xff, 0xff, 0xff, 0xc5, 0xf8, 0x11, 0x8d, 0x30, 0xff, 0xff, 0xff, 0xc5, 0xfa, 0x11, 0x95, 0x00,
    0xff, 0xff, 0xff};
inline constexpr uint8_t kHeroCollisionCall[] = {
    0x4c, 0x8d, 0x65, 0x90, 0x48, 0x8d, 0x95, 0x30, 0xff, 0xff, 0xff, 0x48, 0x8d, 0x8d, 0x40, 0xff, 0xff, 0xff, 0x48, 0x89,
    0xdf, 0x4c, 0x89, 0xfe, 0x48, 0xc7, 0x45, 0xb0, 0x00, 0x00, 0x00, 0x00, 0xc7, 0x45, 0xb8, 0x00, 0x00, 0x00, 0x00, 0x4d,
    0x89, 0xe0, 0xe8, 0x16, 0x0a, 0x00, 0x00};
inline constexpr uint8_t kHeroVelocityPointer[] = {
    0x48, 0x8d, 0x83, 0x90, 0x0c, 0x00, 0x00, 0x48, 0x89, 0x85, 0x10, 0xff, 0xff, 0xff};
inline constexpr uint8_t kHeroVelocityWriteBack[] = {
    0xc5, 0xf8, 0x10, 0x85, 0x30, 0xff, 0xff, 0xff, 0x48, 0x8b, 0x85, 0x10, 0xff, 0xff, 0xff, 0x48, 0x8b, 0x9d, 0xe0, 0xfe,
    0xff, 0xff, 0xc5, 0xf8, 0x11, 0x00, 0x48, 0x85, 0xdb, 0x74, 0x41, 0x48, 0x8d, 0x7b, 0x08};
inline constexpr uint8_t kHeroCollisionArguments[] = {
    0x4c, 0x89, 0x85, 0xc0, 0xfe, 0xff, 0xff, 0x48, 0x89, 0x8d, 0xb0, 0xfe, 0xff, 0xff, 0x48, 0x89, 0xb5, 0xb8, 0xfe, 0xff,
    0xff, 0x49, 0x89, 0xd6, 0x48, 0x89, 0xfb};
inline constexpr uint8_t kHeroCollisionSetup[] = {
    0xc4, 0xc1, 0x78, 0x10, 0x06, 0x49, 0x89, 0xdc, 0x48, 0x8b, 0x9d, 0xb8, 0xfe, 0xff, 0xff, 0x4c, 0x89, 0xf1, 0x4d, 0x89,
    0xf7, 0x4c, 0x8b, 0xb5, 0xb0, 0xfe, 0xff, 0xff, 0x48, 0x8d, 0xb5, 0xd0, 0xfe, 0xff, 0xff, 0x4c, 0x89, 0xef, 0x48, 0x89,
    0xda, 0x4d, 0x89, 0xf0, 0xc5, 0xf8, 0x29, 0x85, 0xc0, 0xfe, 0xff, 0xff, 0xe8, 0xb4, 0xc0, 0xf4, 0xfc, 0x4c, 0x89, 0xef,
    0x48, 0x8d, 0xb5, 0xd0, 0xfe, 0xff, 0xff, 0x48, 0x89, 0xda, 0x4c, 0x89, 0xf9, 0x4d, 0x89, 0xf0, 0xe8, 0x9c, 0xc0, 0xf4,
    0xfc};
inline constexpr uint8_t kHeroCollisionResolve[] = {
    0x4c, 0x89, 0xef, 0x48, 0x8d, 0xb5, 0xd0, 0xfe, 0xff, 0xff, 0x48, 0x89, 0xda, 0x4c, 0x89, 0xf9, 0x4d, 0x89, 0xf0, 0xe8,
    0x84, 0xc0, 0xf4, 0xfc, 0xc4, 0xc1, 0x78, 0x10, 0x07, 0xc5, 0xf8, 0x5c, 0x85, 0xc0, 0xfe, 0xff, 0xff, 0xc4, 0xc1, 0x78,
    0x11, 0x84, 0x24, 0x70, 0x17, 0x00, 0x00, 0xc5, 0xf8, 0x57, 0xc0, 0xc4, 0xc1, 0x78, 0x11, 0x84, 0x24, 0x50, 0x17, 0x00,
    0x00, 0x45, 0x0f, 0xb6, 0xb4, 0x24, 0xc4, 0x16, 0x00, 0x00};
// lea rax, [r12+0x60] / mov [rbp-0x328], rax in the resolver (r12 = rdi, the controller): its velocity.
inline constexpr uint8_t kResolverVelocity[] = {0x49, 0x8d, 0x44, 0x24, 0x60, 0x48, 0x89, 0x85, 0xd8, 0xfc, 0xff, 0xff};
inline constexpr uint8_t kCoinPositionStore[] = {
    0x48, 0x8b, 0x03, 0x48, 0x89, 0xdf, 0xff, 0x90, 0x08, 0x01, 0x00, 0x00, 0x48, 0x89, 0xd9, 0xc5, 0xf8, 0x29, 0x45, 0xa0};
// reach^2 into [rbp-0x40], hero position from vfunc 0x2a8, then hero - coin and the strict reach test.
inline constexpr uint8_t kCoinReachTest[] = {
    0xc5, 0xfa, 0x58, 0x45, 0xc0, 0x49, 0x8b, 0x7f, 0x08, 0x48, 0x8b, 0x07, 0xc5, 0xfa, 0x59, 0xc0, 0xc5, 0xfa, 0x11, 0x45,
    0xc0, 0xff, 0x90, 0xa8, 0x02, 0x00, 0x00, 0xc5, 0xf8, 0x5c, 0x45, 0xa0, 0xc5, 0xfa, 0x10, 0x55, 0xc0, 0x45, 0x31, 0xf6,
    0xc5, 0xf8, 0x59, 0xc0, 0xc5, 0xfa, 0x16, 0xc8, 0xc5, 0xfa, 0x58, 0xc9, 0xc5, 0xf9, 0xc6, 0xc0, 0x01, 0xc5, 0xfa, 0x58,
    0xc1, 0xc5, 0xf8, 0x2e, 0xd0, 0x0f, 0x86, 0x3c, 0xff, 0xff, 0xff};
// SetPosition(this, const vec4*): writes this+0x170, marks it dirty and propagates through the hierarchy.
inline constexpr uint8_t kCoinSetPosition[] = {
    0xc6, 0x87, 0x32, 0x03, 0x00, 0x00, 0x00, 0xc5, 0xf8, 0x10, 0x06, 0x80, 0xbf, 0x2f, 0x03, 0x00, 0x00, 0x00, 0x75, 0x23,
    0xc5, 0xf8, 0xc2, 0x8f, 0x70, 0x01, 0x00, 0x00, 0x00, 0xc5, 0xfa, 0x16, 0xd1, 0xc5, 0xf1, 0xc6, 0xd9, 0x03, 0xc5, 0xe8,
    0x54, 0xd3, 0xc5, 0xe8, 0x54, 0xc9, 0xc5, 0xf9, 0x7e, 0xc8, 0xa8, 0x01, 0x74, 0x01, 0xc3, 0xc5, 0xf8, 0x11, 0x87, 0x70,
    0x01, 0x00, 0x00, 0xc6, 0x87, 0x2f, 0x03, 0x00, 0x00, 0x01, 0x31, 0xf6, 0x31, 0xd2, 0xe9, 0xe1, 0x4c, 0xff, 0xff};
inline constexpr uint8_t kCoinGetPosition[] = {
    0x55, 0x48, 0x89, 0xe5, 0x48, 0x8b, 0x07, 0xff, 0x90, 0xf8, 0x00, 0x00, 0x00, 0xc5, 0xf8, 0x10, 0x40, 0x30, 0x5d, 0xc3};

inline constexpr HookCheck kHookChecks[] = {
    {HookFeature::AirJumps, {"Air-jump press gate", 0x06144e13u, kAirJumpGate, 0}},
    {HookFeature::AirJumps, {"Second jump dispatcher hero", 0x06144d8eu, kDispatcherHero, 0}},
    {HookFeature::AirJumps, {"Second jump type call", 0x06144e71u, kSecondJumpTypeCall, 0}},
    {HookFeature::AirJumps, {"Hover held flag", 0x061aaa4fu, kHoverHeldCheck, 0}},
    {HookFeature::AirJumpHeight, {"DoubleJump global store", 0x01d489c0u, kStoreR14, kDoubleJumpRva}},
    {HookFeature::AirJumpHeight, {"DoubleJump.VelocityY float node", 0x01d48967u, kFloatNodeKind, 0}},
    {HookFeature::AirJumpHeight, {"DoubleJump.VelocityY member", 0x01d48993u, kStoreMemberR15At50, 0}},
    {HookFeature::AirJumpHeight, {"DoubleJump.VelocityY getter", 0x0436c9a3u, kVelocityYGetter, 0}},
    {HookFeature::NoClip, {"Hero velocity read", 0x060f71edu, kHeroVelocityRead, 0}},
    {HookFeature::NoClip, {"Hero collision call", 0x060f7a4bu, kHeroCollisionCall, 0}},
    {HookFeature::NoClip, {"Hero velocity pointer", 0x060f7b6fu, kHeroVelocityPointer, 0}},
    {HookFeature::NoClip, {"Hero velocity write-back", 0x060f80ebu, kHeroVelocityWriteBack, 0}},
    {HookFeature::NoClip, {"Hero collision arguments", 0x060f84bbu, kHeroCollisionArguments, 0}},
    {HookFeature::NoClip, {"Hero collision setup", 0x060f8c43u, kHeroCollisionSetup, 0}},
    {HookFeature::NoClip, {"Hero collision resolve", 0x060f8c94u, kHeroCollisionResolve, 0}},
    {HookFeature::NoClip, {"Collision resolver velocity", 0x0304534eu, kResolverVelocity, 0}},
    {HookFeature::CoinMagnet, {"Coin position store", 0x05d0e0d5u, kCoinPositionStore, 0}},
    {HookFeature::CoinMagnet, {"Coin reach test", 0x05d0e1ecu, kCoinReachTest, 0}},
    {HookFeature::CoinMagnet, {"Coin SetPosition", kCoin21567.set_position_rva, kCoinSetPosition, 0}},
    {HookFeature::CoinMagnet, {"Coin GetPosition", kCoin21567.get_position_rva, kCoinGetPosition, 0}},
};

inline constexpr uint32_t kDoubleJumpRva21564 = 0x0ebe0580u;
inline constexpr uint8_t kVelocityYGetter21564[] = {0x48, 0x8b, 0x05, 0x36, 0x9f, 0x87, 0x0a, 0x48, 0x8b, 0x40, 0x50, 0xf6, 0x40, 0x25, 0x01};
inline constexpr uint8_t kHeroVelocityRead21564[] = {
    0xc5, 0xf8, 0x10, 0x8b, 0x80, 0x0c, 0x00, 0x00, 0xc5, 0xfa, 0x10, 0x93, 0x84, 0x0c, 0x00, 0x00, 0x48, 0x89, 0xdf, 0xc5,
    0xfa, 0x11, 0x85, 0x2c, 0xff, 0xff, 0xff, 0xc5, 0xf8, 0x11, 0x8d, 0x30, 0xff, 0xff, 0xff, 0xc5, 0xfa, 0x11, 0x95, 0x00,
    0xff, 0xff, 0xff};
inline constexpr uint8_t kHeroVelocityPointer21564[] = {
    0x48, 0x8d, 0x83, 0x80, 0x0c, 0x00, 0x00, 0x48, 0x89, 0x85, 0x10, 0xff, 0xff, 0xff};
inline constexpr uint8_t kHeroCollisionSetup21564[] = {
    0xc4, 0xc1, 0x78, 0x10, 0x06, 0x49, 0x89, 0xdc, 0x48, 0x8b, 0x9d, 0xb8, 0xfe, 0xff, 0xff, 0x4c, 0x89, 0xf1, 0x4d, 0x89,
    0xf7, 0x4c, 0x8b, 0xb5, 0xb0, 0xfe, 0xff, 0xff, 0x48, 0x8d, 0xb5, 0xd0, 0xfe, 0xff, 0xff, 0x4c, 0x89, 0xef, 0x48, 0x89,
    0xda, 0x4d, 0x89, 0xf0, 0xc5, 0xf8, 0x29, 0x85, 0xc0, 0xfe, 0xff, 0xff, 0xe8, 0x54, 0x3f, 0xec, 0xfc, 0x4c, 0x89, 0xef,
    0x48, 0x8d, 0xb5, 0xd0, 0xfe, 0xff, 0xff, 0x48, 0x89, 0xda, 0x4c, 0x89, 0xf9, 0x4d, 0x89, 0xf0, 0xe8, 0x3c, 0x3f, 0xec,
    0xfc};
inline constexpr uint8_t kHeroCollisionResolve21564[] = {
    0x4c, 0x89, 0xef, 0x48, 0x8d, 0xb5, 0xd0, 0xfe, 0xff, 0xff, 0x48, 0x89, 0xda, 0x4c, 0x89, 0xf9, 0x4d, 0x89, 0xf0, 0xe8,
    0x24, 0x3f, 0xec, 0xfc, 0xc4, 0xc1, 0x78, 0x10, 0x07, 0xc5, 0xf8, 0x5c, 0x85, 0xc0, 0xfe, 0xff, 0xff, 0xc4, 0xc1, 0x78,
    0x11, 0x84, 0x24, 0x50, 0x17, 0x00, 0x00, 0xc5, 0xf8, 0x57, 0xc0, 0xc4, 0xc1, 0x78, 0x11, 0x84, 0x24, 0x30, 0x17, 0x00,
    0x00, 0x45, 0x0f, 0xb6, 0xb4, 0x24, 0xa4, 0x16, 0x00, 0x00};
inline constexpr uint8_t kCoinPositionStore21564[] = {
    0x48, 0x8b, 0x03, 0x48, 0x89, 0xdf, 0xff, 0x90, 0x00, 0x01, 0x00, 0x00, 0x48, 0x89, 0xd9, 0xc5, 0xf8, 0x29, 0x45, 0xa0};
inline constexpr uint8_t kCoinReachTest21564[] = {
    0xc5, 0xfa, 0x58, 0x45, 0xc0, 0x49, 0x8b, 0x7f, 0x08, 0x48, 0x8b, 0x07, 0xc5, 0xfa, 0x59, 0xc0, 0xc5, 0xfa, 0x11, 0x45,
    0xc0, 0xff, 0x90, 0x98, 0x02, 0x00, 0x00, 0xc5, 0xf8, 0x5c, 0x45, 0xa0, 0xc5, 0xfa, 0x10, 0x55, 0xc0, 0x45, 0x31, 0xf6,
    0xc5, 0xf8, 0x59, 0xc0, 0xc5, 0xfa, 0x16, 0xc8, 0xc5, 0xfa, 0x58, 0xc9, 0xc5, 0xf9, 0xc6, 0xc0, 0x01, 0xc5, 0xfa, 0x58,
    0xc1, 0xc5, 0xf8, 0x2e, 0xd0, 0x0f, 0x86, 0x3c, 0xff, 0xff, 0xff};
inline constexpr uint8_t kCoinSetPosition21564[] = {
    0xc6, 0x87, 0x32, 0x03, 0x00, 0x00, 0x00, 0xc5, 0xf8, 0x10, 0x06, 0x80, 0xbf, 0x2f, 0x03, 0x00, 0x00, 0x00, 0x75, 0x23,
    0xc5, 0xf8, 0xc2, 0x8f, 0x70, 0x01, 0x00, 0x00, 0x00, 0xc5, 0xfa, 0x16, 0xd1, 0xc5, 0xf1, 0xc6, 0xd9, 0x03, 0xc5, 0xe8,
    0x54, 0xd3, 0xc5, 0xe8, 0x54, 0xc9, 0xc5, 0xf9, 0x7e, 0xc8, 0xa8, 0x01, 0x74, 0x01, 0xc3, 0xc5, 0xf8, 0x11, 0x87, 0x70,
    0x01, 0x00, 0x00, 0xc6, 0x87, 0x2f, 0x03, 0x00, 0x00, 0x01, 0x31, 0xf6, 0x31, 0xd2, 0xe9, 0xf1, 0x4c, 0xff, 0xff};
inline constexpr uint8_t kCoinGetPosition21564[] = {
    0x55, 0x48, 0x89, 0xe5, 0x48, 0x8b, 0x07, 0xff, 0x90, 0xf0, 0x00, 0x00, 0x00, 0xc5, 0xf8, 0x10, 0x40, 0x30, 0x5d, 0xc3};

inline constexpr HookCheck kHookChecks21564[] = {
    {HookFeature::AirJumps, {"Air-jump press gate", 0x06171c43u, kAirJumpGate, 0}},
    {HookFeature::AirJumps, {"Second jump dispatcher hero", 0x06171bbeu, kDispatcherHero, 0}},
    {HookFeature::AirJumps, {"Second jump type call", 0x06171ca1u, kSecondJumpTypeCall, 0}},
    {HookFeature::AirJumps, {"Hover held flag", 0x061d75fau, kHoverHeldCheck, 0}},
    {HookFeature::AirJumpHeight, {"DoubleJump global store", 0x02146e50u, kStoreR14, kDoubleJumpRva21564}},
    {HookFeature::AirJumpHeight, {"DoubleJump.VelocityY float node", 0x02146df7u, kFloatNodeKind, 0}},
    {HookFeature::AirJumpHeight, {"DoubleJump.VelocityY member", 0x02146e23u, kStoreMemberR15At50, 0}},
    {HookFeature::AirJumpHeight, {"DoubleJump.VelocityY getter", 0x04366643u, kVelocityYGetter21564, 0}},
    {HookFeature::NoClip, {"Hero velocity read", 0x06126a5du, kHeroVelocityRead21564, 0}},
    {HookFeature::NoClip, {"Hero collision call", 0x061272bbu, kHeroCollisionCall, 0}},
    {HookFeature::NoClip, {"Hero velocity pointer", 0x061273dfu, kHeroVelocityPointer21564, 0}},
    {HookFeature::NoClip, {"Hero velocity write-back", 0x0612795bu, kHeroVelocityWriteBack, 0}},
    {HookFeature::NoClip, {"Hero collision arguments", 0x06127d2bu, kHeroCollisionArguments, 0}},
    {HookFeature::NoClip, {"Hero collision setup", 0x061284b3u, kHeroCollisionSetup21564, 0}},
    {HookFeature::NoClip, {"Hero collision resolve", 0x06128504u, kHeroCollisionResolve21564, 0}},
    {HookFeature::NoClip, {"Collision resolver velocity", 0x02feca7eu, kResolverVelocity, 0}},
    {HookFeature::CoinMagnet, {"Coin position store", 0x05d35e85u, kCoinPositionStore21564, 0}},
    {HookFeature::CoinMagnet, {"Coin reach test", 0x05d35f9cu, kCoinReachTest21564, 0}},
    {HookFeature::CoinMagnet, {"Coin SetPosition", kCoin21564.set_position_rva, kCoinSetPosition21564, 0}},
    {HookFeature::CoinMagnet, {"Coin GetPosition", kCoin21564.get_position_rva, kCoinGetPosition21564, 0}},
};
static_assert(std::size(kHookChecks21564) == std::size(kHookChecks));

enum class HookId : uint8_t { AirJumpGate, AirJumpType, NoClipCollision, CoinMagnet, NoClipVelocity };
inline constexpr size_t kHookCount = 5;

struct HookSite {
    const char* name;
    HookFeature feature;
    detour::Site site;
};

// Each site is one instruction of a checked window above, inside one aligned 16-byte block.
inline constexpr HookSite kHookSites[] = {
    {"air-jump gate", HookFeature::AirJumps, {0x06144e13u, 8, -1, 0, {0x41, 0x80, 0xbf, 0x3d, 0x07, 0x00, 0x00, 0x00}}},
    {"air-jump type", HookFeature::AirJumps, {0x06144e71u, 5, -1, 1, {0xe8, 0x7a, 0x03, 0x00, 0x00}}},
    {"no-clip collision", HookFeature::NoClip, {0x060f8cb1u, 8, -1, 0, {0xc5, 0xf8, 0x5c, 0x85, 0xc0, 0xfe, 0xff, 0xff}}},
    {"coin magnet", HookFeature::CoinMagnet, {0x05d0e207u, 5, -1, 0, {0xc5, 0xf8, 0x5c, 0x45, 0xa0}}},
    {"no-clip velocity", HookFeature::NoClip, {0x060f8c43u, 5, -1, 0, {0xc4, 0xc1, 0x78, 0x10, 0x06}}},
};
static_assert(std::size(kHookSites) == kHookCount);

inline constexpr HookSite kHookSites21564[] = {
    {"air-jump gate", HookFeature::AirJumps, {0x06171c43u, 8, -1, 0, {0x41, 0x80, 0xbf, 0x3d, 0x07, 0x00, 0x00, 0x00}}},
    {"air-jump type", HookFeature::AirJumps, {0x06171ca1u, 5, -1, 1, {0xe8, 0x7a, 0x03, 0x00, 0x00}}},
    {"no-clip collision", HookFeature::NoClip, {0x06128521u, 8, -1, 0, {0xc5, 0xf8, 0x5c, 0x85, 0xc0, 0xfe, 0xff, 0xff}}},
    {"coin magnet", HookFeature::CoinMagnet, {0x05d35fb7u, 5, -1, 0, {0xc5, 0xf8, 0x5c, 0x45, 0xa0}}},
    {"no-clip velocity", HookFeature::NoClip, {0x061284b3u, 5, -1, 0, {0xc4, 0xc1, 0x78, 0x10, 0x06}}},
};
static_assert(std::size(kHookSites21564) == kHookCount);

// Everything the runtime needs to know about one build; the cheat logic is shared.
struct BuildProfile {
    std::string_view title;
    std::string_view version_prefix;
    std::span<const ImageBytes> image_checks;
    BuildGlobals globals;
    uint32_t double_jump;
    std::span<const HookCheck> hook_checks;
    std::span<const HookSite> sites;
    CoinLayout coin;
};

inline constexpr BuildProfile kProfiles[] = {
    {"PPSA21567", "01.019", kImageChecks, kGlobals21567, kDoubleJumpRva, kHookChecks, kHookSites, kCoin21567},
    {"PPSA21564", "01.007", kImageChecks21564, kGlobals21564, kDoubleJumpRva21564, kHookChecks21564, kHookSites21564,
     kCoin21564},
};

constexpr const BuildProfile* ProfileFor(std::string_view title, std::string_view version) {
    for (const BuildProfile& profile : kProfiles) {
        if (title != profile.title || version.size() < profile.version_prefix.size()) continue;
        if (version.substr(0, profile.version_prefix.size()) == profile.version_prefix) return &profile;
    }
    return nullptr;
}

constexpr const HookSite& Site(const BuildProfile& profile, HookId id) {
    return profile.sites[static_cast<size_t>(id)];
}

constexpr bool SiteInsideCheck(const BuildProfile& profile, const HookSite& hook) {
    for (const HookCheck& check : profile.hook_checks) {
        if (check.feature != hook.feature || hook.site.rva < check.bytes.rva ||
            hook.site.rva + hook.site.length > check.bytes.rva + check.bytes.bytes.size()) {
            continue;
        }
        bool same = true;
        for (size_t i = 0; i < hook.site.length; ++i) {
            if (check.bytes.bytes[hook.site.rva - check.bytes.rva + i] != hook.site.original[i]) same = false;
        }
        if (same) return true;
    }
    return false;
}

// Every site is inside a verified window of its own feature and one aligned block, the sites keep their
// order and feature, each table matches the other build's row for row, and every supported build has
// exactly one profile with every cheat.
constexpr bool ProfileConsistent(const BuildProfile& profile) {
    if (profile.sites.size() != kHookCount || profile.image_checks.size() != std::size(kImageChecks) ||
        profile.hook_checks.size() != std::size(kHookChecks)) {
        return false;
    }
    for (size_t i = 0; i < kHookCount; ++i) {
        const HookSite& hook = profile.sites[i];
        if (hook.feature != kHookSites[i].feature || !SiteInsideCheck(profile, hook) ||
            (hook.site.rva % detour::kAtomicBlock) + hook.site.length > detour::kAtomicBlock) {
            return false;
        }
    }
    for (size_t i = 0; i < profile.hook_checks.size(); ++i) {
        if (profile.hook_checks[i].feature != kHookChecks[i].feature) return false;
    }
    return true;
}

constexpr bool ProfilesMatchBuilds() {
    for (const BuildProfile& profile : kProfiles) {
        if (!ProfileConsistent(profile) || SupportedForBuild(profile.title, profile.version_prefix) != kAllCheats) return false;
    }
    for (const BuildSupport& build : kBuilds) {
        if (ProfileFor(build.title, build.version_prefix) == nullptr) return false;
    }
    return std::size(kProfiles) == std::size(kBuilds);
}
static_assert(ProfilesMatchBuilds());

// Air jumps: a mid-air press is a double jump; holding on after it hands over to the native hover, once
// per press. The dispatcher passes the gate on every air-state check, so this sees each frame.
enum class AirJumpAction : uint8_t { None, DoubleJump, Hover };

inline constexpr int64_t kAirJumpHoverAfterMs = 250;

struct AirJumpTracker {
    uintptr_t hero = 0;
    int64_t press_ms = 0;
    bool armed = false;
    bool hovered = false;

    AirJumpAction Decide(uintptr_t current_hero, bool pressed, bool held, int64_t now_ms, int64_t hover_after_ms) {
        if (current_hero != hero) *this = AirJumpTracker{current_hero};
        if (pressed) {
            armed = true;
            hovered = false;
            press_ms = now_ms;
            return AirJumpAction::DoubleJump;
        }
        if (!held) {
            armed = false;
            return AirJumpAction::None;
        }
        if (armed && !hovered && now_ms - press_ms >= hover_after_ms) {
            hovered = true;
            return AirJumpAction::Hover;
        }
        return AirJumpAction::None;
    }
};

// Coin magnet: a coin within reach x range of the hero is moved part of the way each time the game
// checks it, through its own SetPosition, until the game's own reach test collects it.
struct Vec4 {
    float x, y, z, w;
};

// Game position and velocity vectors carry an unused fourth lane; non-finite bits there are padding,
// so only the three spatial lanes are validated.
inline bool Finite(const Vec4& v) {
    return std::isfinite(v.x) && std::isfinite(v.y) && std::isfinite(v.z);
}

// No Clip: `before` is what the hero's collision step was given, `after` what it returned clipped by the
// hits. Horizontal lanes stay what the player asked for; vertical and padding lanes stay the game's.
struct NoClipStep {
    Vec4 value;
    bool lateral_ignored;
};

inline constexpr float kNoClipEpsilon = 1.0e-5f;

constexpr NoClipStep NoClipResolve(const Vec4& before, const Vec4& after) {
    const auto differs = [](float a, float b) { return a - b > kNoClipEpsilon || b - a > kNoClipEpsilon; };
    return {{before.x, after.y, before.z, after.w}, differs(after.x, before.x) || differs(after.z, before.z)};
}

// A slide along each plane hit (v - n(n.v)) never lengthens the velocity; a longer one stays the game's.
constexpr NoClipStep NoClipVelocity(const Vec4& before, const Vec4& after) {
    const float was = before.x * before.x + before.y * before.y + before.z * before.z;
    const float now = after.x * after.x + after.y * after.y + after.z * after.z;
    if (now > was * 1.0001f + kNoClipEpsilon) return {after, false};
    return NoClipResolve(before, after);
}

enum class NoClipFrame : uint8_t { Missing, Changed, Found };

// The velocity each running collision step started with, keyed by its frame, controller and target.
class NoClipFrames {
public:
    static constexpr size_t kCapacity = 8;

    void Save(uintptr_t frame, uintptr_t controller, const Vec4& velocity, const Vec4& target) {
        if (frame == 0 || controller == 0) return;
        Entry* entry = Find(frame, controller);
        if (entry == nullptr) {
            entry = &entries_[next_];
            next_ = (next_ + 1) % kCapacity;
        }
        *entry = Entry{frame, controller, velocity, target};
    }

    // Changed: the step's target is not the one captured, so the saved velocity belongs to another step.
    NoClipFrame Take(uintptr_t frame, uintptr_t controller, const Vec4& target, Vec4* velocity) {
        Entry* entry = Find(frame, controller);
        if (entry == nullptr) return NoClipFrame::Missing;
        const bool same = SameSpatial(entry->target, target);
        if (same) *velocity = entry->velocity;
        *entry = Entry{};
        return same ? NoClipFrame::Found : NoClipFrame::Changed;
    }

    void Drop(uintptr_t frame, uintptr_t controller) {
        if (Entry* entry = Find(frame, controller)) *entry = Entry{};
    }

    void DropFrame(uintptr_t frame) {
        if (frame == 0) return;
        for (Entry& entry : entries_) {
            if (entry.frame == frame) entry = Entry{};
        }
    }

    void Clear() {
        for (Entry& entry : entries_) entry.frame = 0;
        next_ = 0;
    }

    size_t Count() const {
        size_t count = 0;
        for (const Entry& entry : entries_) count += entry.frame != 0 ? 1 : 0;
        return count;
    }

private:
    struct Entry {
        uintptr_t frame;
        uintptr_t controller;
        Vec4 velocity;
        Vec4 target;
    };

    static bool SameSpatial(const Vec4& a, const Vec4& b) {
        return a.x == b.x && a.y == b.y && a.z == b.z;
    }

    Entry* Find(uintptr_t frame, uintptr_t controller) {
        if (frame == 0) return nullptr;
        for (Entry& entry : entries_) {
            if (entry.frame == frame && entry.controller == controller) return &entry;
        }
        return nullptr;
    }

    std::array<Entry, kCapacity> entries_{};
    size_t next_ = 0;
};

struct MagnetTuning {
    float range = 10.0f;   // x the coin's own reach
    float pull = 0.25f;    // of the remaining distance per check
    float min_step = 0.3f; // x reach, so the last stretch does not crawl
};

enum class MagnetResult : uint8_t { None, Moved, Restored };

class MagnetTable {
public:
    static constexpr size_t kCapacity = 128;

    // `now` counts runtime ticks. A coin the game placed somewhere else since the last move is the game's.
    MagnetResult Step(uintptr_t coin, uintptr_t vtable, const Vec4& position, const Vec4& hero, float reach_sq, bool on,
                      uint64_t now, const MagnetTuning& tuning, Vec4* out) {
        Entry* entry = Find(coin);
        if (entry != nullptr && entry->vtable != vtable) {
            Remove(entry);
            entry = nullptr;
        }
        if (!on) {
            if (entry == nullptr) return MagnetResult::None;
            const bool ours = Same(position, entry->last);
            const Vec4 origin = entry->origin;
            Remove(entry);
            if (!ours) return MagnetResult::None;
            *out = origin;
            return MagnetResult::Restored;
        }
        if (!(reach_sq > 0.0f) || !std::isfinite(reach_sq) || !Finite(position) || !Finite(hero)) return MagnetResult::None;
        Vec4 start = position;
        if (entry != nullptr) {
            entry->seen = now;
            if (Distance2(entry->last, hero) < Distance2(position, hero)) start = entry->last;
        }
        const float distance2 = Distance2(start, hero);
        const float reach = std::sqrt(reach_sq);
        const float range = reach * tuning.range;
        if (distance2 >= range * range) return MagnetResult::None;
        if (distance2 < reach_sq) {
            if (Same(start, position)) return MagnetResult::None;
            *out = start;
            return MagnetResult::Moved;
        }
        const float distance = std::sqrt(distance2);
        const float step = std::fmax(distance * tuning.pull, reach * tuning.min_step);
        const float left = std::fmax(distance - step, reach * 0.5f);
        const float k = (distance - left) / distance;
        const Vec4 moved{start.x + (hero.x - start.x) * k, start.y + (hero.y - start.y) * k,
                         start.z + (hero.z - start.z) * k, position.w};
        if (entry == nullptr) {
            if (count_ == kCapacity) return MagnetResult::None;
            entry = &entries_[count_++];
            *entry = Entry{coin, vtable, position, moved, now};
        }
        entry->last = moved;
        entry->seen = now;
        *out = moved;
        return MagnetResult::Moved;
    }

    // Forgets coins the game has not checked for `max_age` ticks: collected, unloaded or culled. Only the
    // table changes; nothing is read from a coin that may be gone.
    void Purge(uint64_t now, uint64_t max_age) {
        for (size_t i = 0; i < count_;) {
            if (entries_[i].seen + max_age < now) {
                entries_[i] = entries_[--count_];
            } else {
                ++i;
            }
        }
    }

    void Clear() { count_ = 0; }
    size_t Count() const { return count_; }

private:
    struct Entry {
        uintptr_t coin;
        uintptr_t vtable;
        Vec4 origin;
        Vec4 last;
        uint64_t seen;
    };

    static bool Same(const Vec4& a, const Vec4& b) { return std::memcmp(&a, &b, sizeof(float) * 3) == 0; }
    static bool Finite(const Vec4& v) { return std::isfinite(v.x) && std::isfinite(v.y) && std::isfinite(v.z); }
    static float Distance2(const Vec4& a, const Vec4& b) {
        const float x = a.x - b.x;
        const float y = a.y - b.y;
        const float z = a.z - b.z;
        return x * x + y * y + z * z;
    }

    Entry* Find(uintptr_t coin) {
        for (size_t i = 0; i < count_; ++i) {
            if (entries_[i].coin == coin) return &entries_[i];
        }
        return nullptr;
    }

    void Remove(Entry* entry) { *entry = entries_[--count_]; }

    std::array<Entry, kCapacity> entries_{};
    size_t count_ = 0;
};

// A short lock for state the game threads share inside handlers; holders never block or call out.
class SpinLock {
public:
    void lock() {
        while (flag_.exchange(true, std::memory_order_acquire)) {
            while (flag_.load(std::memory_order_relaxed)) {
            }
        }
    }
    void unlock() { flag_.store(false, std::memory_order_release); }

private:
    std::atomic<bool> flag_{false};
};

} // namespace astro::cheats
