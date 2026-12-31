#pragma once
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <dxgi1_6.h>
#include <d3d12.h>
#include <wrl/client.h>
#include <cstdint>

namespace ff
{
    using Microsoft::WRL::ComPtr;

    struct Output
    {
        ID3D12Device* device;
        ID3D12CommandQueue* queue;
        HWND window;
        UINT width, height;
        DXGI_FORMAT format;
    };

    // Matches WorldFrameGeneration.Frame. Reversed Z, unjittered motion in
    // current-to-previous UVs, column-major GPU projection and view matrices.
    struct Frame
    {
        ID3D12Resource* depth;
        ID3D12Resource* motion;
        ID3D12Resource* hudless;
        UINT width, height, renderWidth, renderHeight;
        float nearPlane, farPlane, fovY, deltaMs;
        float jitterX, jitterY;
        float projection[16], view[16];
        UINT reset, mode;
        uint64_t id;
    };

    // All three input textures are in NON_PIXEL_SHADER_RESOURCE state.
    // The host copies Unity's final image to the proxy before Prepare, then
    // submits the list, calls Present and drains the queue before Close.
    struct Generator
    {
        virtual bool Available(ID3D12Device* device) = 0;
        virtual IDXGISwapChain3* Open(const Output& output) = 0;
        virtual bool Prepare(const Frame& frame, ID3D12GraphicsCommandList* commands) = 0;
        virtual bool Present(UINT interval, UINT flags) = 0;
        virtual void Close() = 0;
        virtual void Shutdown() = 0;
        virtual ~Generator() = default;
    };

    Generator& Amd();
    Generator& Nvidia();
    void NvidiaPreload();
    void NvidiaBeforeInput(uint64_t frameId);
    void NvidiaBeforeRender(uint64_t frameId);
    void Log(const char* message);
}
