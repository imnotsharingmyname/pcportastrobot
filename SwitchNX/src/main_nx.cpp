#include <switch.h>
#include <cstdio>
#include "astro_nx/guest.hpp"
int main() {
  consoleInit(nullptr);
  padConfigureInput(1,HidNpadStyleSet_NpadStandard);
  PadState pad{};
  padInitializeDefault(&pad);
  const bool core=astro_nx::self_test();
  const bool cpu=astro_nx::guest_self_test();
  const bool ok=core&&cpu;
  std::printf("AstroHybrid-NX / diagnostic 0.0.1\n\n");
  std::printf("Guest memory + budget: %s\n",core?"PASS":"FAIL");
  std::printf("Synthetic x86-64 interpreter: %s\n",cpu?"PASS":"FAIL");
  std::printf("No game code loaded. Renderer and AOT translator pending.\n");
  std::printf("No overclock or voltage changes.\nPress PLUS to exit.\n");
  while(appletMainLoop()) {
    padUpdate(&pad);
    if(padGetButtonsDown(&pad)&HidNpadButton_Plus) break;
    consoleUpdate(nullptr);
    svcSleepThread(16000000);
  }
  consoleExit(nullptr);
  return ok?0:1;
}
