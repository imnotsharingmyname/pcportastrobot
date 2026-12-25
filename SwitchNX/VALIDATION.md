# Validation record
Linux host GCC 14.2.0 / C++17 and Python 3, synthetic fixtures only. The host core and guest source/tests were checked against Git blob SHA values. No network or devkitPro SDK available in the host test environment.

- CMake Release configure/build: success.
- CTest: 2/2 passed (memory and budget; guest CPU reference).
- Direct guest regression with address and undefined behavior sanitizers: passed.
- Python unittest: 4/4 passed (2 ELF tests, 2 package adapter tests). The external reader was mocked; no real FPKG was used.
- Switch cross-compile / NRO generation: NOT RUN.
- Actual Switch hardware / gameplay / FPS: NOT RUN.
- AOT recompiler, full guest CPU/ABI, native archive mount and renderer: NOT IMPLEMENTED.

Reproduce with the README commands. Treat each test as evidence only for the implemented scope.
