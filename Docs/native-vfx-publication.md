# Native VFX publication

Open the effect's root prefab in `Assets/VFX`. For example, the projectile
`CombatResults/ES18_megaattack_projectile_01/ES18_megaattack_projectile_01.prefab`
contains two particle systems and the impact pulse. The root
`TutorialEffectPlayback` component binds the children to their timing,
material curves and optional tutorial materials. A scene can instantiate
the whole effect once. The gameplay spawner supplies its camera and scale.

Edit particle modules and the world material on the nested `ParticleSystem`
and `ParticleSystemRenderer`. Changes applied to a shared source prefab
affect all its instances. Keep local overrides for effect-specific changes.
Preserve the root GUID, identity and ID when moving an effect. Addressables
loads the root GameObject by its existing effect, projectile or vehicle key.
The two resource libraries and world cells reference its playback component.

Place a `WorldSceneEffect` on a GameObject in the cell scene. Its Transform
sets the origin. Each particle entry references a shared
`NativeWorldParticleDefinition` and has its own emission keys. Each element
references a playback prefab and stores a local pose. A `WorldBarrierPanel`
references the generator, glow, marker and wave surfaces in the scene.
The source libraries in `Assets/VFX/World/Cells` and the authoring tables
remain available for comparison outside the player catalog.

The Emission module on source emitters uses a burst at time zero with continuous rates set to
zero. One-shot effects have Looping disabled. Repeating bursts use the system
duration, or multiple cycles and a repeat interval for frequencies above
20 Hz. World cells read this burst and disable automatic emission on the
instance to enforce their shared budget. Attached markers use Local simulation
space with Max Particles set to one and renew when the previous particle
expires. Ordinary combat and tutorial effects use Unity playback directly.

Texture Sheet Animation owns frame order and cycle count. Sheets that start
on the bottom row use a Frame over Time curve with one segment per row.
The stepped world palette reads the five evenly spaced stops from Color
over Lifetime. Keep the AgePercent vertex stream after UV for this pass.

Effect instances share published textures and immutable material templates.
`TutorialEffectPlayback` releases mutable material instances with the playback.
Wound trails keep their
own history buffer and renderer property block, while sharing a material with
the shader variant enabled during publication. Disposing a playback never
releases a shared published asset. World particle accounting and the global
2,048-particle budget retain the existing admission and expiry rules.

`NativeEffectLoading.PrepareWorldAsync` prepares combat, buff, NPC and vehicle
prefabs before entering the world. Tutorial preparation loads its published
prefabs asynchronously. Runtime spawn does not parse closure JSON or shader
source and does not create textures or immutable materials.

Preserve texture formats, mip chains, sampler settings, tint, blend, culling,
depth state, UV transforms, source curves, controller keys and particle identities.
Authored scene colliders are independent of effect prefabs.

## Editing visual and sound effects

- Ordinary weapon particles use the source emitters. Set `WeaponTrail` to an
  electric `TrailRenderer` or laser `LineRenderer` from `VFX/Projectiles/Prefabs`.
  The beam runs from the launch position to the moving projectile. Pickups and
  cinematic ribbons retain their own history. Explosion flashes use the Lights
  module on the burst, with one shadowless point light per emitter.
- `TutorialEffectPlayback.Accent` references a nested renderer from
  `VFX/Effects/Presentation`. Nano and status prefabs play one Shader Graph
  pulse per activation. The portal field combines a mesh and looping sparks.
  Edit that prefab once for both world gates and the tutorial. Departure uses
  the aperture mesh with the existing warp particles.
- A hologram's `Billboard` replaces its portrait emitter with an upright mesh.
  Keep the original particle prefab for hardware without shader support. The
  quest markers use a mesh under the animated Marker bone.
- Edit the ambient graphs in `Assets/Rendering/Effects`. Place `WindLeaves`
  and `InfectedSpores` as root objects in the tile scenes where they apply.
  Each object uses a native `VisualEffect` and its own `WorldAmbientEffect`.
  Enable **Require Infection** only on the spore emitter. Painting a
  `PoisonTile_02` layer or saving a scene with a `FusionMatter` liquid
  collider adds a missing emitter to that tile automatically.
  Only the tile containing the player emits. The exposed liquid takes
  precedence over the terrain below it. On land, all layers using the
  `PoisonTile_02` diffuse texture count towards a combined 25% threshold.
  Spores require infection at the player and in all four directions at
  four and eight metres. Narrow strips can still deal damage. Both graphs run
  in the open world at particle quality 2 or higher on devices supporting compute shaders.
- `VFX/Resources/EruptionWarning.prefab` supplies the boss attack decal.
  Keep the URP decal and damage overlay features on each gameplay renderer.
  The main camera reads the hit, critical and infection weights from
  `DamageOverlayVolume` in a full-screen pass.
- Create audio sources through `GameAudio.AddSource`. The mixer in
  `Assets/Audio/Resources/FFOneAudio.mixer` routes UI through SFX and has
  separate Voice, Music and Ambience groups. The master control applies its
  gain once, independently of per-source fades.

## Earlier publication checks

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
