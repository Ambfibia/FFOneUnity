# Editing tutorial cutscenes in Unity

Open `Assets/Cinematics/Tutorial` in the Project window outside Play Mode.
Double-click a `*Stage.playable` or its `*Stage.prefab`. The stage inspector
also has an **Edit and preview in Timeline** button. Unity opens the prefab,
binds Timeline to its PlayableDirector and shows a 16:9 **Shot preview**.
The environment is a temporary copy of `map_01_01` in a separate preview scene.

Use Timeline playback or drag the playhead in either direction. Try
`InfectionCStage` around 2.85 seconds for the Nano burst or `BasicCombatCStage`
between 17.5 and 39 seconds for the Planet Fusion panorama. Save both the
Timeline and prefab edits. Leaving Prefab Mode closes the preview and releases
the environment. The map stays out of the prefab.

## What to edit

| Change | Where to edit |
| --- | --- |
| Camera and cuts | Select a shot clip on the camera Animation track. Record the camera transform or adjust keys in Curves or Animation. Where present, keep the focus mark aligned with the subject for gameplay camera collision. |
| NPC movement and poses | Edit the actor mark's movement, the model's Animator clips and the Activation track for its visible interval. A costume change can use two models sharing one actor ID. |
| Player | Edit the player mark and animation clips. Key `MovePlayer`, `TurnPlayer` or `FaceActor` on the stage for the corresponding gameplay action. |
| Screen overlays | Animate `Bars` and `Fade` from 0 to 1. Set the location key in `Caption` and animate `Characters` and `Opacity`. Use `Pan` and `PanSeconds` for the panorama. |
| Effects | Move or resize Control clips. The clip's prefab and source transform determine the effect and its attachment. Signal tracks hold gameplay events such as projectile launches and the removal of Tech Wing. Edit reactions on the bound SignalReceiver. |
| Sound | Edit Audio tracks on their bound AudioSources. Ordinary effects and finite loops use Unity's clip trims, fades and mix. |
| Exits and skipping | In the stage inspector, set `KeepOnExit` and `ExitMotion` per cast member. Assign `SkipMark` and `SkipMotion` for actors retained after a skip. An empty skip mark removes that cast member. Check `PlayerOnSkip`, `WeaponOnSkip`, `NanoOnSkip` and `ExitOpaque` separately. |

The Timeline asset owns the duration. When extending a fixed-length cutscene,
move its end marker and check the last camera, presentation and activation keys.

## Preview and gameplay

All ten entries in `TutorialContent.Cinematics` reference stage prefabs directly.
The game instantiates the same prefab, advances its director after the world is
ready, and hands surviving actors back to gameplay before destroying the stage.
Pausing or blocking the tutorial holds the director's clock.

- The preview uses a shared dressed player model where the player is visible.
  Gameplay resolves each motion by name for the selected avatar. Use clips
  supported by that avatar's animation profile. The camera and movement keys
  use authored starting positions. Player approach and collision can affect
  framing in the running game.
- The preview shows the location caption in English. Interactive hints, live
  HUD, combat simulation, projectiles and quest changes require gameplay.
- Dialogue, music and persistent loops play as ordinary audio in the editor.
  In game their assigned clip and start time trigger the corresponding audio
  channel. These channels play the full cue independently of Timeline trims
  and fades. Use a catalogued English voice clip to retain translated speech,
  subtitles and chat. Long localized lines can delay the next cue.
- Verify both normal playback and skip when changing a transition. The
  Edit Mode fixtures `TutorialNativeTimelineTests`, `TutorialCinematicTests`
  and `TutorialCinematicEffectTrackTests` cover bindings, backwards seeking,
  effect lifetimes and cast handoff.
