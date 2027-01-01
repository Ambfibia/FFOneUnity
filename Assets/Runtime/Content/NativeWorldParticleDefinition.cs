using System;
using UnityEngine;

namespace FFOne.Content
{
    public sealed class NativeWorldParticleDefinition : ScriptableObject
    {
        public string SourceHash;
        public string Id;
        public ParticleSystem Prefab;
        [Min(0)] public float WindDrift;
        public MeshRenderer Billboard;
        public NativeEffectKey[] Keys = Array.Empty<NativeEffectKey>();

        public Material WorldMaterial => Prefab ? Prefab.GetComponent<ParticleSystemRenderer>().sharedMaterial : null;
    }
}
