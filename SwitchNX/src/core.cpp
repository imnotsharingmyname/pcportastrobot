#include "astro_nx/core.hpp"
#include <cstring>
#include <limits>
namespace astro_nx {
static bool valid_permissions(std::uint8_t p) noexcept {
  return p && !(p & ~7u) && !((p & Write) && (p & Execute));
}
bool GuestMap::map(Region r) noexcept {
  if (!r.backing || !r.length || r.length>std::numeric_limits<std::size_t>::max()
      || r.length>UINT64_MAX-r.guest || !valid_permissions(r.permissions)
      || count_==regions_.size()) return false;
  for(std::size_t i=0;i<count_;++i) {
    const auto& a=regions_[i];
    if(r.guest<a.guest+a.length && a.guest<r.guest+r.length) return false;
  }
  regions_[count_++]=r;
  return true;
}
bool GuestMap::unmap(std::uint64_t guest) noexcept {
  for(std::size_t i=0;i<count_;++i) if(regions_[i].guest==guest) {
    regions_[i]=regions_[--count_]; regions_[count_]={}; return true;
  }
  return false;
}
std::uint8_t* GuestMap::resolve(std::uint64_t guest,std::size_t bytes,std::uint8_t requested) const noexcept {
  if(!bytes || !valid_permissions(requested)) return nullptr;
  for(std::size_t i=0;i<count_;++i) {
    const auto& r=regions_[i];
    if(guest<r.guest || (r.permissions & requested)!=requested) continue;
    const auto offset=guest-r.guest;
    if(offset<=r.length && bytes<=r.length-offset)
      return r.backing+static_cast<std::size_t>(offset);
  }
  return nullptr;
}
bool GuestMap::read(std::uint64_t guest,void* out,std::size_t bytes) const noexcept {
  const auto* p=resolve(guest,bytes,Read);
  if(!out || !p) return false;
  std::memmove(out,p,bytes); return true;
}
bool GuestMap::write(std::uint64_t guest,const void* in,std::size_t bytes) const noexcept {
  auto* p=resolve(guest,bytes,Write);
  if(!in || !p) return false;
  std::memmove(p,in,bytes); return true;
}
bool Budget::reserve(Pool p,std::uint64_t bytes) noexcept {
  const auto i=static_cast<std::size_t>(p);
  if(i>=used_.size() || bytes>remaining()) return false;
  used_[i]+=bytes; total_+=bytes;
  if(total_>peak_) peak_=total_;
  return true;
}
bool Budget::release(Pool p,std::uint64_t bytes) noexcept {
  const auto i=static_cast<std::size_t>(p);
  if(i>=used_.size() || bytes>used_[i]) return false;
  used_[i]-=bytes; total_-=bytes; return true;
}
bool self_test() noexcept {
  std::array<std::uint8_t,64> storage{};
  GuestMap map;
  const std::uint32_t value=0x12345678;
  std::uint32_t out=0;
  Budget budget(1024);
  return map.map({0x1000,storage.size(),storage.data(),Read|Write})
    && !map.map({0x1030,16,storage.data(),Read})
    && map.write(0x1004,&value,sizeof(value))
    && map.read(0x1004,&out,sizeof(out)) && out==value
    && !map.resolve(0x103f,2,Read)
    && !map.resolve(0x1000,1,Execute)
    && map.unmap(0x1000) && !map.resolve(0x1000,1,Read)
    && budget.reserve(Pool::Guest,768) && !budget.reserve(Pool::Gpu,257)
    && budget.release(Pool::Guest,256) && budget.reserve(Pool::Gpu,512)
    && budget.remaining()==0 && budget.peak()==1024;
}
}
