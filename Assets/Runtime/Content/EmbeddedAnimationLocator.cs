using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.ResourceLocations;

namespace FFOne.Content
{
    // One Addressables entry owns the GLB. Historical clip keys must select a
    // named sub-asset even when the file contains dozens of AnimationClips.
    internal sealed class EmbeddedAnimationLocator : IResourceLocator
    {
        readonly Dictionary<string, (string model, string name)> clips = new(StringComparer.Ordinal);

        public string LocatorId => EmbeddedAnimationCatalog.Catalog;
        public IEnumerable<object> Keys => clips.Keys;
        public IEnumerable<IResourceLocation> AllLocations => clips.Keys.SelectMany(Locations);

        public EmbeddedAnimationLocator(EmbeddedAnimationCatalog catalog)
        {
            foreach (var binding in catalog.Bindings)
                clips.Add(binding.Address, ("ffone/" + binding.ModelGuid, binding.ClipName));
        }

        IEnumerable<IResourceLocation> Locations(string key)
        {
            return Locate(key, typeof(AnimationClip), out var locations) ? locations : Array.Empty<IResourceLocation>();
        }

        public bool Locate(object key, Type type, out IList<IResourceLocation> locations)
        {
            locations = null;
            if (type != null && !type.IsAssignableFrom(typeof(AnimationClip))) return false;
            if (!(key is string address) || !clips.TryGetValue(address, out var clip)) return false;
            foreach (var locator in Addressables.ResourceLocators)
            {
                if (locator == this || !locator.Locate(clip.model, typeof(GameObject), out var models)) continue;
                var model = models.Single();
                var location = new ResourceLocationBase(address, $"{model.InternalId}[{clip.name}]",
                    model.ProviderId, typeof(AnimationClip), model.Data,
                    model.HasDependencies ? model.Dependencies.ToArray() : Array.Empty<IResourceLocation>());
                locations = new IResourceLocation[] { location };
                return true;
            }
            return false;
        }
    }
}
