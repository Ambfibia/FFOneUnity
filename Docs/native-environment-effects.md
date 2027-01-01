# Native environment particles and motion

Ordinary world and tutorial emitters use Unity ParticleSystem components and
ParticleSystemRenderer. Unity owns particle storage, lifetime, force integration,
size curves, bounds and rendering. One shared unit quad supplies the source
geometry. Emitters no longer rebuild a Mesh every frame.

The source controller still admits seeded bursts, advances ScriptKeys and applies
range tests. World emitters share the original 2048-particle budget across resident
cells. Expired particles stop rendering immediately, while their budget is released
at most 32 entries per frame. The original persistent-particle exception and stable
near-to-far admission order remain. Tutorial/combat emitters retain their original
separate admission behavior.

Manual Simulate uses the source frame step. Time.maximumParticleDeltaTime is
raised only for the synchronous call, then restored in finally. Otherwise Unity
subdivides long frames and changes the accepted semi-implicit force trajectory.
Camera-facing, fixed and upright bases and absolute roll curves retain their source
orientation. The particle shaders read native AgePercent to select source atlas
frames and five-color palettes, including the world palette's 16 rounded samples.
The wound projectile ribbon (generation 12) uses LineRenderer topology and GPU
deformation; see native-wound-trail.md for its source history, twist and fade contract.

Select a GameObject under `Animations` in the cell scene. Its
`WorldSceneAnimation` component points to a shared `WorldAnimationClip` and,
for transform motion, a rig prefab in `Assets/Environment/Animation/Tracks`.
Choose a path from the target dropdown and drag the scene models into
`Models`. Set `Visibility` to the objects that control playback when off camera.
Edit a clip or rig to change all of its instances.

Transform channels, `MovingWorldPlatform.Clip` and `WorldSceneEffect.SpinClip`
use AnimationClips in `Assets/Environment/Animation`. Preserve the tangents and
coordinate reflection when editing those curves.

The runtime samples these clips through Unity. It retains source clocks, visibility
pauses, per-channel infinity periods and world-time platform phases. Platform path
corners and the source spin discontinuity at turnaround are preserved. Material
float curves and camera-dependent billboards keep their independent source controls.
MeshCollider geometry stays in the scene. The platform and slope components
reference the scene objects that carry their colliders.

NativeEnvironmentEffectsTests compare Unity output with source Hermite samples,
all 11 platform modes, native particle geometry and shared admission/expiry behavior.
The real account recovery scenario records native-environment.json at world entry
alongside first-frame, character creation, occupied roster and collision evidence.

## Surface mipmaps

Unity applies `FFOneSurface` to new texture imports under `Assets/Environment`
and `Assets/Characters`. It enables mipmap generation and lets the game's texture
quality setting limit the uploaded resolution. The later `FFOneNoMipmaps` preset
disables generation for UI and toon ramps. The filters live in Project Settings
→ Preset Manager. Replacing an image keeps its existing `.meta` settings.
Embedded GLB images use `FFOneGlb`.

Use the source PNG directly for environment surfaces. Under
`Assets/Environment/**/Textures/*`, Unity also applies `FFOneEnvironment`.
It preserves non-power-of-two dimensions, uses trilinear filtering and
disables lossy texture compression. The importer generates the mip chain
from the sRGB image in linear light. No separate sampler asset is needed.

The PNG retains its GUID and primary Addressables address. Each retired
sampler's `ffone/<previousGuid>` key is a unique label on the same entry.
`ContentLayoutSetup` restores these labels from the content layout when
rebuilding the groups. Keep labels enabled in those groups' catalogs.

`TextureOwnershipTests.WorldSurfacesHaveCompleteMipChainsBeforeStreaming`
checks main textures except point-filtered maps and maps smaller than 32 pixels
on both axes. Equipment textures and terrain lightmaps have separate coverage.

## Cell lighting and scenery visibility

Open the tile scene in Edit Mode and select its `Environment` root. Add one
`WorldCellLighting` component there if the cell needs custom lighting. The camera
blends **Night** and **District Tint** across the same borders as native scene
fog. **Instance Tint** overrides the district filter inside instances. Leave
**Instance Ids** empty to cover all instances in this cell, or list the map IDs
that share the override. White keeps the district filter.

Edit **Rooms** in the Inspector or drag their bounds in the Scene view.
Coordinates are in metres from the south-west corner of the authored tile,
including the tutorial before rotation. **Extend Down** turns the lower face
into a drawing aid for rooms with no floor limit. **Open Faces** excludes exact
boundary points. The first matching room controls exposure, so keep the lab
above its surrounding cave in the list. An exposure of zero creates an outdoor
exception. **Room Fog** and **Room Density** apply to enclosed rooms in this cell.

Assign `HorizonScenery` to a model prefab root to keep it visible up to the
camera horizon. A compound shares that range when one of its parts has the tag.
An explicit `NearScenery` on the compound takes priority. Untagged static models
use the normal bounds-based fade. Renaming a model has no effect on its range.
