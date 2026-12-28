# Native VFX publication

Edit `NativeEffectDefinition`, `NativeWorldParticleDefinition` and
`NativeWorldEffectLibrary` assets in `Assets/VFX`. Each effect has an owner
folder with its definition, model, prefabs, materials and textures as applicable.
Cell libraries live in `Assets/VFX/World/Cells`. Preserve each definition's
identity and number when renaming a file. The Addressables catalog registers
existing Unity assets without regenerating the data.

Definitions reference textures, materials and prefabs and contain typed particle
settings, keys and curves. Source closures remain in the authoring tables and
are excluded from the player catalog.

Effect instances share published textures and immutable material templates.
`TutorialEffectPlayback` clones only mesh materials with animated properties;
these mutable instances are disposed with the playback. Wound trails keep their
own history buffer and renderer property block, while sharing a material with
the shader variant enabled during publication. Disposing a playback never
releases a shared published asset. World particle accounting and the global
2,048-particle budget retain the existing admission and expiry rules.

`NativeEffectLoading.PrepareWorldAsync` prepares combat, buff, NPC and vehicle
definitions before entering the world. Tutorial preparation loads its published
definitions asynchronously. Runtime spawn does not parse closure JSON or shader
source and does not create textures or immutable materials.

Preserve texture formats, mip chains, sampler settings, tint, blend, culling,
depth state, UV transforms, source curves, controller keys and particle identities.
Authored scene colliders are independent of effect definitions.

Validation evidence is recorded in `Logs/NativeVfxPublication`.

Verified on 2026-11-05:

- 67 editor checks passed, including published references, accepted texture pixels,
  buff content, particle budgets, world bindings and native wound trails.
- The standalone Vulkan player passed 270 wound-trail raster comparisons.
- Creation, all ten tutorial scenes, ordinary world entry and six asynchronous
  HNPC appearances passed in 185.124 seconds. A separate cold occupied roster
  passed in 10.142 seconds. Neither run recorded a synchronous VFX-definition/closure load or a blocking
  HNPC/occupied-portrait load. The full flow still has 17 waits in other content
  paths; the cold roster has none.
- World evidence recorded 136 ParticleSystems, 508 live particles, 137 native
  AnimationClips and zero resident legacy closure documents.
- All 170 authored scene hashes are unchanged. Migration validation preserved
  all 176,229 original asset GUIDs. All 1,207 published VFX assets are reachable;
  there are no unused generated resources in the publication.

See `Logs/NativeVfxPublication/FinalClient/validation.json`,
`FinalClient/native-environment.json`, `ClientProbe/result.json`, `tests-2.xml`,
`published-assets.json`, `scenes-validation.json` and `build-2.log` for evidence.
