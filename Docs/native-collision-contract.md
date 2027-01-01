# Native Unity collision contract

Every world cell has a single Terrain at the scene root. Its TerrainCollider
uses the same TerrainData for the walkable surface. Edit elevation, layers
and details in the Unity Terrain inspector. Keep the terrain transform at
its authored world position. The initial height samples came from the saved
collision surfaces, including boundary and traversal corrections.

The 512 m surface uses a 513 × 513 heightmap. Where the source mesh stacked
two vertices at a cliff, the heightmap connects the two levels over one
sample interval. At steps up to 0.4 m high inside the tile, the sample
follows the edge with the smaller horizontal displacement. Check the bridge
guards and the Genius Grove speaker after editing these areas.

## Sidewalks

A heightmap has one elevation at each XZ position. A vertical kerb needs
two. Streets keep their original Terrain layers and TerrainCollider.
The raised paving and exposed kerb faces are static meshes in the tile
scene. Select a `Sidewalk` root to inspect a section. Its MeshFilter
and MeshCollider share one embedded mesh with triangle pre-baking.
The materials in `Assets/Environment/Infrastructure/Roads/Sidewalks`
reuse the diffuse textures of the surrounding Terrain layers.

For a paved Terrain layer, assign the same linear height map as the
sidewalk material. Set the blue mask remap minimum to 0.5 and the maximum
to 0.5 plus the material's relief depth in metres. Other height-mapped
layers start at zero. Paved paths also exist beyond the raised meshes,
for example between a shop door and the street. Paint complete cells up
to the lawn, including the ground under a raised sidewalk. At a distance
the coarser terrain can intersect the paving mesh. The game samples hard
surfaces at the cell centre across the whole road, including its ends.
It excludes natural ground with randomized UVs. Grass and dirt keep
continuous filtering without picking up asphalt or paving. Hand-painted
overlays such as infection keep their own weight in the layer mix.
For render checks, use the world terrain material and `GroundControl.Bind`
as in `WorldStreamer.PrepareTerrain`. Release the returned texture when
the preview closes. The saved scene uses Unity's terrain painting material.

Keep the road-facing step below the player capsule's 0.3 m step offset.
When changing a road grade or moving an intersection, adjust the paving
as well. Terrain brushes edit the ground underneath the static geometry.
Keep Terrain grass details clear of the paved footprint. At driveways,
continue both sidewalk edges to the street and keep the opening clear
at the width of the connecting road. Check both ends of each section
and both sides of a tile boundary.

Check complete cross-sections along a street, including cells with no
mesh. The strongest paint layer can be wrong for several consecutive
cells. Compare the kerb, the other row of paving and the width of the
street on both sides of a gap. At a junction, follow the branch through
the kerb. Check for parking stops and building entrances before opening
a gap. Parking bays can end at a continuous footpath. At a bridge, run
the asphalt under the deck to the point where the terrain is fully covered.
Keep the deck and riverbank colliders intact.

## Placing trees

Drag a tree from `Assets/Environment/Vegetation/Trees/Complete/Prefabs`
into the scene. The root MeshFilter and MeshCollider share the trunk mesh
from `Complete/Models/<name>.glb`. Enable triangle collision pre-baking on
this mesh. Solid branches belong to the trunk. The optional `Foliage` child
renders the second mesh from the same GLB and has no collider. Both meshes
use the original pivot. Keep a single mesh for solid objects such as logs.
Move, rotate or scale the root to edit the entire tree. A moving platform
references that root once.

Cell preparation enables wind on the `Foliage` renderer separately from the
trunk, including when both parts share a material. For shrubs and standalone
leaf meshes, set **Foliage wind response** on the leaf material. Leave it at
zero for rigid parts. Alpha cutout is independent of wind.

## Gameplay triggers

Edit a jump pad, launcher, zipline or race ring with **Edit Collider** on
its trigger object. Keep **Is Trigger** enabled and assign that collider
to **Volume** on the same GameObject. The collider owns the local centre
and dimensions. Unity applies the transform scale. The published volumes
are spheres. Box and capsule triggers are also supported.

The local player's CharacterController receives trigger events in the
physics loop. A teleport clears contacts immediately. Allow the next
physics steps to establish contacts at the destination. Race rings
enable their triggers with their renderers. E.G.G. variants inherit the
pickup volume from the root of `shineni_Item.prefab`.

Keep the solid contact surface of a jump pad under one of its **Models**
transforms. Entering the volume gives the player three seconds to touch
that surface once. The launcher camera uses the barrel pivot. Zipline
**From** and **To** are local to the route object. Keep these anchors
independent of the trigger offset. When relocating an attraction, move
its linked models, surface and trigger together.

## Mesh collision history

The 170 authored world scenes own their physics. At migration, 59,636 standard
MeshCollider components used 6,444 scene-embedded Unity meshes. No runtime mesh
conversion is needed. Complex rocks, bridges, openings and invisible boundaries
retain the accepted triangle surfaces; they must not be replaced by enclosing
boxes or convex hulls, which would change the traversable routes.

Unity 6.6 stores the triangle collision pre-bake setting on the mesh. Keep it
enabled for scene meshes used by MeshColliders. For a GLB
used by a prefab collider, set the importer's `userData` to
`FFOne.PreBakeTriangleCollision=<mesh name>`. Use the mesh referenced by
`sharedMesh` even when another mesh in the file is named `collision`.
For oversized faces use `FFOne.RefineTriangleCollision=<mesh name>` and assign
the generated `<mesh name> (collision)` sub-asset to the collider. The visual
mesh retains its own indices and vertex attributes. `NativeGltfCollisionImport`
reapplies these settings when glTFast recreates the meshes. The player build
bakes the data without changing the triangle surface.

Large faces that exceed PhysX's 500-unit edge guidance are bisected in the editor
to a maximum edge of 256 units. Midpoints stay on the original edges and surfaces;
winding, boundary and surface area remain unchanged. The scene refinement pass
also saves, reopens and verifies every affected mesh. This avoids oversized-face
cooking warnings without replacing the authored surface with an approximation.

The former representation used 59,465 placed collision meshes and 170 terrain
surfaces. Most placed meshes still used render-oriented triangle winding. Only
the tutorial's 441 placements had been published to separate `Collision/Cooked`
assets. The native scene migration restored winding on 59,017 placements. Water
retains its upward front face; terrain retains its existing Unity winding.

Use BoxCollider components on prefabs for proven rectangular solids.
In `map_03_05`, 23 instances inherit prefab boxes in place of three equivalent
embedded meshes. See `Tools/ContentMigration/box-colliders.csv` for retired
sources. The collider rebuild reads the current scene and preserves the
existing winding, including authored water. It leaves TerrainData untouched.

Cell publication counts renderers and colliders in the saved hierarchy,
including inactive objects and prefab instances. Terrain is validated separately.
Gameplay components reference their targets directly. Removing a required target
must fail validation. A tree with foliage contributes two renderers and one collider.
The 170 former Content manifests, their Unity metadata and a GUID/address index
are archived in `Tools/ContentMigration/History/world-cell-manifests.zip`.
The editor, player and build operate without this archive.

WorldStreamer requires an authored scene address and does not reconstruct missing
cells from legacy collision meshes. The moving downtown bus has a standard
MeshCollider on the original collision node of its visual prefab. Its sharedMesh
references the 134-vertex, 531-index mesh in `Assets/Environment/Vehicles/Buses/DowntownBus/Models/DowntownBus_Collider.glb`.
The collision GLB uses an identity transform. Keep the node transform in the
prefab. NetworkWorldSlider loads only the visual prefab and uses that collider.

`FFOne.Editor.NativeSceneCollisionRebuild.BeginAll()` rebuilds colliders from the authored scene geometry.
It preserves pre-baked Unity meshes and GLB sub-assets inherited from prefabs and verifies
that these references still point to the same assets after reopening.
Run outside Play Mode, with cell scenes closed. It saves each scene, closes it,
reopens it, and verifies geometry hashes, transforms and component flags.
`Logs/NativeSceneCollision/Before` contains the pre-migration scene copies;
per-cell JSON reports record previous mesh paths, source node identities,
winding decisions and SHA-256 geometry hashes. `result.txt` records the aggregate
result. These local reports are evidence, not runtime dependencies.

The original OwnUser gameplay capsule is independent of avatar appearance:
height 1.6, radius 0.3, centre Y 0.8, skin 0.03, step offset 0.3, slope limit 50.
Use `NativePlayerMotor` in both tutorial and overworld. Retain PhysX Below contact
on narrow edges, supplement it with a downward support probe, reject zero-distance
overlap normals, and reset contact when teleporting. Probe the full lower
hemisphere so a walkable lip can support the player even when a centre ray misses.

Ordinary jumps follow Retro 010920. In player/01092002.unity3d, Assembly - CSharp.dll,
cnAvatarThirdPersonMove.ForceUpdate (0x0600111a, IL_0319–0345, 05da–0612) passes
the converted jump attribute directly to Jump and subtracts gravity each airborne
frame. The constructor (0x06001103) sets gravity to 10 m/s². TableData.resourceFile,
xdtdatas path ID 7, AvatarData[1] gives 568 cm/s. A tap and a hold both peak near
1.66 m at 60 Hz. Falling speed is limited to 10 m/s. Strong jump pads keep their
own release behavior after the automatic impulse.

`ForceUpdate` delays the jump state after walking off a ledge
until downward speed exceeds 5 m/s. The player can still use the ground jump
during that descent. A launch consumes support until the next landing.
FFOneUnity also keeps a single new press for 120 ms across a landing or the
end of cooldown. Blocked input cancels this request, and holding never repeats it.

Behavior evidence was inspected through FusionForge against immutable
`builds/retrobution-20260821/main.unity3d` (SHA-256
`01b544976b2d54355507cf30fe6dfada2b476b92b209a3d47c1499669ed9b4ef`).
Accepted FFOneClient character identities and appearance variants remain the
appearance reference.

Regression coverage includes the saved tutorial ledge route, bridge NPC support,
near-plane camera clearance, short/held jumps at 10/30/60/120 fps, descending
slopes, teleport contact reset, and Russian tutorial instructions. The actual
client validator also measures tap/held jump height through InputSystem and the
production tutorial motor.

Repeat the standalone validation with the isolated local server running:
`python Tools/run_resource_loading_validation.py --output Logs/NativeSceneCollision/ClientVerified --tutorial-cinematics --overworld --native-screen`.
It exercises creation, the first rendered scene frames, all ten tutorial
cinematics, HUD, InputSystem movement and jump/landing, ordinary world entry,
then an occupied roster in a fresh process. `ClientVerified/validation.json`
records the executable assembly/catalog hashes and per-phase results; captures
come from the full player framebuffer, including IMGUI subtitles and hints.
