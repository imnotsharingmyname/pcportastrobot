# The prize box of the exit flight at low FPS (01.019.000): triggers look at where Astro is once per frame. The ship crosses
# the box's zone, 0.7 long, in steps of 1.2 at 30 FPS, so it can jump over it. Docs/PHYSICS_FIXES.md, "The prize box at the
# end of a level". Section offset 0x9410.
#   as -o goal.o goal_flight.s && objcopy -O binary -j .text goal.o goal.bin    -> GOAL_FLIGHT in forkgen.py
# The addresses of the frame time are filled in by the launcher.
.intel_syntax noprefix
# a: called every frame of the flight, in place of `vmovss [r15 + 0x888], xmm0` (the ship's speed, anchor e1)
flight:
    vmovss dword ptr [r15 + 0x888], xmm0
    rdtsc
    shl rdx, 32
    or rax, rdx
    mov qword ptr [rip + stamp], rax             # the ship is flying now
    ret
    .balign 16, 0
# b: called for every trigger, every frame, in place of `vfmadd231ps xmm3, xmm1, xmm0` (anchor e2). rax: the trigger's
# matrix, xmm4: what its inverse is multiplied by next. Astro is inside where all three of inverse * position are within
# 0.5, so making xmm4 smaller makes the trigger bigger. rcx, rdx, xmm0, xmm6-xmm8 are free there, and rax after this.
grow:
    vfmadd231ps xmm3, xmm1, xmm0
    cmp qword ptr [rip + stamp], 0
    je done
    vmovss xmm6, dword ptr [rip + frametime]
    vucomiss xmm6, dword ptr [rip + dtmin]
    jbe done
    mov rcx, rax
    rdtsc
    shl rdx, 32
    or rax, rdx
    sub rax, qword ptr [rip + stamp]
    shr rax, 30                                  # 0.2-0.4 s without a flight frame: it is over
    jnz over
    vminss xmm6, xmm6, dword ptr [rip + dtmax]
    vbroadcastss xmm6, xmm6
    vmulps xmm6, xmm6, xmmword ptr [rip + speed]     # how far the ship goes in this frame
    vmovups xmm7, xmmword ptr [rcx]
    vdpps xmm7, xmm7, xmm7, 0x71
    vmovups xmm8, xmmword ptr [rcx + 0x10]
    vdpps xmm8, xmm8, xmm8, 0x72
    vmovups xmm0, xmmword ptr [rcx + 0x20]
    vdpps xmm0, xmm0, xmm0, 0x74
    vorps xmm7, xmm7, xmm8
    vorps xmm7, xmm7, xmm0
    vsqrtps xmm7, xmm7                           # the trigger's size on each axis
    vorps xmm7, xmm7, xmmword ptr [rip + onew]
    vaddps xmm6, xmm6, xmm7
    vdivps xmm7, xmm7, xmm6
    vmulps xmm4, xmm4, xmm7
done:
    ret
over:
    mov qword ptr [rip + stamp], 0
    ret
    .balign 16, 0
speed:  .float 40.0, 40.0, 40.0, 0.0             # the fastest it goes, a little over the 30 it aims at
onew:   .float 0.0, 0.0, 0.0, 1.0
stamp:  .quad 0
dtmin:  .float 0.0175
dtmax:  .float 0.1
frametime:                                       # outside: the launcher writes the address of the game's frame time
