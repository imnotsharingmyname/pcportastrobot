// Force-included by the headless runtime tests so every memory query the runtime makes is counted
// outside the runtime itself; the same count works against any revision of the runtime.
#pragma once

#if defined(_WIN32)
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <psapi.h>

extern "C" SIZE_T ProbeVirtualQuery(LPCVOID address, PMEMORY_BASIC_INFORMATION info, SIZE_T size);
extern "C" BOOL ProbeQueryWorkingSetEx(HANDLE process, PVOID info, DWORD size);
#define VirtualQuery ProbeVirtualQuery
#define K32QueryWorkingSetEx ProbeQueryWorkingSetEx
#endif
