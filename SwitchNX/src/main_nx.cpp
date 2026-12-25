#include <switch.h>
#include <cstdio>
#include "astro_nx/core.hpp"
int main() {
  consoleInit(nullptr);
  padConfigureInput(1,HidNpadStyleSet_NpadStandard);
  PadState pad{};
  padInitializeDefault(&pad);
  const bool ok=astro_nx::self_test();
  std::printf("AstroHybrid-NX / diagnostic 0.0.1\n\n");
  std::printf("Guest memory + budget: %s\n",ok?"PASS":"FAIL");
  std::printf("No game code loaded. Renderer and translator pending.\n");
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
