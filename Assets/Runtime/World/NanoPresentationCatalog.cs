using System;
using System.IO;
using UnityEngine;

namespace FFOne.World
{
    internal sealed class NanoPresentationCatalog : ScriptableObject
    {
        [Serializable]
        internal sealed class Cue
        {
            public float time;
            public string function, payload, voiceOwner;
            public string[] voices, sfx;
        }

        [Serializable]
        internal sealed class Clip
        {
            public string name;
            public Cue[] cues;
        }

        [Serializable]
        internal sealed class ModelData
        {
            public string name, voiceOwner;
            public string[] dismiss;
            public Clip[] clips;

            internal Cue[] FindCues(string clipName)
            {
                foreach (var clip in clips)
                {
                    if (clip.name == clipName) return clip.cues;
                }
                return null;
            }
        }

        [SerializeField] ModelData[] models;
        static NanoPresentationCatalog cached;

        internal static ModelData Find(string modelPath)
        {
            if (!cached)
            {
                cached = Resources.Load<NanoPresentationCatalog>("WorldNanoPresentation");
                if (!cached) throw new InvalidDataException("Missing WorldNanoPresentation catalog.");
            }
            string key = Path.GetFileNameWithoutExtension(modelPath);
            foreach (var model in cached.models)
            {
                if (string.Equals(model.name, key, StringComparison.OrdinalIgnoreCase)) return model;
            }
            return null;
        }
    }
}
