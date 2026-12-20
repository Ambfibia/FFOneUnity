# Native Unity collision contract

Recorded on 2026-11-04 for the collision, jump and tutorial repair.

The 170 authored world scenes own their physics. At migration, 59,636 standard
MeshCollider components used 6,444 scene-embedded Unity meshes. No runtime mesh
conversion is needed. Complex rocks, bridges, openings and invisible boundaries
retain the accepted triangle surfaces; they must not be replaced by enclosing
boxes or convex hulls, which would change the traversable routes.

Unity 6.6 stores the triangle collision pre-bake setting on the mesh. Keep it
enabled for scene meshes and terrain assets used by MeshColliders. For a GLB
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
existing winding, including authored water and terrain surfaces.

Cell publication reads saved scenes, their prefab instances and the serialized
`EnvironmentCellBehaviour.Bindings`. Keep binding IDs and targets together.
A missing gameplay target must fail validation even if its binding was removed.
The 170 former Content manifests, their Unity metadata and a GUID/address index
are archived in `Tools/ContentMigration/History/world-cell-manifests.zip`.
The editor, player and build operate without this archive.

WorldStreamer requires an authored scene address and does not reconstruct missing
cells from legacy collision meshes. The moving downtown bus has a standard
MeshCollider on the original collision node of its visual prefab. Its sharedMesh
references the 134-vertex, 531-index mesh in DT_ETC_Downtownbus_A_00.collision.glb.
The collision GLB uses an identity transform. Keep the node transform in the
prefab. NetworkWorldSlider loads only the visual prefab and uses that collider.

`FFOne/World/Rebuild Native Scene Colliders` is the editor migration command.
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
overlap normals, and reset contact when teleporting. Jump control follows
`cnAvatarThirdPersonMove.ExecuteJump/UpdateAirControl`: initial multiplier 1.45,
normal gravity 10 during the first 0.5 seconds while held, then gravity 20; an
early release cuts upward velocity above 3 to one quarter. Vehicle jumps keep
their separate behavior.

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
