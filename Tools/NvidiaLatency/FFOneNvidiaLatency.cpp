// Unity owns the D3D device. NVAPI settings are local to this device.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <d3d11.h>
#include <d3d12.h>
#include <nvapi.h>
#include <IUnityGraphics.h>
#include <IUnityGraphicsD3D11.h>
#include <IUnityGraphicsD3D12.h>

namespace
{
    IUnityInterfaces* interfaces = nullptr;
    IUnityGraphics* graphics = nullptr;
    IUnknown* device = nullptr;
    bool initialized = false;
    int requested = 0;
    int active = 0;

    // Graphics teardown can overlap the main thread's before-input callback.
    SRWLOCK deviceLock = SRWLOCK_INIT;
    struct DeviceGuard
    {
        DeviceGuard() { AcquireSRWLockExclusive(&deviceLock); }
        ~DeviceGuard() { ReleaseSRWLockExclusive(&deviceLock); }
    };

    bool SetMode(int mode)
    {
        if (!device) return false;
        if (mode == active) return true;
        NV_SET_SLEEP_MODE_PARAMS settings = {};
        settings.version = NV_SET_SLEEP_MODE_PARAMS_VER;
        settings.bLowLatencyMode = mode != 0;
        settings.bLowLatencyBoost = mode == 2;
        if (NvAPI_D3D_SetSleepMode(device, &settings) != NVAPI_OK) return false;
        active = mode;
        return true;
    }

    void ReleaseDevice()
    {
        if (active) SetMode(0);
        active = 0;
        device = nullptr;
        if (initialized) NvAPI_Unload();
        initialized = false;
    }

    void UNITY_INTERFACE_API OnDeviceEvent(UnityGfxDeviceEventType event)
    {
        DeviceGuard guard;
        if (event == kUnityGfxDeviceEventBeforeReset || event == kUnityGfxDeviceEventShutdown)
        {
            ReleaseDevice();
            return;
        }
        if (device || (event != kUnityGfxDeviceEventInitialize && event != kUnityGfxDeviceEventAfterReset)) return;
        IUnknown* native = nullptr;
        if (graphics->GetRenderer() == kUnityGfxRendererD3D11)
        {
            if (auto* api = interfaces->Get<IUnityGraphicsD3D11>()) native = api->GetDevice();
        }
        else if (graphics->GetRenderer() == kUnityGfxRendererD3D12)
        {
            if (auto* api = interfaces->Get<IUnityGraphicsD3D12v8>()) native = api->GetDevice();
        }
        if (!native || NvAPI_Initialize() != NVAPI_OK) return;
        initialized = true;
        NV_GET_SLEEP_STATUS_PARAMS status = {};
        status.version = NV_GET_SLEEP_STATUS_PARAMS_VER;
        if (NvAPI_D3D_GetSleepStatus(native, &status) != NVAPI_OK)
        {
            ReleaseDevice();
            return;
        }
        device = native;
        if (requested && !SetMode(requested)) ReleaseDevice();
    }
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces* unity)
{
    interfaces = unity;
    graphics = interfaces->Get<IUnityGraphics>();
    if (!graphics) return;
    graphics->RegisterDeviceEventCallback(OnDeviceEvent);
    OnDeviceEvent(kUnityGfxDeviceEventInitialize);
}

extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginUnload()
{
    if (graphics) graphics->UnregisterDeviceEventCallback(OnDeviceEvent);
    DeviceGuard guard;
    ReleaseDevice();
    requested = 0;
    graphics = nullptr;
    interfaces = nullptr;
}

extern "C" int UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API LatencyAvailable()
{
    DeviceGuard guard;
    return device != nullptr;
}

extern "C" int UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API SetLatency(int mode)
{
    DeviceGuard guard;
    if (mode < 0 || mode > 2) return 0;
    requested = mode;
    if (SetMode(mode)) return 1;
    requested = 0;
    if (active) SetMode(0);
    return 0;
}

extern "C" int UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API BeforeInput()
{
    DeviceGuard guard;
    if (!device || !active) return 0;
    return NvAPI_D3D_Sleep(device) == NVAPI_OK;
}
