#pragma once
#include <array>
#include <cstddef>
#include <cstdint>
namespace astro_nx {
enum Permission : std::uint8_t { Read=1, Write=2, Execute=4 };
struct Region {
  std::uint64_t guest=0, length=0;
  std::uint8_t* backing=nullptr;
  std::uint8_t permissions=0;
};
// Borrowed backing storage must outlive the mapper. Never maps arbitrary host
// virtual addresses; no RWX, no overlaps, no cross-region pointer translations.
// Single-threaded prototype: synchronize externally before concurrent use.
class GuestMap {
  std::array<Region,128> regions_{};
  std::size_t count_=0;
public:
  bool map(Region r) noexcept;
  bool unmap(std::uint64_t guest) noexcept;
  std::uint8_t* resolve(std::uint64_t guest, std::size_t bytes,
                        std::uint8_t requested) const noexcept;
  bool read(std::uint64_t guest, void* out, std::size_t bytes) const noexcept;
  bool write(std::uint64_t guest, const void* in, std::size_t bytes) const noexcept;
  std::size_t count() const noexcept { return count_; }
};
enum class Pool : std::size_t { Guest, Gpu, Streaming, Runtime, Count };
class Budget {
  std::array<std::uint64_t,static_cast<std::size_t>(Pool::Count)> used_{};
  std::uint64_t limit_, total_=0, peak_=0;
public:
  explicit Budget(std::uint64_t limit):limit_(limit){}
  bool reserve(Pool p,std::uint64_t bytes) noexcept;
  bool release(Pool p,std::uint64_t bytes) noexcept;
  std::uint64_t total() const noexcept {return total_;}
  std::uint64_t peak() const noexcept {return peak_;}
  std::uint64_t remaining() const noexcept {return limit_-total_;}
};
// Diagnostic only. No PS5 code is executed by this routine.
bool self_test() noexcept;
}
