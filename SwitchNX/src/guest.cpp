#include "astro_nx/guest.hpp"
namespace astro_nx {
namespace {
constexpr std::uint64_t CF=1,PF=4,AF=16,ZF=64,SF=128,OF=2048;
struct Reader {
  const GuestMap& map; std::uint64_t pos; unsigned count=0;
  bool get(std::uint64_t& v,unsigned n) noexcept {
    if(n>8 || count+n>15 || n>UINT64_MAX-pos) return false;
    v=0;
    for(unsigned i=0;i<n;++i){
      const auto* p=map.resolve(pos++,1,Execute);
      if(!p) return false;
      v|=std::uint64_t(*p)<<(8*i);
    }
    count+=n; return true;
  }
};
std::uint64_t sx(std::uint64_t v,unsigned bits) noexcept {
  const auto sign=std::uint64_t(1)<<(bits-1);
  return (v^sign)-sign;
}
std::uint64_t mask(bool wide) noexcept {return wide?UINT64_MAX:UINT32_MAX;}
void alu(Cpu& c,unsigned dst,std::uint64_t b,bool wide,unsigned op) noexcept {
  // op: add=0, sub=1, xor=2, cmp=3, test=4
  const auto m=mask(wide), sign=(m>>1)+1, a=c.r[dst]&m;
  b&=m;
  const auto v=(op==0?a+b:op==1||op==3?a-b:op==2?a^b:a&b)&m;
  auto f=c.flags&~(CF|PF|AF|ZF|SF|OF);
  if(!v) f|=ZF;
  if(v&sign) f|=SF;
  unsigned low=unsigned(v&255),parity=0;
  for(unsigned i=0;i<8;++i) parity^=(low>>i)&1;
  if(!parity) f|=PF;
  if(op==0 || op==1 || op==3){
    if(op==0?v<a:a<b) f|=CF;
    if((a^b^v)&16) f|=AF;
    if((op==0?~(a^b):(a^b))&(a^v)&sign) f|=OF;
  }
  c.flags=f|2;
  if(op<3) c.r[dst]=v;
}
bool push(GuestMap& m,Cpu& c,std::uint64_t v) noexcept {
  if(c.r[4]<8) return false;
  std::array<std::uint8_t,8> b{};
  for(unsigned i=0;i<8;++i) b[i]=std::uint8_t(v>>(8*i));
  if(!m.write(c.r[4]-8,b.data(),8)) return false;
  c.r[4]-=8; return true;
}
bool pop(GuestMap& m,Cpu& c,std::uint64_t& v) noexcept {
  std::array<std::uint8_t,8> b{};
  if(c.r[4]>UINT64_MAX-8 || !m.read(c.r[4],b.data(),8)) return false;
  v=0; for(unsigned i=0;i<8;++i) v|=std::uint64_t(b[i])<<(8*i);
  c.r[4]+=8; return true;
}
}
RunResult run_guest(GuestMap& map,Cpu& cpu,std::uint64_t max_steps) noexcept {
  for(std::uint64_t steps=0;steps<max_steps;++steps){
    Cpu c=cpu; Reader rd{map,c.ip}; std::uint64_t op=0,rex=0,imm=0,mod=0;
    if(!rd.get(op,1)) return {Stop::FetchFault,steps};
    if(op>=0x40 && op<=0x4f){rex=op;if(!rd.get(op,1)) return {Stop::FetchFault,steps};}
    const bool wide=rex&8;
    bool branch=false;
    if(op>=0xb8 && op<=0xbf){
      if(!rd.get(imm,wide?8:4)) return {Stop::FetchFault,steps};
      c.r[(op-0xb8)+((rex&1)?8:0)]=imm;
    }else if(op==0x89||op==0x8b||op==0x01||op==0x03||op==0x29||op==0x2b||
             op==0x31||op==0x33||op==0x39||op==0x3b||op==0x85||op==0x83){
      if(!rd.get(mod,1)) return {Stop::FetchFault,steps};
      if((mod>>6)!=3) return {Stop::Unsupported,steps}; // no memory ModRM yet
      const unsigned rm=unsigned(mod&7)+((rex&1)?8:0),reg=unsigned((mod>>3)&7)+((rex&4)?8:0);
      if(op==0x83){
        const unsigned group=unsigned((mod>>3)&7);
        if(group!=0 && group!=5 && group!=7) return {Stop::Unsupported,steps};
        if(!rd.get(imm,1)) return {Stop::FetchFault,steps};
        alu(c,rm,sx(imm,8),wide,group==0?0:group==5?1:3);
      }else if(op==0x89) c.r[rm]=c.r[reg]&mask(wide);
      else if(op==0x8b) c.r[reg]=c.r[rm]&mask(wide);
      else {
        const bool reverse=op==0x03||op==0x2b||op==0x33||op==0x3b;
        const unsigned kind=op==0x01||op==0x03?0:op==0x29||op==0x2b?1:op==0x31||op==0x33?2:op==0x85?4:3;
        alu(c,reverse?reg:rm,c.r[reverse?rm:reg],wide,kind);
      }
    }else if(op==0x90){
      if(rex&1) return {Stop::Unsupported,steps}; // xchg r8,rax is not nop
    }else if(op==0xe8||op==0xe9||op==0xeb||op==0x74||op==0x75||op==0x0f){
      if(op==0x0f){if(!rd.get(op,1)) return {Stop::FetchFault,steps};if(op!=0x84&&op!=0x85) return {Stop::Unsupported,steps};}
      const unsigned bits=op==0xeb||op==0x74||op==0x75?8:32;
      if(!rd.get(imm,bits/8)) return {Stop::FetchFault,steps};
      const bool take=op==0xe8||op==0xe9||op==0xeb||((op==0x74||op==0x84)==bool(c.flags&ZF));
      if(take){
        if(op==0xe8 && !push(map,c,rd.pos)) return {Stop::StackFault,steps};
        c.ip=rd.pos+sx(imm,bits); branch=true;
      }
    }else if(op==0xc3){
      if(!pop(map,c,c.ip)) return {Stop::StackFault,steps};
      if(!c.ip){cpu=c;return {Stop::Returned,steps+1};}
      branch=true;
    }else return {Stop::Unsupported,steps};
    if(!branch) c.ip=rd.pos;
    cpu=c;
  }
  return {Stop::Budget,max_steps};
}
bool guest_self_test() noexcept {
  // mov eax,0; mov ecx,5; loop: add eax,ecx; sub ecx,1; jne loop; ret
  std::array<std::uint8_t,18> code={0xb8,0,0,0,0,0xb9,5,0,0,0,0x01,0xc8,0x83,0xe9,1,0x75,0xf9,0xc3};
  std::array<std::uint8_t,64> stack{};
  GuestMap m; Cpu c; c.ip=0x1000;c.r[4]=0x2038;
  if(!m.map({0x1000,code.size(),code.data(),Read|Execute})||!m.map({0x2000,stack.size(),stack.data(),Read|Write})) return false;
  const auto result=run_guest(m,c,100);
  return result.stop==Stop::Returned && c.r[0]==15 && c.r[1]==0 && c.r[4]==0x2040;
}
}
