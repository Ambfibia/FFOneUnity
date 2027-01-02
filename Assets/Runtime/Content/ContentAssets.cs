using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace FFOne.Content
{
    /// <summary>Stable content addresses shared by the imported catalogs and authored content.</summary>
    public static class ContentAssets
    {
        static AsyncOperationHandle<IResourceLocator> initialization;
        static AsyncOperationHandle<EmbeddedAnimationCatalog> animationIndex;
        static EmbeddedAnimationLocator animations;
        static Task catalogLoading;
        static CancellationTokenSource catalogLifetime = new();
        static bool initialized;
        static int catalogVersion;
        // Only client-wide assets (fonts, common UI, catalogs) belong to this scope.
        // Shorter-lived consumers own a Scope or an individual acquired Request.
        internal static Scope Shared { get; private set; } = new();
        // The HUD, tutorial and overworld share one world session, including travel between cells.
        internal static Scope Gameplay { get; private set; } = new();
        public static async Task InitializeAsync(CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested();
            if (initialized) return;
            if (catalogLoading == null || catalogLoading.IsFaulted || catalogLoading.IsCanceled)
                catalogLoading = LoadCatalogAsync(catalogVersion, catalogLifetime.Token);
            await AwaitSharedAsync(catalogLoading, cancellation);
        }
        internal static async Task AwaitSharedAsync(Task pending, CancellationToken cancellation)
        {
            if (!pending.IsCompleted && cancellation.CanBeCanceled)
            {
                var canceled = new TaskCompletionSource<bool>();
                using var registration = cancellation.Register(() => canceled.TrySetCanceled(cancellation));
                var completed = await Task.WhenAny(pending, canceled.Task);
                await completed;
            }
            else await pending;
            cancellation.ThrowIfCancellationRequested();
        }
        static AsyncOperationHandle<IResourceLocator> BeginInitialization()
        {
            if (initialization.IsValid() && initialization.IsDone && initialization.Status == AsyncOperationStatus.Failed)
            {
                Addressables.Release(initialization);
                initialization = default;
            }
            if (!initialization.IsValid()) initialization = Addressables.InitializeAsync(false);
            return initialization;
        }
        static async Task LoadCatalogAsync(int version, CancellationToken lifetime)
        {
            var operation = BeginInitialization();
            using var request = new Request(operation, false);
            await request.WaitAsync(lifetime);
            if (version != catalogVersion) throw new OperationCanceledException("Content catalog lifetime ended.");
            if (operation.Status != AsyncOperationStatus.Succeeded)
                throw new InvalidOperationException("Unable to initialize Addressables.", operation.OperationException);
            var index = BeginAnimationIndex();
            using var indexRequest = new Request(index, false);
            await indexRequest.WaitAsync(lifetime);
            if (version != catalogVersion) throw new OperationCanceledException("Content catalog lifetime ended.");
            FinishInitialization(index);
        }
        static AsyncOperationHandle<EmbeddedAnimationCatalog> BeginAnimationIndex()
        {
            if (!animationIndex.IsValid())
                animationIndex = Addressables.LoadAssetAsync<EmbeddedAnimationCatalog>(EmbeddedAnimationCatalog.Catalog);
            return animationIndex;
        }
        static void FinishInitialization(AsyncOperationHandle<EmbeddedAnimationCatalog> index)
        {
            if (initialized) return;
            if (index.Status != AsyncOperationStatus.Succeeded)
            {
                var error = index.OperationException;
                Addressables.Release(index);
                animationIndex = default;
                throw new InvalidOperationException("Unable to load embedded animation addresses.", error);
            }
            animations = new EmbeddedAnimationLocator(index.Result);
            Addressables.AddResourceLocator(animations);
            initialized = true;
        }
        static void EnsureInitialized()
        {
            if (initialized) return;
            var operation = BeginInitialization();
            if (!operation.IsDone) { TraceWait("Addressables initialization"); operation.WaitForCompletion(); }
            if (operation.Status != AsyncOperationStatus.Succeeded)
                throw new InvalidOperationException("Unable to initialize Addressables.", operation.OperationException);
            var index = BeginAnimationIndex();
            if (!index.IsDone) { TraceWait(EmbeddedAnimationCatalog.Catalog); index.WaitForCompletion(); }
            FinishInitialization(index);
        }
        internal static bool Known(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            EnsureInitialized();
            return Addressables.ResourceLocators.Any(locator => locator.Locate(key, null, out _));
        }
        static string[] Addresses<T>(string prefix) where T : UnityEngine.Object
        {
            EnsureInitialized();
            var addresses = new HashSet<string>(StringComparer.Ordinal);
            foreach (var locator in Addressables.ResourceLocators)
                foreach (var key in locator.Keys.OfType<string>())
                    if (key.StartsWith(prefix, StringComparison.Ordinal) && locator.Locate(key, typeof(T), out var locations))
                        foreach (var location in locations)
                            if (location.PrimaryKey.StartsWith(prefix, StringComparison.Ordinal)) addresses.Add(location.PrimaryKey);
            return addresses.OrderBy(key => key, StringComparer.Ordinal).ToArray();
        }
        // UI Toolkit resolves catalog icons and map art through the same helpers as the lobby.
        // Use the same owner for their asynchronous warmup and subsequent synchronous lookups.
        static Scope Owner(string key) => key != null && (
            key.StartsWith("icons/", StringComparison.Ordinal) ||
            key.StartsWith("ui/en/world-map/", StringComparison.Ordinal) ||
            key.StartsWith("ui/en/gameplay/minimap/", StringComparison.Ordinal))
            ? Gameplay : Shared;

        public static T Load<T>(string key) where T : UnityEngine.Object => Owner(key).Load<T>(key);
#if UNITY_EDITOR
        // AssetDatabase permits inspection and import without a content build.
        static T LoadEditor<T>(string key) where T : UnityEngine.Object
        {
            string path = ContentPaths.ResourcePath(key);
            if (path == null) return null;
            if (ContentPaths.TryGetEmbeddedClip(key, out long localId))
                return UnityEditor.AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>()
                    .SingleOrDefault(clip => UnityEditor.AssetDatabase.TryGetGUIDAndLocalFileIdentifier(
                        clip, out string _, out long id) && id == localId) as T;
            if (typeof(T) == typeof(Sprite)) return UnityEditor.AssetDatabase.LoadAllAssetsAtPath(path).OfType<T>().FirstOrDefault();
            return UnityEditor.AssetDatabase.LoadAssetAtPath<T>(path);
        }
#endif

        /// <summary>Holds one Addressables reference per address and type until its owner is finished.</summary>
        public sealed class Scope : IDisposable
        {
            readonly Dictionary<(string, Type), Request> requests = new();
            bool disposed;

            Request GetOrStart<T>(string key) where T : UnityEngine.Object
            {
                if (disposed) throw new ObjectDisposedException(nameof(Scope));
                if (string.IsNullOrEmpty(key)) return null;
                var id = (key, typeof(T));
                if (requests.TryGetValue(id, out var existing))
                {
                    if (existing.Waiters != 0 || !existing.isDone || existing.asset) return existing;
                    requests.Remove(id);
                    existing.Dispose();
                }
                if (!Known(key)) return null;
                Trace(key);
                // Addressables shares the provider operation across independent owners.
                var request = new Request(Addressables.LoadAssetAsync<T>(key), true);
                requests.Add(id, request);
                return request;
            }

            public T Load<T>(string key) where T : UnityEngine.Object
            {
#if UNITY_EDITOR
                if (!Application.isPlaying)
                {
                    if (disposed) throw new ObjectDisposedException(nameof(Scope));
                    return string.IsNullOrEmpty(key) ? null : LoadEditor<T>(key);
                }
#endif
                var request = GetOrStart<T>(key);
                if (request == null) return null;
                if (!request.isDone) { TraceWait(key); request.Complete(); }
                return Result<T>(key, request);
            }

            internal Request LoadAsync<T>(string key) where T : UnityEngine.Object
            {
                var request = GetOrStart<T>(key);
                if (request == null) return new Request((UnityEngine.Object)null);
                request.Published = true;
                return request.Borrow();
            }

            public async Task<T> GetAsync<T>(string key, CancellationToken cancellation = default) where T : UnityEngine.Object
            {
                cancellation.ThrowIfCancellationRequested();
                if (disposed) throw new ObjectDisposedException(nameof(Scope));
                if (string.IsNullOrEmpty(key)) return null;
#if UNITY_EDITOR
                if (!Application.isPlaying) return LoadEditor<T>(key);
#endif
                await InitializeAsync(cancellation);
                if (disposed) throw new OperationCanceledException("Content owner was released.");
                var request = GetOrStart<T>(key);
                if (request == null) return null;
                request.Waiters++;
                try
                {
                    await request.WaitAsync(cancellation);
                    cancellation.ThrowIfCancellationRequested();
                    return Result<T>(key, request);
                }
                catch (ObjectDisposedException) when (disposed) { throw new OperationCanceledException("Content owner was released."); }
                finally
                {
                    // A cancelled warmup owns nothing once its last waiter leaves. A sync
                    // lookup or another successful waiter may already be using the asset.
                    request.Waiters--;
                    if (!disposed && !request.Published && request.Waiters == 0) Discard<T>(key, request);
                }
            }

            T Result<T>(string key, Request request) where T : UnityEngine.Object
            {
                if (disposed) throw new OperationCanceledException("Content owner was released.");
                if (request.asset is T asset && asset)
                {
                    request.Published = true;
                    return asset;
                }
                request.Published = false;
                if (request.Waiters == 0) Discard<T>(key, request);
                throw new InvalidOperationException("Unable to load content address: " + key);
            }

            void Discard<T>(string key, Request request)
            {
                var id = (key, typeof(T));
                if (requests.TryGetValue(id, out var current) && current == request)
                {
                    requests.Remove(id);
                    request.Dispose();
                }
            }

            internal T Cached<T>(string key) where T : UnityEngine.Object =>
                requests.TryGetValue((key, typeof(T)), out var request) ? request.asset as T : null;

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                foreach (var request in requests.Values) request.Dispose();
                requests.Clear();
            }
        }
        public static T[] LoadAll<T>(string prefix) where T : UnityEngine.Object
        {
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                string folder = "Assets/Resources/" + prefix.TrimEnd('/') + "/";
                bool includeClips = typeof(T).IsAssignableFrom(typeof(AnimationClip));
                return ContentPaths.Entries
                    .Where(e => e.old.StartsWith(folder, StringComparison.Ordinal) &&
                        (e.glbLocalId == 0 || (includeClips && !string.IsNullOrEmpty(e.glbClip))))
                    .Select(e => e.glbLocalId == 0
                        ? UnityEditor.AssetDatabase.LoadAssetAtPath<T>(ContentPaths.CurrentPath(e))
                        : Load<T>(ContentPaths.Resource(e.old)))
                    .Where(asset => asset).ToArray();
            }
#endif
            if(typeof(T)!=typeof(Font)) throw new NotSupportedException("Enumerate typed catalog entries instead of loading an untyped address folder.");
            return Addresses<T>(prefix.TrimEnd('/')+"/").Select(Load<T>).Where(a=>a).ToArray();
        }
        public static Request LoadAsync<T>(string key) where T : UnityEngine.Object
        {
#if UNITY_EDITOR
            if (!Application.isPlaying) return new Request(Load<T>(key));
#endif
            return Owner(key).LoadAsync<T>(key);
        }
        public static Task<T> GetAsync<T>(string key, CancellationToken cancellation = default) where T : UnityEngine.Object =>
            Owner(key).GetAsync<T>(key, cancellation);
        public static Request AcquireAsync<T>(string key) where T : UnityEngine.Object
        {
#if UNITY_EDITOR
            if (!Application.isPlaying) return new Request(Load<T>(key));
#endif
            if (!Known(key)) return new Request((UnityEngine.Object)null);
            return new Request(Addressables.LoadAssetAsync<T>(key), true);
        }
        public static TResult Read<T,TResult>(string key,Func<T,TResult> read) where T : UnityEngine.Object
        {
#if UNITY_EDITOR
            if(!Application.isPlaying)return read(Load<T>(key));
#endif
            if(!Known(key))return read(null);
            if (Owner(key).Cached<T>(key) is T cached) return read(cached);
            Trace(key);
            var handle=Addressables.LoadAssetAsync<T>(key);
            try
            {
                // WaitForCompletion also pumps ResourceManager.Update for a completed handle.
                if (!handle.IsDone) { TraceWait(key); handle.WaitForCompletion(); }
                if (handle.Status != AsyncOperationStatus.Succeeded)
                    throw new InvalidOperationException("Unable to read content address: " + key);
                return read(handle.Result);
            }
            finally { if(handle.IsValid())Addressables.Release(handle); }
        }
        public static async Task PreloadTexturesAsync(string prefix, CancellationToken cancellation = default)
        {
            await InitializeAsync(cancellation);
            var batch = new List<Task>();
            foreach (string key in Addresses<Texture2D>(prefix))
            {
                batch.Add(GetAsync<Texture2D>(key, cancellation));
                // UI skins resolve Sprite first to retain their authored nine-slice border.
                // Creator artwork is imported as single sprites, also used by Image controls.
                if (prefix == "ui/en/character/creation/" && Addressables.ResourceLocators.Any(locator => locator.Locate(key, typeof(Sprite), out _)))
                    batch.Add(GetAsync<Sprite>(key, cancellation));
                if (batch.Count >= 16) { await Task.WhenAll(batch); batch.Clear(); cancellation.ThrowIfCancellationRequested(); }
            }
            await Task.WhenAll(batch);
        }
        internal static void ReleaseGameplay()
        {
            var previous = Gameplay;
            Gameplay = new Scope();
            previous.Dispose();
        }

        /// <summary>Call only after all consumers of cached assets have been destroyed.</summary>
        public static void ReleaseCached()
        {
            ReleaseGameplay();
            var previous = Shared;
            Shared = new Scope();
            previous.Dispose();
        }
        [System.Diagnostics.Conditional("DEBUG")]
        [System.Diagnostics.Conditional("UNITY_EDITOR")]
        static void Trace(string key)
        {
            if (Debug.isDebugBuild && Environment.GetCommandLineArgs().Contains("--content-layout-smoke"))
                Debug.Log("CONTENT LOAD: " + key);
        }
        [System.Diagnostics.Conditional("DEBUG")]
        [System.Diagnostics.Conditional("UNITY_EDITOR")]
        static void TraceWait(string key)
        {
            if (Debug.isDebugBuild && Environment.GetCommandLineArgs().Contains("--content-loading-profile"))
                Debug.Log("CONTENT SYNC WAIT: " + key);
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Reset()
        {
            ReleaseCached();
            catalogLifetime.Cancel(); catalogLifetime.Dispose(); catalogLifetime = new();
            if (animations != null) Addressables.RemoveResourceLocator(animations);
            animations = null;
            if (animationIndex.IsValid()) Addressables.Release(animationIndex);
            animationIndex = default;
            if (initialization.IsValid()) Addressables.Release(initialization);
            initialization = default; catalogLoading = null; initialized = false; catalogVersion++;
        }
        public sealed class Request : CustomYieldInstruction, IDisposable
        {
            AsyncOperationHandle handle;
            UnityEngine.Object immediate;
            bool owns, disposed;
            internal int Waiters;
            internal bool Published;
            Request owner;
            TaskCompletionSource<bool> disposedSignal;
            internal Request(AsyncOperationHandle value,bool ownership) { handle=value; owns=ownership; }
            internal Request(UnityEngine.Object value) { immediate=value; }
            bool Ended => disposed || owner?.disposed == true;
            public bool isDone => Ended || !handle.IsValid() || handle.IsDone;
            public UnityEngine.Object asset => Ended ? null : handle.IsValid() ? handle.IsDone && handle.Status==AsyncOperationStatus.Succeeded ? handle.Result as UnityEngine.Object : null : immediate;
            public override bool keepWaiting => !isDone;
            internal Request Borrow() => new(handle, false) { owner = this };
            internal void Complete() => handle.WaitForCompletion();
            /// <summary>One completion subscription per waiter; cancellation never releases another consumer's cached load.</summary>
            public async Task WaitAsync(CancellationToken cancellation = default)
            {
                cancellation.ThrowIfCancellationRequested();
                if (Ended) throw new ObjectDisposedException(nameof(Request));
                if (isDone) return;
                // Resume consumers outside the provider callback. A synchronous
                // compatibility load in their continuation must not reenter ResourceManager.Update.
                var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var pendingHandle = handle;
                Action<AsyncOperationHandle> completedHandle = _ => ready.TrySetResult(true);
                pendingHandle.Completed += completedHandle;
                disposedSignal ??= new TaskCompletionSource<bool>();
                // A disposed owning request must also wake a waiter if its operation
                // has been released before dispatching its completion callback.
                var ended = disposedSignal.Task;
                using var registration = cancellation.Register(() => ready.TrySetCanceled(cancellation));
                try
                {
                    if (owner == null) await Task.WhenAny(ready.Task, ended);
                    else
                    {
                        owner.disposedSignal ??= new TaskCompletionSource<bool>();
                        await Task.WhenAny(ready.Task, ended, owner.disposedSignal.Task);
                    }
                    if (Ended) throw new ObjectDisposedException(nameof(Request));
                    await ready.Task;
                }
                finally
                {
                    if (pendingHandle.IsValid()) pendingHandle.Completed -= completedHandle;
                }
            }
            public void Dispose()
            {
                if(disposed)return;
                disposed=true; immediate=null;
                disposedSignal?.TrySetResult(true);
                if(owns && handle.IsValid()) Addressables.Release(handle);
            }
        }
    }
}
