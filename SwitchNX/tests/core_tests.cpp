#include "astro_nx/core.hpp"
#include <array>
#include <cstdio>
using namespace astro_nx;
#define CHECK(x) do { if(!(x)){std::fprintf(stderr,"FAIL %d: %s\n",__LINE__,#x);return 1;} } while(0)
int main(){
  CHECK(self_test());
  std::array<std::uint8_t,16> data{};
  GuestMap m;
  CHECK(!m.map({0,0,data.data(),Read}));
  CHECK(!m.map({UINT64_MAX-4,8,data.data(),Read}));
  CHECK(!m.map({0,16,data.data(),Write|Execute}));
  CHECK(m.map({0x1000,16,data.data(),Read|Execute}));
  CHECK(m.map({0x1010,16,data.data(),Read}));
  CHECK(!m.resolve(0x100f,2,Read));
  CHECK(!m.resolve(0x1000,1,Write));
  CHECK(!m.resolve(0x1000,0,Read));
  CHECK(!m.resolve(0x1000,1,0));
  CHECK(!m.write(0x1000,data.data(),1));
  CHECK(m.unmap(0x1000));
  CHECK(m.resolve(0x1010,1,Read));
  Budget b(UINT64_MAX);
  CHECK(b.reserve(Pool::Guest,UINT64_MAX));
  CHECK(!b.reserve(Pool::Gpu,1));
  CHECK(!b.release(Pool::Gpu,1));
  CHECK(!b.reserve(Pool::Count,1));
  CHECK(b.release(Pool::Guest,UINT64_MAX));
  CHECK(b.total()==0 && b.peak()==UINT64_MAX);
  return 0;
}
