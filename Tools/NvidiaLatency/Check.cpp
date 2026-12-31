// Standalone probe for a Windows machine with an NVIDIA primary GPU.
// Only the interface registry is simulated. Both devices are owned by this process.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <d3d11.h>
#include <d3d12.h>
#include <dxgi1_4.h>
#include <wrl/client.h>
#include <nvapi.h>
#include <cstdio>
#include <IUnityGraphics.h>
#include <IUnityGraphicsD3D11.h>
#include <IUnityGraphicsD3D12.h>

namespace
{
    IUnityGraphics graphics = {};
    IUnityGraphicsD3D11 dx11 = {};
    IUnityGraphicsD3D12v8 dx12 = {};
    ID3D11Device* device11 = nullptr;
    ID3D12Device* device12 = nullptr;
    IUnityGraphicsDeviceEventCallback onDevice = nullptr;
    UnityGfxRenderer renderer = kUnityGfxRendererNull;

    IUnityInterface* UNITY_INTERFACE_API Find(UnityInterfaceGUID id)
    {
        if (id == GetUnityInterfaceGUID<IUnityGraphics>()) return &graphics;
        if (id == GetUnityInterfaceGUID<IUnityGraphicsD3D11>()) return &dx11;
        if (id == GetUnityInterfaceGUID<IUnityGraphicsD3D12v8>()) return &dx12;
        return nullptr;
    }
}

#define CHECK(expression) do { if (!(expression)) { std::printf("Failed: %s\n", #expression); return 1; } } while (false)

// Submitting only empty presents can leave the driver without a graphics workload.
static int DrawFrame(IDXGISwapChain1* swap, ID3D12CommandQueue* queue)
{
    using Microsoft::WRL::ComPtr;
    const float color[] = { 0.1f, 0.2f, 0.3f, 1 };
    if (device11)
    {
        ComPtr<ID3D11DeviceContext> context;
        ComPtr<ID3D11Texture2D> texture;
        ComPtr<ID3D11RenderTargetView> view;
        device11->GetImmediateContext(&context);
        CHECK(SUCCEEDED(swap->GetBuffer(0, IID_PPV_ARGS(&texture))));
        CHECK(SUCCEEDED(device11->CreateRenderTargetView(texture.Get(), nullptr, &view)));
        context->ClearRenderTargetView(view.Get(), color);
        return 0;
    }

    ComPtr<IDXGISwapChain3> buffers;
    ComPtr<ID3D12Resource> target;
    ComPtr<ID3D12CommandAllocator> allocator;
    ComPtr<ID3D12GraphicsCommandList> list;
    ComPtr<ID3D12DescriptorHeap> heap;
    ComPtr<ID3D12Fence> fence;
    CHECK(SUCCEEDED(swap->QueryInterface(IID_PPV_ARGS(&buffers))));
    CHECK(SUCCEEDED(buffers->GetBuffer(buffers->GetCurrentBackBufferIndex(), IID_PPV_ARGS(&target))));
    CHECK(SUCCEEDED(device12->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&allocator))));
    CHECK(SUCCEEDED(device12->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, allocator.Get(), nullptr, IID_PPV_ARGS(&list))));
    D3D12_DESCRIPTOR_HEAP_DESC desc = {};
    desc.Type = D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
    desc.NumDescriptors = 1;
    CHECK(SUCCEEDED(device12->CreateDescriptorHeap(&desc, IID_PPV_ARGS(&heap))));
    auto handle = heap->GetCPUDescriptorHandleForHeapStart();
    device12->CreateRenderTargetView(target.Get(), nullptr, handle);
    D3D12_RESOURCE_BARRIER barrier = {};
    barrier.Transition.pResource = target.Get();
    barrier.Transition.StateBefore = D3D12_RESOURCE_STATE_PRESENT;
    barrier.Transition.StateAfter = D3D12_RESOURCE_STATE_RENDER_TARGET;
    list->ResourceBarrier(1, &barrier);
    list->ClearRenderTargetView(handle, color, 0, nullptr);
    barrier.Transition.StateBefore = D3D12_RESOURCE_STATE_RENDER_TARGET;
    barrier.Transition.StateAfter = D3D12_RESOURCE_STATE_PRESENT;
    list->ResourceBarrier(1, &barrier);
    CHECK(SUCCEEDED(list->Close()));
    CHECK(SUCCEEDED(device12->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence))));
    ID3D12CommandList* commands[] = { list.Get() };
    queue->ExecuteCommandLists(1, commands);
    CHECK(SUCCEEDED(queue->Signal(fence.Get(), 1)));
    CHECK(SUCCEEDED(fence->SetEventOnCompletion(1, nullptr)));
    return 0;
}

int main()
{
    IUnityInterfaces registry = {};
    registry.GetInterface = Find;
    graphics.GetRenderer = [] { return renderer; };
    graphics.RegisterDeviceEventCallback = [](IUnityGraphicsDeviceEventCallback fn) { onDevice = fn; };
    graphics.UnregisterDeviceEventCallback = [](IUnityGraphicsDeviceEventCallback fn) { if (fn == onDevice) onDevice = nullptr; };
    dx11.GetDevice = [] { return device11; };
    dx12.GetDevice = [] { return device12; };
    auto plugin = LoadLibraryW(L".\\FFOneNvidiaLatency.dll");
    CHECK(plugin);
    auto load = reinterpret_cast<decltype(&UnityPluginLoad)>(GetProcAddress(plugin, "UnityPluginLoad"));
    auto unload = reinterpret_cast<decltype(&UnityPluginUnload)>(GetProcAddress(plugin, "UnityPluginUnload"));
    auto available = reinterpret_cast<int(*)()>(GetProcAddress(plugin, "LatencyAvailable"));
    auto set = reinterpret_cast<int(*)(int)>(GetProcAddress(plugin, "SetLatency"));
    auto pace = reinterpret_cast<int(*)()>(GetProcAddress(plugin, "BeforeInput"));
    CHECK(load && unload && available && set && pace);
    load(&registry);
    CHECK(NvAPI_Initialize() == NVAPI_OK);
    CHECK(onDevice && !available() && !pace());
    for (int version = 11; version <= 12; ++version)
    {
        std::printf("Direct3D %d\n", version);
        renderer = version == 11 ? kUnityGfxRendererD3D11 : kUnityGfxRendererD3D12;
        if (version == 11)
        {
            CHECK(SUCCEEDED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0,
                nullptr, 0, D3D11_SDK_VERSION, &device11, nullptr, nullptr)));
        }
        else
        {
            CHECK(SUCCEEDED(D3D12CreateDevice(nullptr, D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device12))));
        }
        IDXGIFactory2* factory;
        CHECK(SUCCEEDED(CreateDXGIFactory2(0, IID_PPV_ARGS(&factory))));
        ID3D12CommandQueue* queue = nullptr;
        if (device12)
        {
            D3D12_COMMAND_QUEUE_DESC desc = {};
            CHECK(SUCCEEDED(device12->CreateCommandQueue(&desc, IID_PPV_ARGS(&queue))));
        }
        IUnknown* source = device11 ? static_cast<IUnknown*>(device11) : static_cast<IUnknown*>(queue);
        DXGI_SWAP_CHAIN_DESC1 desc = {};
        desc.Width = 256;
        desc.Height = 256;
        desc.SampleDesc.Count = 1;
        desc.BufferCount = 2;
        desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
        desc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL;
        IDXGISwapChain1* swap;
        CHECK(SUCCEEDED(factory->CreateSwapChainForComposition(source, &desc, nullptr, &swap)));
        onDevice(kUnityGfxDeviceEventInitialize);
        CHECK(available() && !set(-1) && !set(3) && !pace());
        IUnknown* device = device11 ? static_cast<IUnknown*>(device11) : static_cast<IUnknown*>(device12);
        const int modes[] = { 1, 2, 0 };
        for (int mode : modes)
        {
            CHECK(set(mode));
            const bool enabled = mode != 0;
            NV_GET_SLEEP_STATUS_PARAMS status = {};
            status.version = NV_GET_SLEEP_STATUS_PARAMS_VER;
            auto matches = [&] { return enabled ? status.bLowLatencyMode && status.bUseGameSleep : !status.bLowLatencyMode; };
            // The driver publishes low latency state asynchronously, after several presents.
            int frames = 0;
            do
            {
                CHECK((pace() != 0) == enabled);
                CHECK(DrawFrame(swap, queue) == 0);
                CHECK(SUCCEEDED(swap->Present(0, 0)));
                Sleep(8);
                CHECK(NvAPI_D3D_GetSleepStatus(device, &status) == NVAPI_OK);
                ++frames;
            }
            while (frames < 240 && (frames < 16 || !matches()));
            std::printf("Mode %d after %d frames: latency %d, game sleep %d\n", mode, frames,
                status.bLowLatencyMode, status.bUseGameSleep);
            CHECK(matches());
            if (mode == 2)
            {
                onDevice(kUnityGfxDeviceEventBeforeReset);
                CHECK(!available() && !pace());
                onDevice(kUnityGfxDeviceEventAfterReset);
                CHECK(available() && pace());
            }
        }
        onDevice(kUnityGfxDeviceEventShutdown);
        CHECK(!available() && !pace());
        swap->Release();
        if (queue) queue->Release();
        factory->Release();
        if (device11) { device11->Release(); device11 = nullptr; }
        if (device12) { device12->Release(); device12 = nullptr; }
    }
    unload();
    NvAPI_Unload();
    CHECK(!onDevice && !available());
    FreeLibrary(plugin);
    std::puts("NVAPI low latency, Boost, device reset and shutdown passed.");
    return 0;
}
