#include "FrameGeneration.h"
#include <DirectXMath.h>
#include <atomic>
#include <cstdio>
#include <mutex>
#include <string>
#include <sl.h>
#include <sl_helpers.h>
#include <sl_security.h>

extern "C" IMAGE_DOS_HEADER __ImageBase;

namespace ff
{
    namespace
    {
        using namespace DirectX;
        const sl::ViewportHandle viewport{ 0 };
        constexpr sl::Feature features[] = { sl::kFeatureDLSS_G, sl::kFeatureReflex, sl::kFeaturePCL };

        bool Check(sl::Result result, const char* action)
        {
            if (result == sl::Result::eOk) return true;
            char message[160];
            sprintf_s(message, "NVIDIA Streamline %s failed (%s)", action, sl::getResultAsStr(result));
            Log(message);
            return false;
        }

        // Resolve only the Streamline API. Unity and the AMD backend keep using native DXGI.
        struct Streamline
        {
            HMODULE library{};
            SL_FUN_DECL(slInit);
            SL_FUN_DECL(slShutdown);
            SL_FUN_DECL(slSetD3DDevice);
            SL_FUN_DECL(slIsFeatureSupported);
            SL_FUN_DECL(slUpgradeInterface);
            SL_FUN_DECL(slGetNewFrameToken);
            SL_FUN_DECL(slSetTagForFrame);
            SL_FUN_DECL(slSetConstants);
            SL_FUN_DECL(slGetFeatureFunction);
            SL_FUN_DECL(slDLSSGSetOptions);
            SL_FUN_DECL(slDLSSGGetState);
            SL_FUN_DECL(slReflexSetOptions);
            SL_FUN_DECL(slReflexGetState);
            SL_FUN_DECL(slReflexSleep);
            SL_FUN_DECL(slPCLSetMarker);

            bool Load()
            {
                wchar_t path[32768];
                DWORD length = GetModuleFileNameW(reinterpret_cast<HMODULE>(&__ImageBase), path, _countof(path));
                if (!length || length >= _countof(path)) return false;
                std::wstring folder(path, length);
                auto separator = folder.find_last_of(L"\\/");
                if (separator == std::wstring::npos) return false;
                folder.resize(separator);
                auto file = folder + L"\\sl.interposer.dll";
                if (!sl::security::verifyEmbeddedSignature(file.c_str())) return false;
                library = LoadLibraryExW(file.c_str(), nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
                if (!library) return false;
#define LOAD_SL(name) if (!(name = reinterpret_cast<PFun_##name*>(GetProcAddress(library, #name)))) return false
                LOAD_SL(slInit);
                LOAD_SL(slShutdown);
                LOAD_SL(slSetD3DDevice);
                LOAD_SL(slIsFeatureSupported);
                LOAD_SL(slUpgradeInterface);
                LOAD_SL(slGetNewFrameToken);
                LOAD_SL(slSetTagForFrame);
                LOAD_SL(slSetConstants);
                LOAD_SL(slGetFeatureFunction);
#undef LOAD_SL
                sl::Preferences preferences{};
                auto directory = folder.c_str();
                preferences.pathsToPlugins = &directory;
                preferences.numPathsToPlugins = 1;
                preferences.flags = sl::PreferenceFlags::eDisableCLStateTracking |
                    sl::PreferenceFlags::eUseManualHooking | sl::PreferenceFlags::eUseDXGIFactoryProxy |
                    sl::PreferenceFlags::eUseFrameBasedResourceTagging;
                preferences.featuresToLoad = features;
                preferences.numFeaturesToLoad = _countof(features);
                preferences.engine = sl::EngineType::eUnity;
                preferences.engineVersion = "6000.7.1f1";
                preferences.projectId = "347a056d-e184-8a74-4930-9f897665ab29";
                preferences.renderAPI = sl::RenderAPI::eD3D12;
                return Check(slInit(preferences, sl::kSDKVersion), "initialization");
            }

            bool Bind(ID3D12Device* device)
            {
                auto luid = device->GetAdapterLuid();
                sl::AdapterInfo adapter{};
                adapter.deviceLUID = reinterpret_cast<uint8_t*>(&luid);
                adapter.deviceLUIDSizeInBytes = sizeof(luid);
                for (auto feature : features)
                    if (!Check(slIsFeatureSupported(feature, adapter), "feature support")) return false;
                if (!Check(slSetD3DDevice(device), "D3D12 device")) return false;
#define LOAD_FEATURE(feature, name) if (!Check(slGetFeatureFunction(feature, #name, reinterpret_cast<void*&>(name)), #name) || !name) return false
                LOAD_FEATURE(sl::kFeatureDLSS_G, slDLSSGSetOptions);
                LOAD_FEATURE(sl::kFeatureDLSS_G, slDLSSGGetState);
                LOAD_FEATURE(sl::kFeatureReflex, slReflexSetOptions);
                LOAD_FEATURE(sl::kFeatureReflex, slReflexGetState);
                LOAD_FEATURE(sl::kFeatureReflex, slReflexSleep);
                LOAD_FEATURE(sl::kFeaturePCL, slPCLSetMarker);
#undef LOAD_FEATURE
                sl::ReflexState state{};
                return Check(slReflexGetState(state), "Reflex state") && state.lowLatencyAvailable;
            }

            sl::FrameToken* Token(uint64_t id)
            {
                uint32_t index = static_cast<uint32_t>(id);
                sl::FrameToken* token{};
                return Check(slGetNewFrameToken(token, &index), "frame token") ? token : nullptr;
            }
        };

        sl::float4x4 Matrix(FXMMATRIX value)
        {
            XMFLOAT4X4 data;
            XMStoreFloat4x4(&data, value);
            sl::float4x4 matrix;
            for (int i = 0; i < 4; ++i)
                matrix[i] = { data.m[i][0], data.m[i][1], data.m[i][2], data.m[i][3] };
            return matrix;
        }

        sl::float3 XYZ(FXMVECTOR value)
        {
            return { XMVectorGetX(value), XMVectorGetY(value), XMVectorGetZ(value) };
        }

        class NvidiaGenerator final : public Generator
        {
            Streamline api;
            bool initialized{}, reflex{};
            std::atomic<bool> ready{};
            ID3D12Device* bound{};
            std::mutex input;
            ComPtr<IDXGISwapChain3> swap;
            sl::FrameToken* current{};
            XMMATRIX previousView{}, previousProjection{};
            uint64_t previousId{};
            bool history{}, tearing{};

            bool Constants(const Frame& frame)
            {
                // Unity columns are the rows of the corresponding row-vector transform.
                XMFLOAT4X4 v(frame.view), p(frame.projection);
                auto view = XMLoadFloat4x4(&v);
                auto projection = XMLoadFloat4x4(&p);
                auto world = XMMatrixInverse(nullptr, view);
                auto unproject = XMMatrixInverse(nullptr, projection);
                bool reset = frame.reset || !history || previousId + 1 != frame.id;
                auto toPrevious = reset ? XMMatrixIdentity() : unproject * (world * previousView) * previousProjection;
                auto toCurrent = XMMatrixInverse(nullptr, toPrevious);
                if (XMMatrixIsNaN(toCurrent) || XMMatrixIsInfinite(toCurrent) || !frame.height) return false;

                sl::Constants c{};
                c.cameraViewToClip = Matrix(projection);
                c.clipToCameraView = Matrix(unproject);
                c.clipToPrevClip = Matrix(toPrevious);
                c.prevClipToClip = Matrix(toCurrent);
                c.cameraRight = XYZ(world.r[0]);
                c.cameraUp = XYZ(world.r[1]);
                c.cameraFwd = XYZ(XMVectorNegate(world.r[2]));
                c.cameraPos = XYZ(world.r[3]);
                c.cameraNear = frame.nearPlane;
                c.cameraFar = frame.farPlane;
                c.cameraFOV = frame.fovY;
                c.cameraAspectRatio = float(frame.width) / frame.height;
                c.jitterOffset = { frame.jitterX, frame.jitterY };
                c.mvecScale = { 1, 1 };
                c.depthInverted = sl::eTrue;
                c.cameraMotionIncluded = sl::eTrue;
                c.motionVectors3D = sl::eFalse;
                c.orthographicProjection = p._44 == 1 ? sl::eTrue : sl::eFalse;
                c.reset = reset ? sl::eTrue : sl::eFalse;
                if (!Check(api.slSetConstants(c, *current, viewport), "frame constants")) return false;
                previousView = view;
                previousProjection = projection;
                previousId = frame.id;
                history = true;
                return true;
            }

        public:
            void Preload()
            {
                std::scoped_lock lock(input);
                if (api.library) return;
                initialized = api.Load();
                if (!initialized) Log("NVIDIA Streamline unavailable. Check the signed x64 release modules.");
            }

            bool Available(ID3D12Device* device) override
            {
                std::scoped_lock lock(input);
                if (!initialized || !device) return false;
                if (!bound)
                {
                    bound = device;
                    ready = api.Bind(device);
                }
                return bound == device && ready;
            }

            void BeforeInput(uint64_t id)
            {
                std::scoped_lock lock(input);
                if (!ready) return;
                if (!reflex)
                {
                    sl::ReflexOptions options{};
                    options.mode = sl::ReflexMode::eLowLatency;
                    reflex = Check(api.slReflexSetOptions(options), "Reflex enable");
                    if (!reflex) { ready = false; return; }
                }
                auto token = api.Token(id);
                ready = token && Check(api.slReflexSleep(*token), "Reflex sleep") &&
                    Check(api.slPCLSetMarker(sl::PCLMarker::eSimulationStart, *token), "simulation start");
            }

            void BeforeRender(uint64_t id)
            {
                std::scoped_lock lock(input);
                if (!ready || !reflex) return;
                auto token = api.Token(id);
                ready = token && Check(api.slPCLSetMarker(sl::PCLMarker::eSimulationEnd, *token), "simulation end") &&
                    Check(api.slPCLSetMarker(sl::PCLMarker::eRenderSubmitStart, *token), "render start");
            }

            IDXGISwapChain3* Open(const Output& output) override
            {
                if (!Available(output.device) || !output.queue || !output.window) return nullptr;
                ComPtr<IDXGIFactory2> factory;
                if (FAILED(CreateDXGIFactory2(0, IID_PPV_ARGS(&factory)))) return nullptr;
                auto native = factory.Get();
                if (!Check(api.slUpgradeInterface(reinterpret_cast<void**>(factory.GetAddressOf())), "DXGI factory") ||
                    factory.Get() == native) return nullptr;

                ComPtr<IDXGIFactory5> dxgi5;
                BOOL supported = FALSE;
                tearing = SUCCEEDED(factory.As(&dxgi5)) && SUCCEEDED(dxgi5->CheckFeatureSupport(
                    DXGI_FEATURE_PRESENT_ALLOW_TEARING, &supported, sizeof(supported))) && supported;
                DXGI_SWAP_CHAIN_DESC1 desc{};
                desc.Width = output.width;
                desc.Height = output.height;
                desc.Format = output.format;
                desc.SampleDesc.Count = 1;
                desc.BufferCount = 3;
                desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
                desc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
                desc.AlphaMode = DXGI_ALPHA_MODE_IGNORE;
                desc.Flags = tearing ? DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING : 0;
                ComPtr<IDXGISwapChain1> chain;
                if (FAILED(factory->CreateSwapChainForHwnd(output.queue, output.window, &desc, nullptr, nullptr, &chain)) ||
                    !chain || FAILED(chain.As(&swap))) return nullptr;
                factory->MakeWindowAssociation(output.window, DXGI_MWA_NO_ALT_ENTER);
                sl::DLSSGState state{};
                if (!Check(api.slDLSSGGetState(viewport, state, nullptr), "DLSS-G capabilities") ||
                    output.width < state.minWidthOrHeight || output.height < state.minWidthOrHeight)
                {
                    Log("NVIDIA DLSS-G unavailable at this resolution.");
                    Close();
                    return nullptr;
                }
                sl::DLSSGOptions options{};
                options.mode = sl::DLSSGMode::eOn;
                options.numFramesToGenerate = 1;
                if (!Check(api.slDLSSGSetOptions(viewport, options), "DLSS-G enable"))
                {
                    Close();
                    return nullptr;
                }
                return swap.Get();
            }

            bool Prepare(const Frame& frame, ID3D12GraphicsCommandList* commands) override
            {
                if (!ready || !swap || !frame.depth || !frame.motion || !frame.hudless || !commands) return false;
                current = api.Token(frame.id);
                if (!current || !Constants(frame)) return false;
                constexpr auto state = D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
                sl::Resource depth(sl::ResourceType::eTex2d, frame.depth, state);
                sl::Resource motion(sl::ResourceType::eTex2d, frame.motion, state);
                sl::Resource color(sl::ResourceType::eTex2d, frame.hudless, state);
                const sl::Extent render{ 0, 0, frame.renderWidth, frame.renderHeight };
                const sl::Extent display{ 0, 0, frame.width, frame.height };
                constexpr auto life = sl::ResourceLifecycle::eValidUntilPresent;
                const sl::ResourceTag tags[] = {
                    { &depth, sl::kBufferTypeDepth, life, &render },
                    { &motion, sl::kBufferTypeMotionVectors, life, &render },
                    { &color, sl::kBufferTypeHUDLessColor, life, &display }
                };
                return Check(api.slSetTagForFrame(*current, viewport, tags, _countof(tags), commands), "tag inputs");
            }

            bool Present(UINT interval, UINT flags) override
            {
                if (!swap || !current ||
                    !Check(api.slPCLSetMarker(sl::PCLMarker::eRenderSubmitEnd, *current), "render end") ||
                    !Check(api.slPCLSetMarker(sl::PCLMarker::ePresentStart, *current), "present start")) return false;
                if (!tearing || interval) flags &= ~DXGI_PRESENT_ALLOW_TEARING;
                auto hr = swap->Present(interval, flags);
                if (!Check(api.slPCLSetMarker(sl::PCLMarker::ePresentEnd, *current), "present end") || FAILED(hr)) return false;
                sl::DLSSGState state{};
                if (!Check(api.slDLSSGGetState(viewport, state, nullptr), "DLSS-G state")) return false;
                if (state.status == sl::DLSSGStatus::eOk) return true;
                char message[96];
                sprintf_s(message, "NVIDIA DLSS-G reported status 0x%X", unsigned(state.status));
                Log(message);
                return false;
            }

            void Close() override
            {
                if (swap)
                {
                    Check(api.slDLSSGSetOptions(viewport, {}), "DLSS-G disable");
                    if (current)
                    {
                        const sl::ResourceTag clear[] = {
                            { nullptr, sl::kBufferTypeDepth, {} }, { nullptr, sl::kBufferTypeMotionVectors, {} },
                            { nullptr, sl::kBufferTypeHUDLessColor, {} }
                        };
                        Check(api.slSetTagForFrame(*current, viewport, clear, _countof(clear), nullptr), "clear inputs");
                    }
                    swap.Reset();
                    current = nullptr;
                    history = false;
                }
                std::scoped_lock lock(input);
                if (reflex) Check(api.slReflexSetOptions({}), "Reflex disable");
                reflex = false;
            }

            void Shutdown() override
            {
                Close();
                std::scoped_lock lock(input);
                if (initialized) Check(api.slShutdown(), "shutdown");
                if (api.library) FreeLibrary(api.library);
                api = {};
                initialized = ready = false;
                bound = nullptr;
            }
        };

        NvidiaGenerator nvidia;
    }

    Generator& Nvidia() { return nvidia; }
    void NvidiaPreload() { nvidia.Preload(); }
    void NvidiaBeforeInput(uint64_t frameId) { nvidia.BeforeInput(frameId); }
    void NvidiaBeforeRender(uint64_t frameId) { nvidia.BeforeRender(frameId); }
}
