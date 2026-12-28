# Kiva model import

The supplied `fusionfall_retrobution-kiva.glb` identifies itself as “Fusionfall Retrobution-Kiva” by Nexelecstar and declares CC BY 4.0 in its embedded metadata. This attribution is taken from the GLB. The exact upstream game build and original game material remain unverified. [Upload](https://sketchfab.com/3d-models/fusionfall-retrobution-kiva-f1cc804bfcbc4ddead16eb7e74006fc7) · [Creator](https://sketchfab.com/FusionfallNano) · [Declared license](https://creativecommons.org/licenses/by/4.0/)

| File | SHA-256 |
|---|---|
| User-supplied GLB | `16dea1019bfd6299cc6bf3e733ea63cdccf1476173c88126538ad48bfa2f0de0` |
| Unity-compatible GLB | `14a1cbb5471e79501b463a80c950b82e0f3220b51e5a62a8fce8c6be837481fd` |
| Base-color PNG extracted from the GLB | `8e58cf1ac2031d2abc9460ba648cc58de9f6cb1c4a6b2523b1f7cea23de9674d` |

The adapted GLB represents four node matrices as equivalent TRS transforms and binds the extracted 256×256 PNG. Mesh, UV and skin data are retained. The PNG follows the GLB UV convention. The previously retained event atlas has the opposite vertical orientation and slightly different RGB values.

Unity and RustyFusion tables associate NPC 3398 with mesh row 530 and logical name `npc_kiva`. The GLB has zero authored animation clips. Searches in the available local donors and archived client did not establish a compatible original animation set. [Previous recovery audit](xdt-model-recovery.md)

## Unity verification

The regular prefab was saved, reimported, and instantiated in a separate Editor preview scene. Its editable mesh, material and PNG resolve independently of the GLB. The mesh contains 4,087 vertices, 5,898 triangles and 124 joints with 124 bind poses. The rest-pose mesh is approximately 1.90 m tall. [Prefab](../../Assets/FFOne/Content/Characters/NPCs/npc_kiva/Prefabs/npc_kiva.prefab)

Unity 6000.6.12f1 rendered the prefab with Vulkan and the project's `PC_RPAsset`. The URP/Lit material uses an opaque, double-sided surface, metallic 0, smoothness 0.176 and the sRGB base-color PNG with nine mip levels. Unity reported the shader as supported and free of shader errors.

A temporary one-second Unity clip rotated the left upper arm, right forearm and head. At 0, 0.25, 0.50, 0.75 and 1 second it moved 0, 2,616, 2,628, 2,616 and 0 vertices, using a 1 mm movement threshold. For the posed frames, the preview rendered the sampled mesh with the same material to avoid a stale Editor preview skin buffer. The clip was held in memory and discarded. Full-size frames and the run report are in the local ignored folder `Logs/Studio/kiva`.

## NPC 3398 publication

The client XDT and its native publication map `npc_kiva` to `ffone/a50fd22e67ba7f34c8d394744d08036b`. The existing Kiva Addressables group publishes this address. The route has an empty list of animation clips. The server gameplay table at RustyFusion revision `a9254ce` matches all gameplay sections of both the raw and native Unity tables. The publication receipt was refreshed after verifying the previous raw and native tables had equivalent data.

Unity 6000.6.12f1 loaded the XDT and prefab with the Editor Fast Mode locator and provider. `WorldNpcCatalog` returned Kiva and `NativeModelAssets.LoadAsync` resolved the same prefab. An isolated Editor preview applied the NPC scale of 0.95 and rendered the skinned mesh and its texture. A Windows player build and server spawn are outside this check. The receipt and capture are in `Logs/Studio/kiva-3398`.
