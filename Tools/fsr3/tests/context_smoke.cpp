// Headless smoke test for libamd_fidelityfx_fsr3_vk.so.
//
// Creates a Vulkan device, queries supported FSR upscaler versions, asks the
// provider for an FSR 3.1 upscaling context, and destroys it cleanly. Works
// both with hardware Vulkan drivers (RADV, NVIDIA, ANV) and software Vulkan
// ICDs (Mesa llvmpipe / lavapipe) on clean Linux installations.

#include <vulkan/vulkan.h>

#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <dlfcn.h>
#include <string>
#include <vector>

#include "ffx_api.h"
#include "ffx_api_types.h"
#include "vk/ffx_api_vk.h"
#include "ffx_upscale.h"

// Ubuntu 24.04 ships Vulkan 1.3.275 headers. They only have the NV name of compute shader
// derivatives (same structure and sType) and predate VK_EXT_shader_float8.
#ifndef VK_KHR_COMPUTE_SHADER_DERIVATIVES_EXTENSION_NAME
#define VK_KHR_COMPUTE_SHADER_DERIVATIVES_EXTENSION_NAME "VK_KHR_compute_shader_derivatives"
#define VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_COMPUTE_SHADER_DERIVATIVES_FEATURES_KHR \
    VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_COMPUTE_SHADER_DERIVATIVES_FEATURES_NV
using VkPhysicalDeviceComputeShaderDerivativesFeaturesKHR = VkPhysicalDeviceComputeShaderDerivativesFeaturesNV;
#endif
#ifndef VK_EXT_SHADER_FLOAT8_EXTENSION_NAME
#define VK_EXT_SHADER_FLOAT8_EXTENSION_NAME "VK_EXT_shader_float8"
#endif

namespace {

bool HasLayer(const char* name) {
    uint32_t count = 0;
    if (vkEnumerateInstanceLayerProperties(&count, nullptr) != VK_SUCCESS || count == 0) {
        return false;
    }
    std::vector<VkLayerProperties> layers(count);
    if (vkEnumerateInstanceLayerProperties(&count, layers.data()) != VK_SUCCESS) {
        return false;
    }
    for (const auto& layer : layers) {
        if (std::strcmp(layer.layerName, name) == 0) {
            return true;
        }
    }
    return false;
}

bool HasDeviceExtension(VkPhysicalDevice physical, const char* name) {
    uint32_t count = 0;
    if (vkEnumerateDeviceExtensionProperties(physical, nullptr, &count, nullptr) != VK_SUCCESS || count == 0) {
        return false;
    }
    std::vector<VkExtensionProperties> extensions(count);
    if (vkEnumerateDeviceExtensionProperties(physical, nullptr, &count, extensions.data()) != VK_SUCCESS) {
        return false;
    }
    for (const auto& ext : extensions) {
        if (std::strcmp(ext.extensionName, name) == 0) {
            return true;
        }
    }
    return false;
}

bool PickDevice(VkInstance instance, VkPhysicalDevice& physical, uint32_t& queueFamily) {
    uint32_t count = 0;
    vkEnumeratePhysicalDevices(instance, &count, nullptr);
    if (count == 0) return false;
    std::vector<VkPhysicalDevice> devices(count);
    vkEnumeratePhysicalDevices(instance, &count, devices.data());

    for (auto device : devices) {
        uint32_t families = 0;
        vkGetPhysicalDeviceQueueFamilyProperties(device, &families, nullptr);
        std::vector<VkQueueFamilyProperties> properties(families);
        vkGetPhysicalDeviceQueueFamilyProperties(device, &families, properties.data());
        for (uint32_t index = 0; index < families; ++index) {
            if (properties[index].queueFlags & VK_QUEUE_COMPUTE_BIT) {
                VkPhysicalDeviceProperties info{};
                vkGetPhysicalDeviceProperties(device, &info);
                std::printf("device: %s (api=%u.%u.%u driver=0x%x type=%u)\n",
                            info.deviceName,
                            VK_API_VERSION_MAJOR(info.apiVersion),
                            VK_API_VERSION_MINOR(info.apiVersion),
                            VK_API_VERSION_PATCH(info.apiVersion),
                            info.driverVersion,
                            static_cast<unsigned>(info.deviceType));
                physical = device;
                queueFamily = index;
                return true;
            }
        }
    }
    return false;
}

} // namespace

int main() {
    const char* path = std::getenv("FSR3_PROVIDER");
    if (path == nullptr || path[0] == '\0') path = "libamd_fidelityfx_fsr3_vk.so";

    void* module = dlopen(path, RTLD_NOW | RTLD_LOCAL);
    if (module == nullptr) {
        std::printf("FAIL dlopen(%s): %s\n", path, dlerror());
        return 1;
    }

    auto create = reinterpret_cast<PfnFfxCreateContext>(dlsym(module, "ffxCreateContext"));
    auto destroy = reinterpret_cast<PfnFfxDestroyContext>(dlsym(module, "ffxDestroyContext"));
    auto query = reinterpret_cast<PfnFfxQuery>(dlsym(module, "ffxQuery"));
    auto dispatch = reinterpret_cast<PfnFfxDispatch>(dlsym(module, "ffxDispatch"));
    if (!create || !destroy || !dispatch) {
        std::printf("FAIL provider %s does not export required ffx entry points\n", path);
        dlclose(module);
        return 1;
    }

    VkApplicationInfo application{VK_STRUCTURE_TYPE_APPLICATION_INFO};
    application.pApplicationName = "fsr3_context_smoke";
    application.apiVersion = VK_API_VERSION_1_3;

    std::vector<const char*> layers;
    const char* wantValidation = std::getenv("FSR3_SMOKE_VALIDATION");
    if (wantValidation != nullptr && std::strcmp(wantValidation, "1") == 0 &&
        HasLayer("VK_LAYER_KHRONOS_validation")) {
        layers.push_back("VK_LAYER_KHRONOS_validation");
    }

    VkInstanceCreateInfo instanceInfo{VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO};
    instanceInfo.pApplicationInfo = &application;
    instanceInfo.enabledLayerCount = static_cast<uint32_t>(layers.size());
    instanceInfo.ppEnabledLayerNames = layers.empty() ? nullptr : layers.data();

    VkInstance instance = VK_NULL_HANDLE;
    if (vkCreateInstance(&instanceInfo, nullptr, &instance) != VK_SUCCESS) {
        std::printf("FAIL vkCreateInstance\n");
        dlclose(module);
        return 1;
    }

    VkPhysicalDevice physical = VK_NULL_HANDLE;
    uint32_t queueFamily = 0;
    if (!PickDevice(instance, physical, queueFamily)) {
        std::printf("FAIL no compute device\n");
        vkDestroyInstance(instance, nullptr);
        dlclose(module);
        return 1;
    }

    const bool hasDerivatives = HasDeviceExtension(physical, VK_KHR_COMPUTE_SHADER_DERIVATIVES_EXTENSION_NAME);
    const bool hasCoopMatrix = HasDeviceExtension(physical, VK_KHR_COOPERATIVE_MATRIX_EXTENSION_NAME);
    const bool hasFloat8 = HasDeviceExtension(physical, VK_EXT_SHADER_FLOAT8_EXTENSION_NAME);
    std::printf("extensions: compute_shader_derivatives=%d cooperative_matrix=%d shader_float8=%d\n",
                int(hasDerivatives), int(hasCoopMatrix), int(hasFloat8));

    std::vector<const char*> deviceExts;
    VkPhysicalDeviceComputeShaderDerivativesFeaturesKHR derivFeat{
        VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_COMPUTE_SHADER_DERIVATIVES_FEATURES_KHR};
    void* devicePNext = nullptr;
    if (hasDerivatives) {
        VkPhysicalDeviceFeatures2 supported{VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FEATURES_2};
        supported.pNext = &derivFeat;
        vkGetPhysicalDeviceFeatures2(physical, &supported);
        if (derivFeat.computeDerivativeGroupQuads || derivFeat.computeDerivativeGroupLinear) {
            deviceExts.push_back(VK_KHR_COMPUTE_SHADER_DERIVATIVES_EXTENSION_NAME);
            devicePNext = &derivFeat;
        }
    }

    const float priority = 1.0f;
    VkDeviceQueueCreateInfo queueInfo{VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO};
    queueInfo.queueFamilyIndex = queueFamily;
    queueInfo.queueCount = 1;
    queueInfo.pQueuePriorities = &priority;

    VkDeviceCreateInfo deviceInfo{VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO};
    deviceInfo.pNext = devicePNext;
    deviceInfo.queueCreateInfoCount = 1;
    deviceInfo.pQueueCreateInfos = &queueInfo;
    deviceInfo.enabledExtensionCount = static_cast<uint32_t>(deviceExts.size());
    deviceInfo.ppEnabledExtensionNames = deviceExts.empty() ? nullptr : deviceExts.data();

    VkDevice device = VK_NULL_HANDLE;
    if (vkCreateDevice(physical, &deviceInfo, nullptr, &device) != VK_SUCCESS) {
        std::printf("FAIL vkCreateDevice\n");
        vkDestroyInstance(instance, nullptr);
        dlclose(module);
        return 1;
    }

    VkDeviceContext deviceContext{};
    deviceContext.vkDevice = device;
    deviceContext.vkPhysicalDevice = physical;
    deviceContext.vkDeviceProcAddr = vkGetDeviceProcAddr;

    if (query) {
        uint64_t versionCount = 0;
        ffxQueryDescGetVersions q{};
        q.header.type = FFX_API_QUERY_DESC_TYPE_GET_VERSIONS;
        q.createDescType = FFX_API_CREATE_CONTEXT_DESC_TYPE_UPSCALE;
        q.device = &deviceContext;
        q.outputCount = &versionCount;
        if (query(nullptr, &q.header) == FFX_API_RETURN_OK && versionCount > 0) {
            std::vector<uint64_t> ids(versionCount);
            std::vector<const char*> names(versionCount);
            q.versionIds = ids.data();
            q.versionNames = names.data();
            if (query(nullptr, &q.header) == FFX_API_RETURN_OK) {
                std::printf("versions(%llu):", static_cast<unsigned long long>(versionCount));
                for (uint64_t i = 0; i < versionCount; ++i) {
                    std::printf(" %s(0x%llx)", names[i] ? names[i] : "?",
                                static_cast<unsigned long long>(ids[i]));
                }
                std::printf("\n");
            }
        }
    }

    ffxCreateBackendVKDesc backend{};
    backend.header.type = FFX_API_CREATE_CONTEXT_DESC_TYPE_BACKEND_VK;
    backend.deviceContext = deviceContext;

    ffxCreateContextDescUpscale upscale{};
    upscale.header.type = FFX_API_CREATE_CONTEXT_DESC_TYPE_UPSCALE;
    upscale.header.pNext = &backend.header;
    upscale.flags = FFX_UPSCALE_ENABLE_HIGH_DYNAMIC_RANGE |
                    FFX_UPSCALE_ENABLE_AUTO_EXPOSURE |
                    FFX_UPSCALE_ENABLE_DYNAMIC_RESOLUTION;
    upscale.fpMessage = [](unsigned int type, const wchar_t* message) {
        std::printf("sdk[%d]: %ls\n", static_cast<int>(type), message ? message : L"");
    };
    upscale.maxRenderSize = {1920, 1080};
    upscale.maxUpscaleSize = {3840, 2160};

    ffxContext context = nullptr;
    const ffxReturnCode_t created = create(&context, &upscale.header, nullptr);
    if (created != FFX_API_RETURN_OK || context == nullptr) {
        std::printf("FAIL ffxCreateContext 0x%x\n", static_cast<unsigned>(created));
        vkDestroyDevice(device, nullptr);
        vkDestroyInstance(instance, nullptr);
        dlclose(module);
        return 1;
    }
    std::printf("context created\n");

    destroy(&context, nullptr);
    vkDestroyDevice(device, nullptr);
    vkDestroyInstance(instance, nullptr);
    dlclose(module);
    std::printf("PASS\n");
    return 0;
}
