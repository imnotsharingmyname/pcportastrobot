#include "astro_nx/guest.hpp"
#include <cstdio>
using namespace astro_nx;
#define CHECK(x) do { if(!(x)){std::fprintf(stderr,"FAIL %d: %s\n",__LINE__,#x);return 1;} } while(0)
int main(){
  CHECK(guest_self_test());
  // call subroutine; ret; subroutine: mov eax,42; ret
  std::array<std::uint8_t,12> code={0xe8,1,0,0,0,0xc3,0xb8,42,0,0,0,0xc3};
  std::array<std::uint8_t,64> stack{};
  GuestMap m; Cpu c; c.ip=0x1000;c.r[4]=0x2038;
  CHECK(m.map({0x1000,code.size(),code.data(),Read|Execute}));
  CHECK(m.map({0x2000,stack.size(),stack.data(),Read|Write}));
  CHECK(run_guest(m,c,100).stop==Stop::Returned && c.r[0]==42);
  c.ip=0x1000;c.r[4]=0x2000;
  CHECK(run_guest(m,c,1).stop==Stop::StackFault && c.ip==0x1000);
  c.ip=0x100b;c.r[4]=0x203f;
  CHECK(run_guest(m,c,1).stop==Stop::StackFault);
  c.ip=0x4000;
  CHECK(run_guest(m,c,1).stop==Stop::FetchFault);
  std::array<std::uint8_t,2> loop={0xeb,0xfe};
  CHECK(m.map({0x3000,loop.size(),loop.data(),Read|Execute}));
  c.ip=0x3000;
  CHECK(run_guest(m,c,30).stop==Stop::Budget && c.ip==0x3000);
  std::array<std::uint8_t,2> bad={0x0f,0x0b};
  CHECK(m.map({0x4000,bad.size(),bad.data(),Read|Execute}));
  c.ip=0x4000;
  CHECK(run_guest(m,c,1).stop==Stop::Unsupported && c.ip==0x4000);
  std::array<std::uint8_t,8> arithmetic={0xb8,0xff,0xff,0xff,0xff,0x83,0xc0,1};
  CHECK(m.map({0x5000,arithmetic.size(),arithmetic.data(),Read|Execute}));
  c.ip=0x5000;
  CHECK(run_guest(m,c,2).stop==Stop::Budget && c.r[0]==0 && (c.flags&0x55)==0x55);
  return 0;
}
