# Landing at low FPS (01.019.000): the ground ray starts 0.1 above Astro's feet (0.2 while he is big with the sponge). Below
# 57 FPS it starts as high as the frame took him down, so a thin floor he crossed (the rails of Winter Wonder, the pool of
# Bathhouse) is still under it. That is his fall, or his horizontal step (the game lowers him by it to keep him on slopes),
# plus this step's gravity. Docs/PHYSICS_FIXES.md, "Landing on thin floors". Section offset 0x9380, called in place of
# `lea rdi, [r14 + 0xda0]` (7 bytes, anchor r1), where every mode has already filled in the ray's settings.
#   as -o sweep.o ground_sweep.s && objcopy -O binary -j .text sweep.o sweep.bin    -> GROUND_SWEEP in forkgen.py
# Hero in r14, speed +0xcb0; the ray's start is [rbp - 0x270]. xmm0 to xmm2 are free there. The address of the frame time is
# filled in by the launcher.
.intel_syntax noprefix
    lea rdi, [r14 + 0xda0]                       # what was here
    vmovss xmm1, dword ptr [rip + frametime]
    vucomiss xmm1, dword ptr [rip + dtmin]
    jbe done
    vmovss xmm2, dword ptr [r14 + 0xcb0]         # horizontal speed
    vmulss xmm2, xmm2, xmm2
    vmovss xmm0, dword ptr [r14 + 0xcb8]
    vfmadd231ss xmm2, xmm0, xmm0
    vsqrtss xmm2, xmm2, xmm2
    vxorps xmm0, xmm0, xmm0
    vsubss xmm0, xmm0, dword ptr [r14 + 0xcb4]   # how fast he falls
    vmaxss xmm2, xmm2, xmm0
    vminss xmm1, xmm1, dword ptr [rip + dtmax]
    vfmadd231ss xmm2, xmm1, dword ptr [rip + grav]   # and what this step adds
    vmulss xmm1, xmm1, xmm2                      # how far down
    vaddss xmm1, xmm1, dword ptr [rip + margin]
    vmaxss xmm1, xmm1, dword ptr [rbp - 0x270]   # never less than the game's own height
    vmovss dword ptr [rbp - 0x270], xmm1
done:
    ret
    .balign 4, 0
dtmin:  .float 0.0175
dtmax:  .float 0.2
grav:   .float 8.1
margin: .float 0.005
frametime:                                       # outside: the launcher writes the address of the game's frame time
