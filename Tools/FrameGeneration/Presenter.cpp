#include "FrameGeneration.h"
#include "IUnityGraphics.h"
#include "IUnityGraphicsD3D12.h"
#include "IUnityRenderingExtensions.h"
#include "IUnityLog.h"
#include <atomic>
#include <memory>
#include <mutex>
#include <vector>

namespace ff
{
    static IUnityGraphics* graphics;
    static IUnityGraphicsD3D12v8* unity;
    static IUnityLog* logger;
    static ID3D12Device* device;
    static int captureEvent;
    static std::atomic<HWND> parent, surface;
    static std::atomic<UINT> failed;
    static_assert(sizeof(Frame) == 208);

    void Log(const char* message)
    {
        if (logger) UNITY_LOG(logger, message);
    }

    // Unity owns its swap chain and all its buffers. The SDKs need to create
    // their own proxy chains, so they present into a non-interactive child of
    // the player window. Always leave the original chain available for fallback.
    static void UpdateSurface()
    {
        HWND main = parent.load();
        if (!main || !IsWindow(main)) return;
        HWND child = surface.load();
        if (!child || GetParent(child) != main)
        {
            child = CreateWindowExW(WS_EX_NOACTIVATE | WS_EX_TRANSPARENT, L"STATIC", nullptr,
                WS_CHILD | WS_DISABLED | SS_BLACKRECT, 0, 0, 1, 1, main, nullptr, GetModuleHandleW(nullptr), nullptr);
            surface = child;
        }
        RECT bounds{}, client{};
        if (child && GetClientRect(main, &bounds) && GetClientRect(child, &client) &&
            (client.right != bounds.right || client.bottom != bounds.bottom))
            SetWindowPos(child, HWND_TOP, 0, 0, bounds.right, bounds.bottom, SWP_NOACTIVATE);
    }

    static void Transition(ID3D12GraphicsCommandList*, ID3D12Resource*, D3D12_RESOURCE_STATES, D3D12_RESOURCE_STATES);

    // A COM reference keeps the object alive, but Unity can evict its heap at a
    // flush (e.g. ReadPixels). Snapshot the inputs on Unity's command list while
    // the RenderGraph pass still owns the textures.
    struct Inputs
    {
        ComPtr<ID3D12Resource> depth, motion, color;
        UINT64 recorded = 0;

        static bool Copy(ID3D12GraphicsCommandList* list, ID3D12Resource*& source,
                         ComPtr<ID3D12Resource>& dest, DXGI_FORMAT format)
        {
            auto desc = source->GetDesc();
            if (!dest || dest->GetDesc().Width != desc.Width || dest->GetDesc().Height != desc.Height)
            {
                desc.Flags = D3D12_RESOURCE_FLAG_NONE;
                desc.Format = format;
                D3D12_HEAP_PROPERTIES heap{};
                heap.Type = D3D12_HEAP_TYPE_DEFAULT;
                dest.Reset();
                if (FAILED(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc,
                    D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&dest)))) return false;
            }
            else Transition(list, dest.Get(), D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, D3D12_RESOURCE_STATE_COPY_DEST);
            unity->RequestResourceState(source, D3D12_RESOURCE_STATE_COPY_SOURCE);
            list->CopyResource(dest.Get(), source);
            Transition(list, dest.Get(), D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
            source = dest.Get();
            return true;
        }

        bool Record(Frame& frame)
        {
            UnityGraphicsD3D12RecordingState state{};
            if (!unity->CommandRecordingState(&state) || !state.commandList) return false;
            recorded = unity->GetNextFrameFenceValue();
            return Copy(state.commandList, frame.depth, depth, DXGI_FORMAT_R32_FLOAT) &&
                Copy(state.commandList, frame.motion, motion, DXGI_FORMAT_R16G16_FLOAT) &&
                Copy(state.commandList, frame.hudless, color, DXGI_FORMAT_R8G8B8A8_UNORM);
        }
    };

    static std::vector<std::shared_ptr<Inputs>> pool;

    static std::shared_ptr<Inputs> AcquireInputs()
    {
        const auto done = unity->GetFrameFence()->GetCompletedValue();
        for (auto& inputs : pool)
            if (inputs.use_count() == 1 && inputs->recorded <= done) return inputs;
        return pool.emplace_back(std::make_shared<Inputs>());
    }

    struct Pending
    {
        Frame frame;
        ComPtr<ID3D12Resource> depth, motion, color;
        std::shared_ptr<Inputs> inputs;
        ID3D12CommandQueue* queue = nullptr;
        explicit Pending(const Frame& input) : frame(input), depth(input.depth), motion(input.motion), color(input.hudless) {}
    };

    static std::unique_ptr<Pending> pending;
    static std::mutex guard;

    // Recording and submission can run on different threads. Let Unity insert
    // transitions for its own render textures, then flush before accessing DXGI.
    static void UNITY_INTERFACE_API Capture(int id, void* data)
    {
        auto packet = static_cast<Pending*>(data);
        if (id == captureEvent)
        {
            std::lock_guard lock(guard);
            packet->inputs = AcquireInputs();
            if (!packet->inputs->Record(packet->frame))
            {
                Log("FFOne: could not record frame inputs. Resuming Unity presentation.");
                failed.fetch_or(1u << packet->frame.mode);
            }
        }
        else
        {
            packet->queue = unity->GetCommandQueue();
            std::lock_guard lock(guard);
            if (pending && !failed.load())
            {
                Log("FFOne: Unity did not request the frame presentation override. Frame generation disabled.");
                failed.fetch_or(1u << packet->frame.mode);
            }
            pending.reset(packet);
        }
    }

    static void Transition(ID3D12GraphicsCommandList* list, ID3D12Resource* resource,
                           D3D12_RESOURCE_STATES before, D3D12_RESOURCE_STATES after)
    {
        D3D12_RESOURCE_BARRIER barrier{};
        barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        barrier.Transition = { resource, D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES, before, after };
        list->ResourceBarrier(1, &barrier);
    }

    // Protect both command allocator reuse and the resources tagged until Present.
    struct Slot
    {
        ComPtr<ID3D12CommandAllocator> allocator;
        ComPtr<ID3D12GraphicsCommandList> list;
        std::shared_ptr<Inputs> inputs;
        UINT64 done = 0;

        bool Begin(ID3D12Device* device)
        {
            if (allocator)
                return SUCCEEDED(allocator->Reset()) && SUCCEEDED(list->Reset(allocator.Get(), nullptr));
            return SUCCEEDED(device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&allocator))) &&
                SUCCEEDED(device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, allocator.Get(), nullptr, IID_PPV_ARGS(&list)));
        }

    };

    struct Presenter
    {
        Output output{};
        Generator* generator = nullptr;
        IDXGISwapChain3* proxy = nullptr;
        ComPtr<ID3D12Fence> fence;
        Slot slots[3];
        UINT64 serial = 0;
        HANDLE ready = nullptr;

        bool Wait(UINT64 value)
        {
            return fence->GetCompletedValue() >= value ||
                (SUCCEEDED(fence->SetEventOnCompletion(value, ready)) && WaitForSingleObject(ready, INFINITE) == WAIT_OBJECT_0);
        }

        void Close()
        {
            if (!generator) return;
            ShowWindowAsync(output.window, SW_HIDE);
            if (fence && ready && SUCCEEDED(output.queue->Signal(fence.Get(), ++serial))) Wait(serial);
            generator->Close();
            proxy = nullptr;
            generator = nullptr;
            for (auto& slot : slots) slot = {};
            fence.Reset();
            if (ready) CloseHandle(ready);
            ready = nullptr;
            serial = 0;
            output = {};
        }

        bool Render(Pending& packet, IDXGISwapChain3* original, const DXGI_SWAP_CHAIN_DESC& desc, HWND child)
        {
            auto frame = packet.frame;
            auto next = frame.mode == 1 ? &Amd() : &Nvidia();
            if (next != generator || child != output.window || output.width != frame.width || output.height != frame.height ||
                output.format != desc.BufferDesc.Format || output.queue != packet.queue)
            {
                Close();
                output = { unity->GetDevice(), packet.queue, child, frame.width, frame.height, desc.BufferDesc.Format };
                generator = next;
                ready = CreateEventW(nullptr, FALSE, FALSE, nullptr);
                if (!ready || FAILED(output.device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence)))) return false;
                proxy = generator->Open(output);
                if (!proxy) return false;
                frame.reset = 1;
                Log(frame.mode == 1 ? "FFOne AMD frame generation opened" : "FFOne NVIDIA frame generation opened");
            }

            auto& slot = slots[serial % 3];
            if (!Wait(slot.done) || !slot.Begin(output.device)) return false;
            ComPtr<ID3D12Resource> src, dst;
            if (FAILED(original->GetBuffer(original->GetCurrentBackBufferIndex(), IID_PPV_ARGS(&src))) ||
                FAILED(proxy->GetBuffer(proxy->GetCurrentBackBufferIndex(), IID_PPV_ARGS(&dst)))) return false;
            auto list = slot.list.Get();
            Transition(list, src.Get(), D3D12_RESOURCE_STATE_PRESENT, D3D12_RESOURCE_STATE_COPY_SOURCE);
            Transition(list, dst.Get(), D3D12_RESOURCE_STATE_PRESENT, D3D12_RESOURCE_STATE_COPY_DEST);
            list->CopyResource(dst.Get(), src.Get());
            Transition(list, dst.Get(), D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_PRESENT);
            Transition(list, src.Get(), D3D12_RESOURCE_STATE_COPY_SOURCE, D3D12_RESOURCE_STATE_PRESENT);
            slot.inputs = packet.inputs;
            if (!generator->Prepare(frame, list) || FAILED(list->Close())) return false;

            ID3D12CommandList* batch[] = { list };
            output.queue->ExecuteCommandLists(1, batch);
            if (!generator->Present(unity->GetSyncInterval(), unity->GetPresentFlags())) return false;
            if (FAILED(output.queue->Signal(fence.Get(), ++serial))) return false;
            slot.done = serial;
            if (!IsWindowVisible(child)) ShowWindowAsync(child, SW_SHOWNOACTIVATE);
            return true;
        }

        bool Present()
        {
            std::unique_ptr<Pending> packet;
            {
                std::lock_guard lock(guard);
                packet.swap(pending);
                if (!packet && !pool.empty())
                {
                    const auto done = unity->GetFrameFence()->GetCompletedValue();
                    std::erase_if(pool, [done](const auto& entry) {
                        return entry.use_count() == 1 && entry->recorded <= done;
                    });
                }
            }
            auto chain = unity->GetSwapChain();
            DXGI_SWAP_CHAIN_DESC desc{};
            ComPtr<IDXGISwapChain3> original;
            if (!packet || !packet->queue || !chain || FAILED(chain->GetDesc(&desc)) ||
                !desc.Windowed || desc.SampleDesc.Count != 1 || desc.BufferDesc.Format != DXGI_FORMAT_R8G8B8A8_UNORM ||
                desc.BufferDesc.Width != packet->frame.width || desc.BufferDesc.Height != packet->frame.height ||
                FAILED(chain->QueryInterface(IID_PPV_ARGS(&original))))
            {
                Close();
                return false;
            }
            parent = desc.OutputWindow;
            HWND child = surface.load();
            if (!child || GetParent(child) != desc.OutputWindow || failed.load() & (1u << packet->frame.mode))
            {
                Close();
                return false;
            }
            if (Render(*packet, original.Get(), desc, child)) return true;
            failed.fetch_or(1u << packet->frame.mode);
            Log("FFOne frame generation failed. Resuming Unity presentation.");
            Close();
            return false;
        }
    };

    static Presenter presenter;
    static IUnityInterfaces* interfaces;

    static void UNITY_INTERFACE_API OnDevice(UnityGfxDeviceEventType event)
    {
        if (event == kUnityGfxDeviceEventInitialize && graphics->GetRenderer() == kUnityGfxRendererD3D12)
        {
            unity = interfaces->Get<IUnityGraphicsD3D12v8>();
            if (!unity) return;
            device = unity->GetDevice();
            NvidiaPreload();
            captureEvent = graphics->ReserveEventIDRange(2);
            UnityD3D12PluginEventConfig config{ kUnityD3D12GraphicsQueueAccess_DontCare, 0, false };
            unity->ConfigureEvent(captureEvent, &config);
            config = { kUnityD3D12GraphicsQueueAccess_Allow, kUnityD3D12EventConfigFlag_FlushCommandBuffers, false };
            unity->ConfigureEvent(captureEvent + 1, &config);
            failed = 0;
        }
        if (event == kUnityGfxDeviceEventShutdown)
        {
            presenter.Close();
            pending.reset();
            pool.clear();
            Amd().Shutdown();
            Nvidia().Shutdown();
            if (HWND child = surface.exchange(nullptr)) PostMessageW(child, WM_CLOSE, 0, 0);
            parent = nullptr;
            device = nullptr;
            unity = nullptr;
        }
    }
}

using namespace ff;
#define FF_EXPORT extern "C" UNITY_INTERFACE_EXPORT

FF_EXPORT void UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces* api)
{
    interfaces = api;
    graphics = api->Get<IUnityGraphics>();
    logger = api->Get<IUnityLog>();
    graphics->RegisterDeviceEventCallback(OnDevice);
    if (graphics->GetRenderer() == kUnityGfxRendererNull || graphics->GetRenderer() == kUnityGfxRendererD3D12)
        NvidiaPreload();
    OnDevice(kUnityGfxDeviceEventInitialize);
}

FF_EXPORT void UNITY_INTERFACE_API UnityPluginUnload()
{
    graphics->UnregisterDeviceEventCallback(OnDevice);
    OnDevice(kUnityGfxDeviceEventShutdown);
}

FF_EXPORT bool UNITY_INTERFACE_API UnityRenderingExtQuery(UnityRenderingExtQueryType query)
{
    // Sample the final composited buffer just before Unity presents it. Unity
    // advances its buffer index even on an overridden Present. The underlying
    // DXGI chain must advance too, or the next frame writes to the wrong buffer.
    if (query == kUnityRenderingExtQueryOverridePresentFrame && unity) presenter.Present();
    return false;
}

FF_EXPORT void UNITY_INTERFACE_API UnityRenderingExtEvent(UnityRenderingExtEventType, void*) {}

FF_EXPORT int GeneratorAvailable(int mode)
{
    if (!device || (mode != 1 && mode != 2) || failed.load() & (1u << mode)) return 0;
    return (mode == 1 ? Amd() : Nvidia()).Available(device);
}

FF_EXPORT UnityRenderingEventAndData GetFrameCallback(int* eventId)
{
    *eventId = captureEvent;
    return unity ? Capture : nullptr;
}

FF_EXPORT void BeforeInput(uint64_t id)
{
    if (!(failed.load() & (1u << 2))) NvidiaBeforeInput(id);
}
FF_EXPORT void BeforeRender(uint64_t id, int mode)
{
    UpdateSurface();
    if (mode == 2 && !(failed.load() & (1u << 2))) NvidiaBeforeRender(id);
}

FF_EXPORT void* QueueFrame(const Frame* data)
{
    if (!unity || !data || !data->depth || !data->motion || !data->hudless ||
        (failed.load() & (1u << data->mode))) return nullptr;
    return new(std::nothrow) Pending(*data);
}
