#pragma once
#include "astro_nx/core.hpp"
namespace astro_nx {
// Reference interpreter for synthetic x86-64 code, not a full PS5 CPU.
struct Cpu {
  std::array<std::uint64_t,16> r{}; // Intel register numbering: RAX=0, RSP=4
  std::uint64_t ip=0, flags=2;
};
enum class Stop { Returned, Budget, Unsupported, FetchFault, StackFault };
struct RunResult { Stop stop; std::uint64_t instructions; };
// A RET to guest address zero is a harness-only return sentinel.
RunResult run_guest(GuestMap& map,Cpu& cpu,std::uint64_t max_steps) noexcept;
bool guest_self_test() noexcept;
}
