# The ball's launches at low FPS (01.018.000 and 01.019.000): the volcano shot (hero state 334) and the ball bumper
# (state 338). Docs/PHYSICS_FIXES.md, "Volcano shots and ball bumpers". Section offset 0x9170, after the fixes of forkgen.py.
#   as -o ball.o ball_launch.s && objcopy -O binary -j .text ball.o ball.bin    -> BALL_LAUNCH in forkgen.py is ball.bin[0x9170:]
# f: called from the jump correction (0x315b) with the hero's state in eax and the hero in r12, after the step moved him.
#    Returns ZF set when that correction (the 60 FPS arc) applies to the state. [rbp - 0x250] is the frame time.
# b: called before the step (0x3107), where the jump correction already saved the vertical speed.
# Hero: position +0xc90, speed +0xcb0, state +0x1a90 -> +0x78. Nothing changes at 57 FPS and above.
.intel_syntax noprefix
.org 0x3288
vb:                          # vertical speed before the step
.org 0x3290
sixtieth:                    # 1/60
.org 0x3294
dtmin:                       # 0.0175 (57 FPS)
.org 0x3298
dtmax:                       # 0.2
.org 0x9170
f:  cmp eax, 0x14e
    je shot
    mov dword ptr [rip + ox], 0                   # no shot in progress
    mov dword ptr [rip + oy], 0
    mov dword ptr [rip + oz], 0
    cmp eax, 0x24
    jne n
    cmp dword ptr [rip + pst], 0x152              # a jump out of the ball bumper (state 338)
    jne y
    vmovss xmm1, dword ptr [r12 + 0xcb4]
    vucomiss xmm1, dword ptr [rip + one]
    jbe y
    vmovss xmm0, dword ptr [rbp - 0x250]
    vucomiss xmm0, dword ptr [rip + dtmin]
    jbe y
    vmulss xmm0, xmm0, xmm1                       # from where the bumper left him, one step up
    vaddss xmm0, xmm0, dword ptr [rip + py]
    vucomiss xmm0, dword ptr [r12 + 0xc94]
    jbe y
    vmovss dword ptr [r12 + 0xc94], xmm0
    jmp y
n:  cmp eax, 0x27
r:  ret
shot:
    vmovss xmm1, dword ptr [r12 + 0xcb4]          # vertical speed after this step
    vucomiss xmm1, dword ptr [rip + one]
    jbe fly
    vxorps xmm0, xmm0, xmm0
    vucomiss xmm0, dword ptr [rip + vb]           # and before it: only the shot itself goes from 0 or less to more than 1
    jb fly
    vmovss xmm2, dword ptr [rbp - 0x250]
    vucomiss xmm2, dword ptr [rip + dtmin]
    jbe fly
    vminss xmm2, xmm2, dword ptr [rip + dtmax]
    vsubss xmm2, xmm2, dword ptr [rip + sixtieth] # what this step has over 1/60
    vmulss xmm0, xmm2, dword ptr [rip + grav]     # the gravity taken twice on the way out
    vmovss dword ptr [rip + oy], xmm0
    vmulss xmm0, xmm2, dword ptr [rip + three]    # over the flight time (2 v / 6): the game adds one step to it
    vdivss xmm0, xmm0, xmm1
    vmulss xmm1, xmm0, dword ptr [r12 + 0xcb0]
    vmovss dword ptr [rip + ox], xmm1
    vmulss xmm1, xmm0, dword ptr [r12 + 0xcb8]
    vmovss dword ptr [rip + oz], xmm1
fly:                                              # the game keeps its own copy of the speed: carry the rest in the position
    vmovss xmm0, dword ptr [rbp - 0x250]
    vminss xmm0, xmm0, dword ptr [rip + dtmax]
    vmulss xmm1, xmm0, dword ptr [rip + ox]
    vaddss xmm1, xmm1, dword ptr [r12 + 0xc90]
    vmovss dword ptr [r12 + 0xc90], xmm1
    vmulss xmm1, xmm0, dword ptr [rip + oy]
    vaddss xmm1, xmm1, dword ptr [r12 + 0xc94]
    vmovss dword ptr [r12 + 0xc94], xmm1
    vmulss xmm1, xmm0, dword ptr [rip + oz]
    vaddss xmm1, xmm1, dword ptr [r12 + 0xc98]
    vmovss dword ptr [r12 + 0xc98], xmm1
y:  cmp eax, eax
    ret
    .balign 16, 0
b:  pushfq                                        # before the step: speed, height and state
    mov eax, dword ptr [r12 + 0xcb4]
    mov dword ptr [rip + vb], eax
    mov eax, dword ptr [r12 + 0xc94]
    mov dword ptr [rip + py], eax
    mov rax, qword ptr [r12 + 0x1a90]
    test rax, rax
    je z
    mov eax, dword ptr [rax + 0x78]
z:  mov dword ptr [rip + pst], eax
    popfq
    ret
    .balign 4, 0
one: .float 1.0
three: .float 3.0
grav: .float 8.1
py: .long 0
pst: .long 0
ox: .long 0
oy: .long 0
oz: .long 0
    .balign 16, 0
