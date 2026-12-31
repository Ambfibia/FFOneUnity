#include "FrameGeneration.h"
#ifndef _WINDOWS
#define _WINDOWS
#endif
#include <api/include/ffx_api_loader.h>
#include <framegeneration/include/ffx_framegeneration.h>
#include <framegeneration/include/dx12/ffx_api_framegeneration_dx12.h>
#include <atomic>
#include <cstdio>
#include <string>

namespace ff
{
    namespace
    {
        bool Check(ffxReturnCode_t result, const char* operation)
        {
            if (result == FFX_API_RETURN_OK) return true;
            char text[160];
            std::snprintf(text, sizeof(text), "AMD FSR %s failed (%u)", operation, result);
            Log(text);
            return false;
        }

        class AmdGenerator final : public Generator
        {
            HMODULE loader = nullptr;
            ffxFunctions api{};
            ffxContext swapContext = nullptr;
            ffxContext generation = nullptr;
            ComPtr<IDXGIFactory5> factory;
            ComPtr<IDXGISwapChain4> swap;
            DXGI_SWAP_CHAIN_DESC1 desc{};
            std::atomic<bool> failed = false;
            uint64_t lastFrame = 0;

            bool Load()
            {
                if (loader) return true;
                HMODULE plugin;
                wchar_t path[32768];
                if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                    reinterpret_cast<LPCWSTR>(&Check), &plugin)) return false;
                DWORD length = GetModuleFileNameW(plugin, path, ARRAYSIZE(path));
                if (!length || length >= ARRAYSIZE(path)) return false;
                std::wstring dir(path, length);
                dir.resize(dir.find_last_of(L"\\/") + 1);
                loader = LoadLibraryExW((dir + L"amd_fidelityfx_loader_dx12.dll").c_str(), nullptr,
                    LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
                if (!loader) return false;
                ffxLoadFunctions(&api, loader);
                if (api.CreateContext && api.DestroyContext && api.Query && api.Configure && api.Dispatch) return true;
                Shutdown();
                return false;
            }

            bool CreateSwap(const Output& o)
            {
                if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory)))) return false;
                desc = {};
                desc.Width = o.width;
                desc.Height = o.height;
                desc.Format = o.format;
                desc.SampleDesc.Count = 1;
                desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
                desc.BufferCount = 3;
                desc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
                desc.AlphaMode = DXGI_ALPHA_MODE_IGNORE;
                BOOL tearing = FALSE;
                if (SUCCEEDED(factory->CheckFeatureSupport(DXGI_FEATURE_PRESENT_ALLOW_TEARING, &tearing, sizeof(tearing))) && tearing)
                    desc.Flags = DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING;

                ffxCreateContextDescFrameGenerationSwapChainVersionDX12 version{};
                version.header.type = FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATIONSWAPCHAIN_VERSION_DX12;
                version.version = FFX_FRAMEGENERATION_SWAPCHAIN_DX12_VERSION;
                ffxCreateContextDescFrameGenerationSwapChainForHwndDX12 create{};
                create.header = { FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATIONSWAPCHAIN_FOR_HWND_DX12, &version.header };
                create.swapchain = swap.GetAddressOf();
                create.hwnd = o.window;
                create.desc = &desc;
                create.dxgiFactory = factory.Get();
                create.gameQueue = o.queue;
                return Check(api.CreateContext(&swapContext, &create.header, nullptr), "swap chain creation") && swap;
            }

            bool CreateGeneration(const Output& o)
            {
                ffxCreateBackendDX12Desc backend{};
                backend.header.type = FFX_API_CREATE_CONTEXT_DESC_TYPE_BACKEND_DX12;
                backend.device = o.device;
                ffxCreateContextDescFrameGenerationHudless hudless{};
                hudless.header = { FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATION_HUDLESS, &backend.header };
                hudless.hudlessBackBufferFormat = FFX_API_SURFACE_FORMAT_R8G8B8A8_UNORM;
                ffxCreateContextDescFrameGenerationVersion version{};
                version.header = { FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATION_VERSION, &hudless.header };
                version.version = FFX_FRAMEGENERATION_VERSION;
                ffxCreateContextDescFrameGeneration create{};
                create.header = { FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATION, &version.header };
                create.displaySize = create.maxRenderSize = { o.width, o.height };
                create.flags = FFX_FRAMEGENERATION_ENABLE_DEPTH_INVERTED;
                create.backBufferFormat = ffxApiGetSurfaceFormatDX12(o.format);
                return Check(api.CreateContext(&generation, &create.header, nullptr), "context creation");
            }

            static ffxReturnCode_t Generate(ffxDispatchDescFrameGeneration* data, void* context)
            {
                auto& self = *static_cast<AmdGenerator*>(context);
                auto result = self.api.Dispatch(&self.generation, &data->header);
                if (!Check(result, "interpolation")) self.failed = true;
                return result;
            }

        public:
            bool Available(ID3D12Device* device) override
            {
                if (!device || !Load()) return false;
                uint64_t count = 0;
                ffxQueryDescGetVersions query{};
                query.header.type = FFX_API_QUERY_DESC_TYPE_GET_VERSIONS;
                query.createDescType = FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATION;
                query.device = device;
                query.outputCount = &count;
                return Check(api.Query(nullptr, &query.header), "provider query") && count != 0;
            }

            IDXGISwapChain3* Open(const Output& output) override
            {
                Close();
                if (!Available(output.device) || !CreateSwap(output) || !CreateGeneration(output))
                {
                    Close();
                    return nullptr;
                }
                return swap.Get();
            }

            bool Prepare(const Frame& f, ID3D12GraphicsCommandList* commands) override
            {
                if (!generation || failed || !commands || !f.depth || !f.motion || !f.hudless ||
                    !f.renderWidth || !f.renderHeight || f.width != desc.Width || f.height != desc.Height ||
                    f.renderWidth > desc.Width || f.renderHeight > desc.Height) return false;

                ffxConfigureDescFrameGeneration config{};
                config.header.type = FFX_API_CONFIGURE_DESC_TYPE_FRAMEGENERATION;
                config.swapChain = swap.Get();
                config.frameGenerationEnabled = true;
                config.frameGenerationCallback = Generate;
                config.frameGenerationCallbackUserContext = this;
                config.generationRect = { 0, 0, int(f.width), int(f.height) };
                config.HUDLessColor = ffxApiGetResourceDX12(f.hudless);
                config.frameID = f.id;
                if (!Check(api.Configure(&generation, &config.header), "configuration")) return false;

                ffxDispatchDescFrameGenerationPrepareV2 prep{};
                prep.header.type = FFX_API_DISPATCH_DESC_TYPE_FRAMEGENERATION_PREPARE_V2;
                prep.frameID = f.id;
                prep.reset = f.reset || !lastFrame || f.id != lastFrame + 1;
                prep.commandList = commands;
                prep.renderSize = { f.renderWidth, f.renderHeight };
                prep.motionVectorScale = { float(f.renderWidth), float(f.renderHeight) };
                prep.jitterOffset = { f.jitterX, f.jitterY };
                prep.frameTimeDelta = f.deltaMs;
                prep.cameraNear = f.nearPlane;
                prep.cameraFar = f.farPlane;
                prep.cameraFovAngleVertical = f.fovY;
                prep.viewSpaceToMetersFactor = 1;
                prep.depth = ffxApiGetResourceDX12(f.depth);
                prep.motionVectors = ffxApiGetResourceDX12(f.motion);
                // Invert Unity's rigid world-to-camera transform. The camera looks along -Z.
                for (int i = 0; i < 3; ++i)
                {
                    const float* column = f.view + 4 * i;
                    prep.cameraRight[i] = column[0];
                    prep.cameraUp[i] = column[1];
                    prep.cameraForward[i] = -column[2];
                    prep.cameraPosition[i] = -(column[0] * f.view[12] + column[1] * f.view[13] + column[2] * f.view[14]);
                }
                lastFrame = f.id;
                return Check(api.Dispatch(&generation, &prep.header), "preparation");
            }

            bool Present(UINT interval, UINT flags) override
            {
                if (interval || !(desc.Flags & DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING)) flags &= ~DXGI_PRESENT_ALLOW_TEARING;
                return swap && SUCCEEDED(swap->Present(interval, flags)) && !failed;
            }

            void Close() override
            {
                if (swapContext)
                {
                    // The proxy has its own presentation queue, independent of Unity's graphics fence.
                    ffxDispatchDescFrameGenerationSwapChainWaitForPresentsDX12 wait{};
                    wait.header.type = FFX_API_DISPATCH_DESC_TYPE_FRAMEGENERATIONSWAPCHAIN_WAIT_FOR_PRESENTS_DX12;
                    Check(api.Dispatch(&swapContext, &wait.header), "present drain");
                }
                if (generation)
                {
                    ffxConfigureDescFrameGeneration disable{};
                    disable.header.type = FFX_API_CONFIGURE_DESC_TYPE_FRAMEGENERATION;
                    disable.swapChain = swap.Get();
                    disable.frameID = lastFrame + 1;
                    Check(api.Configure(&generation, &disable.header), "disable");
                    Check(api.DestroyContext(&generation, nullptr), "context teardown");
                    generation = nullptr;
                }
                if (swapContext)
                {
                    Check(api.DestroyContext(&swapContext, nullptr), "swap chain teardown");
                    swapContext = nullptr;
                }
                swap.Reset();
                factory.Reset();
                lastFrame = 0;
                failed = false;
            }

            void Shutdown() override
            {
                Close();
                if (loader) FreeLibrary(loader);
                loader = nullptr;
                api = {};
            }
        };
    }

    Generator& Amd()
    {
        static AmdGenerator generator;
        return generator;
    }
}
