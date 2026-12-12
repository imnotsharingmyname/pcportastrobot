# Open code-321 reports — evidence audit

Exit code 321 is not a root cause. No issue was closed by this audit.

## Verified FSR failure-path fix for 1.2.41

Further review of #544 found abandoned cached FSR contexts retained after a new context could not be created and the upscaler disabled itself. Canonical patch 0140 retires those unused resources through the existing GPU-completion callback, preserving in-flight work and the game's fallback pass. Real SDK/Vulkan tests covered failure after one successful context, first-creation failure and normal FSR operation. The longer recovery run continued through level changes until the user manually closed the window normally (exit 0, approximately 568 seconds); the intended 615-second protocol was not completed. See FSR_FAILURE_RECOVERY_DEC9.md for the source/binary hashes, test procedure and limits.

This verifies the specific retention defect and recovery mechanism. It does not prove that every original allocation failure or other code-321 report is fixed. #544 and the other affected-hardware crash reports remain open pending their own reproduction or reporter confirmation.

| Issue | Evidence category |
|---|---|
| [#544](https://github.com/imnotsharingmyname/pcportastrobot/issues/544) | Resource allocation |
| [#541](https://github.com/imnotsharingmyname/pcportastrobot/issues/541) | Guest backing/commit |
| [#538](https://github.com/imnotsharingmyname/pcportastrobot/issues/538) | Vulkan device loss |
| [#530](https://github.com/imnotsharingmyname/pcportastrobot/issues/530) | Vulkan device loss |
| [#519](https://github.com/imnotsharingmyname/pcportastrobot/issues/519) | Resource allocation |
| [#518](https://github.com/imnotsharingmyname/pcportastrobot/issues/518) | Resource allocation |
| [#516](https://github.com/imnotsharingmyname/pcportastrobot/issues/516) | Shader pipeline creation |
| [#413](https://github.com/imnotsharingmyname/pcportastrobot/issues/413) | Resource allocation |
| [#412](https://github.com/imnotsharingmyname/pcportastrobot/issues/412) | Vulkan device loss |
| [#411](https://github.com/imnotsharingmyname/pcportastrobot/issues/411) | Resource allocation |
| [#409](https://github.com/imnotsharingmyname/pcportastrobot/issues/409) | Vulkan device loss |
| [#403](https://github.com/imnotsharingmyname/pcportastrobot/issues/403) | Vulkan device loss |
| [#397](https://github.com/imnotsharingmyname/pcportastrobot/issues/397) | Insufficient failure evidence |
| [#391](https://github.com/imnotsharingmyname/pcportastrobot/issues/391) | Guest backing/commit |
| [#356](https://github.com/imnotsharingmyname/pcportastrobot/issues/356) | Resource allocation |
| [#342](https://github.com/imnotsharingmyname/pcportastrobot/issues/342) | Resource allocation |
| [#286](https://github.com/imnotsharingmyname/pcportastrobot/issues/286) | Shader pipeline creation |
| [#273](https://github.com/imnotsharingmyname/pcportastrobot/issues/273) | Vulkan device loss |

## Failure evidence

### #544

- `Kyty VRAM: a 297271296-byte buffer did not fit the memory budget; released 692052688 retained bytes, evicted 0 bytes of unused images and retried: ErrorOutOfDeviceMemory`
- `--- Fatal Error ---`
- `Not implemented (result != vk::Result::eSuccess) in C:\kyty-src19\src\graphics\host_gpu\renderer\cache\streamBuffer.cpp:248`

### #409

- `--- Error ---`
- `MasterSemaphore: wait for tick 348367 failed: ErrorDeviceLost (gpu tick 348366)`
- `MasterSemaphore: wait for tick 348379 failed: ErrorDeviceLost (gpu tick 348366)`

### #397

- `--- Error ---`

### #541

- `--- Error ---`
- `could not reserve 13824 MB for guest direct memory. Windows commits`

### #538

- `vkQueueSubmit batch entry 1/1 failed: ErrorDeviceLost (-4), tick=15304 debug_op=0 debug_submit=0 args=0,0,0,0,0x0000000000000000`
- `--- Fatal Error ---`
- `Not implemented (result != vk::Result::eSuccess) in C:\kyty-src19\src\graphics\host_gpu\queueSubmission.cpp:474`
- `--- Error ---`
- `submit side readback failed: ErrorDeviceLost (-4)`

### #530

- `--- Error ---`
- `MasterSemaphore: wait for tick 191950 failed: ErrorDeviceLost (gpu tick 191949)`

### #519

- `Kyty VRAM: a 297271296-byte buffer did not fit the memory budget; released 0 retained bytes, evicted 0 bytes of unused images and retried: ErrorOutOfDeviceMemory`
- `--- Fatal Error ---`
- `Not implemented (result != vk::Result::eSuccess) in C:\Users\GAMING PC\Desktop\AstroBot-PC-Port-1.2.35\Tools\KytyPS5\src\graphics\host_gpu\renderer\cache\streamBuffer.cpp:227`

### #518

- `Kyty VRAM: a 321650688-byte buffer did not fit the memory budget; released 0 retained bytes, evicted 0 bytes of unused images and retried: ErrorOutOfDeviceMemory`
- `--- Fatal Error ---`
- `Not implemented (result != vk::Result::eSuccess) in C:\Users\GAMING PC\Desktop\AstroBot-PC-Port-1.2.35\Tools\KytyPS5\src\graphics\host_gpu\renderer\cache\streamBuffer.cpp:227`

### #516

- `--- Fatal Error ---`
- `Not implemented (result != vk::Result::eSuccess) in C:\Users\GAMING PC\Desktop\AstroBot-PC-Port-1.2.35\Tools\KytyPS5\src\graphics\host_gpu\renderer\pipeline\shaders.cpp:624`

### #356

- `--- Error ---`
- `failed to create image: extent=2048x2048x1 format=139 layers=1 levels=12`
- `Vulkan: image creation failed with ErrorOutOfDeviceMemory: 2048x2048x1 format=139 layers=1 levels=12`

### #413

- `--- Error ---`
- `allocate TileManager scratch buffer failed: ErrorOutOfDeviceMemory (-2)`

### #412

- `--- Error ---`
- `MasterSemaphore: wait for tick 486504 failed: ErrorDeviceLost (gpu tick 486503)`

### #411

- `Kyty VRAM: a 335790080-byte buffer did not fit the memory budget; released 0 retained bytes, evicted 507106304 bytes of unused images and retried: ErrorOutOfDeviceMemory`
- `--- Fatal Error ---`
- `Not implemented (result != vk::Result::eSuccess) in C:\Users\GAMING PC\Desktop\AstroBot-PC-Port\Tools\KytyPS5\src\graphics\host_gpu\renderer\cache\streamBuffer.cpp:227`

### #403

- `--- Error ---`
- `MasterSemaphore: wait for tick 1181142 failed: ErrorDeviceLost (gpu tick 1181127)`

### #391

- `--- Error ---`
- `could not reserve 13824 MB for guest direct memory. Windows commits`

### #342

- `--- Error ---`
- `failed to create image: extent=4096x4096x1 format=139 layers=1 levels=13`

### #286

- `--- Fatal Error ---`
- `Not implemented (result != vk::Result::eSuccess) in C:\Users\GAMING PC\Desktop\AstroBot-PC-Port\Tools\KytyPS5\src\graphics\host_gpu\renderer\pipeline\shaders.cpp:624`

### #273

- `MasterSemaphore: wait for tick 204935 failed: ErrorDeviceLost (gpu tick 204934)`
