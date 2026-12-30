using System;
using FFOne.Content;
using FFOne.World;
using System.Collections.Generic;
using UnityEngine;

namespace FFOne.Tutorial
{
    public sealed partial class TutorialController
    {
        // Chapter_02..07 stage IDs, transitions, delays, positions and task IDs are
        // from ffone-tutorial-core and tutorial_runtime/logic, not saved progression.
        Vector3? marker;
        string instruction = "";
        readonly Dictionary<string, string> instructionKeys = new(StringComparer.OrdinalIgnoreCase);
        float pendingWarp = -1;
        Vector3 warpTarget;
        const float LessonRadius = 6;
        GameObject lessonBarrier;
        static readonly Vector3 LedgeApproach = new(555.82f, -105, 654.2f);
        static readonly Vector3 LedgeLanding = new(566, -99, 665);
        static readonly Vector3 FusionPortal = new(564.31f, -91, 724.16f);
        static readonly Vector3 LairDexter = new(587, -133, 984);
        static readonly Vector3 BridgeGuide = new(907, 11, 685);

        // The movement lesson ends on the upper ledge. Limit the player's route,
        // leaving the authored rocks, camera and cinematic actors on their own colliders.
        internal static Vector3 LimitLessonPosition(TutorialStage stage, Vector3 position)
        {
            if (stage.Chapter != 0 || stage.Step < 7) return position;
            // Steering requires travelling more than five metres, even after a 90 degree turn.
            const float radius = LessonRadius;
            Vector3 Nearest(Vector3 start, Vector3 end)
            {
                start.y = end.y = position.y;
                var axis = end - start;
                return start + axis * Mathf.Clamp01(Vector3.Dot(position - start, axis) / axis.sqrMagnitude);
            }

            var nearest = Nearest(StartPosition, LedgeApproach);
            if (stage.Step == 11)
            {
                var ascent = Nearest(LedgeApproach, LedgeLanding);
                if ((position - ascent).sqrMagnitude < (position - nearest).sqrMagnitude) nearest = ascent;
            }
            // World coordinates here have a precision of about 0.06 mm. Keep a
            // stationary capsule on the boundary from receiving a new correction each tick.
            var offset = position - nearest;
            const float tolerance = .0001f;
            if (offset.sqrMagnitude <= (radius + tolerance) * (radius + tolerance)) return position;
            return nearest + offset.normalized * radius;
        }

        Vector3 LessonVelocity(Vector3 velocity, float delta)
        {
            if (Stage.Chapter != 0 || Stage.Step < 7 || delta <= 0) return velocity;
            var position = Player.position;
            // Recover an out-of-bounds spawn or a physics push without pulling the
            // capsule through a wall. Normal input slides along the boundary.
            if ((position - LimitLessonPosition(Stage, position)).sqrMagnitude > motor.radius * motor.radius)
            {
                WarpPlayer(Stage.Step == 11 ? LedgeApproach : StartPosition);
                return Vector3.zero;
            }
            var proposed = position + velocity * delta;
            return velocity + (LimitLessonPosition(Stage, proposed) - proposed) / delta;
        }

        // Chapter_02 places ETC_domeglass_04 after BasicMove. Chapter_03
        // removes it before BasicCombatC, after both encounters.
        internal static bool ShowsLessonBarrier(TutorialStage stage) =>
            (stage.Chapter == 0 && stage.Step >= 2) || (stage.Chapter == 1 && stage.Step < 8);

        void UpdateLessonBarrier()
        {
            if (!ShowsLessonBarrier(Stage))
            {
                if (lessonBarrier) Destroy(lessonBarrier);
                lessonBarrier = null;
                return;
            }
            if (lessonBarrier || !worldRoot || !content || !content.LessonBarrier) return;

            lessonBarrier = Instantiate(content.LessonBarrier, new Vector3(550, -110, 650),
                Quaternion.identity, worldRoot.transform);
            lessonBarrier.transform.localScale = new Vector3(1, 2, 1);
        }

        void SetStage(int chapter, int step, bool preserveEvents = false)
        {
            var next = TutorialStages.Get(chapter, step);
            // Opening the menu and selecting Journal are two steps of the same spoken request.
            bool continuing = next.Voice == null && next.Instruction != null && next.Instruction == Stage.Instruction;
            if (!continuing)
            {
                pendingGuidance = default;
                if (voiceIsInstruction && voice) voice.Stop();
            }
            Stage = next;
            if (Stage.Scene == TutorialScene.BasicMove) nanoEquipped = false;
            UpdateLessonBarrier();
            // The skyline in the flyovers extends beyond the gameplay horizon.
            if (projection) projection.SetResidentHorizon(Stage.Scene == TutorialScene.None
                ? WorldObjectRange.DefaultHorizon : 512);
            stageTime = 0;
            stageOrigin = Player.position; stageOriginYaw = yaw;
            if (!preserveEvents) { deaths = damageNpc = damageUser = 0; jumped = nanoPowerUsed = false; }
            missionSelected = accepted = rewardClaimed = warped = false;
            marker = null;
            instruction = LocalizeLiteral(Stage.Instruction);
            subtitle = ""; voiceSubtitles.Clear();
            if (!string.IsNullOrEmpty(Stage.Voice) && TutorialAuxiliaryTimeline.ForStage(chapter, step) == TutorialAuxiliarySequence.None) PlayGuidance(Stage.Voice);
            if (Stage.Scene != TutorialScene.None)
            {
                interacting = 0; mainMenu = journal = false;
                conversationCamera.Restore();
                avatar?.PlayerAnimation?.ResetLocomotion();
                if (Stage.Scene == TutorialScene.InfectionC)
                {
                    AdvanceTutorialTask(0);
                    Animate(Actor(3000), "stand1");
                }
                cinematics.Begin(Stage.Scene);
            }
            if (chapter == 0)
            {
                marker = step switch {
                    3 => StartPosition + new Vector3(0, 2, -8),
                    4 => StartPosition + new Vector3(8, 2, 0),
                    5 => StartPosition + new Vector3(7, 5, 0),
                    6 => StartPosition + new Vector3(4, 1, 0),
                    7 => StartPosition + new Vector3(9, 1, 0),
                    10 => LedgeApproach + Vector3.up,
                    11 => LedgeLanding, _ => null
                };
                if (step == 7) { yaw = 90; pitch = LegacyGameplayCameraInput.DefaultPitch; }
            }
            SyncAuxiliary();
        }
        void IndexInstructions()
        {
            instructionKeys.Clear();
            if (!Russian) return;
            foreach (var entry in LocalizationCatalog.EnglishEntries)
                if (entry.Name.StartsWith("tutorial.", StringComparison.Ordinal) ||
                    entry.Name.StartsWith("content.tutorial.", StringComparison.Ordinal))
                    instructionKeys.TryAdd((string)entry.Value, entry.Name);
        }

        string LocalizeLiteral(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            if (!Russian) return value;
            if (instructionKeys.Count == 0) IndexInstructions();
            return instructionKeys.TryGetValue(value, out string key) ? Localized(key) : value;
        }
        bool Near(int id, float radius)
        {
            if (!actors.TryGetValue(id, out var actor) || !actor) return false;
            return actor.Damaged || Vector3.Distance(Player.position, actor.transform.position) <= radius;
        }
        bool SceneDone => Stage.Scene != TutorialScene.None && cinematics.Finished;
        void Evaluate()
        {
            if (pendingWarp >= 0)
            {
                pendingWarp += Time.deltaTime;
                fade = TutorialEffectPlayback.WarpFade(pendingWarp);
                if (pendingWarp < TutorialEffectPlayback.WarpDuration) return;
                bool bridgeScene = Stage.Chapter == 4 && Stage.Step == 16;
                Vector3 destinationFocus = interacting switch
                {
                    1009 => FusionPortal,
                    1012 => LairDexter,
                    _ => BridgeGuide
                };
                FacePlayer(Heading(warpTarget, destinationFocus, Player.rotation));
                pitch = LegacyGameplayCameraInput.DefaultPitch;
                WarpPlayer(warpTarget);
                // Present the destination camera before lifting the overlay.
                // NanoPowerA owns the cave exit's subsequent fade-in.
                UpdateCamera();
                pendingWarp = -1; fade = bridgeScene ? 1 : 0; interacting = 0; warped = true;
            }
            switch (Stage.Chapter)
            {
                case 0: MovementProgress(); break;
                case 1: CombatProgress(); break;
                case 2: MinimapProgress(); break;
                case 3: MissionProgress(); break;
                case 4: InfectionProgress(); break;
                case 5: NanoProgress(); break;
            }
        }

        void MovementProgress()
        {
            switch (Stage.Step)
            {
                case 0: SetStage(0, 1); break;
                case 1: if (SceneDone) SetStage(0, 2); break;
                case 2: if (stageTime >= 1.5f && GuidanceVoiceFinished) SetStage(0, 3); break;
                case 3: case 4: case 5: case 6:
                    Vector3 position = ViewCamera.WorldToViewportPoint(marker!.Value);
                    float halfWidth = Stage.Step < 5 ? 300 : ViewCamera.pixelWidth * .5f;
                    float halfHeight = Stage.Step < 5 ? float.PositiveInfinity : Stage.Step == 5 ? 150 : 50;
                    if (position.z > 0 && Mathf.Abs(position.x - .5f) * ViewCamera.pixelWidth < halfWidth &&
                        Mathf.Abs(position.y - .5f) * ViewCamera.pixelHeight < halfHeight)
                        SetStage(0, Stage.Step + 1);
                    break;
                case 7: if (Vector3.Distance(Player.position, StartPosition + new Vector3(9, 1, 0)) < 3) SetStage(0, 8); break;
                case 8: if (HorizontalDistance(Player.position, stageOrigin) > 5) SetStage(0, 9); break;
                case 9: if (HorizontalDistance(Player.position, stageOrigin) > 5 && Mathf.Abs(Mathf.DeltaAngle(yaw, stageOriginYaw)) > 40) SetStage(0, 10); break;
                case 10: if (Vector3.Distance(Player.position, LedgeApproach) < 3) SetStage(0, 11); break;
                case 11: if (Vector3.Distance(Player.position, LedgeLanding) < 3 && jumped && IsPlayerGrounded()) SetStage(1, 0); break;
            }
        }
        static float HorizontalDistance(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));
        void CombatProgress()
        {
            if (Stage.Step is 6 or 7 && deaths == 0) EnsureCombatOpponent();
            switch (Stage.Step)
            {
                case 0: SetStage(1, 1); break;
                case 1: if (SceneDone) SetStage(1, 2); break;
                case 2: if (target && target.Hostile) SetStage(1, 3); break;
                case 3: if (damageNpc > 0) SetStage(1, 4, true); break;
                case 4:
                    if (deaths >= 3)
                    {
                        foreach (var actor in actors.Values)
                            if (actor && actor.RuntimeId is >= 1001 and <= 1003)
                                foreach (var receiver in actor.Animations)
                                    if (receiver && receiver.FinishingDeath) return;
                        RemoveActor(1001); RemoveActor(1002); RemoveActor(1003);
                        SetStage(1, 5);
                    }
                    break;
                case 5:
                    if (SceneDone)
                    {
                        EnsureCombatOpponent();
                        SetStage(1, 6);
                    }
                    break;
                // Direct legacy step write preserves the death edge on the first damage tick.
                case 6:
                    if (deaths > 0) SetStage(1, 8);
                    else if (damageUser > 0) SetStage(1, 7, true);
                    break;
                case 7: if (deaths > 0) SetStage(1, 8); break;
                case 8:
                    if (SceneDone) { RemoveActor(1005); RemoveActor(100); RemoveActor(101); SetStage(2, 0); }
                    break;
            }
        }
        void EnsureCombatOpponent()
        {
            // The introductory shot and the fight normally share the same instance.
            // If the shot retired its cast, restore the missing combatant at its authored skip mark.
            const int opponent = 1005;
            if (actors.TryGetValue(opponent, out var actor) && actor && actor.isActiveAndEnabled &&
                actor.Hostile && actor.Hp > 0 && actor.Animations is { Length: > 0 } &&
                actor.Animations[0] && actor.Animations[0].isActiveAndEnabled) return;

            var scene = Array.Find(content.Cinematics, s => s.Scene == TutorialScene.BasicCombatB);
            var member = Array.Find(scene.Cast, c => c.ActorId == opponent);
            var pose = member.SkipMark;
            var restored = SpawnActor(member.ActorId, member.NpcType, pose.position, pose.eulerAngles.y);
            var position = restored.transform.position;
            if (worldStream && worldStream.NpcFloor(position, actors[opponent].Height) is float floor)
            {
                position.y = floor;
                restored.transform.position = position;
            }
        }

        void MinimapProgress()
        {
            switch (Stage.Step)
            {
                case 0: SetStage(2, 5); break;
                case 5: if (Near(1005, 50)) SetStage(2, 6); break;
                case 6: if (Near(1005, 25)) SetStage(3, 0); break;
            }
        }
        void MissionProgress()
        {
            switch (Stage.Step)
            {
                case 0:
                    // A pad press on arrival has already opened the conversation.
                    if (interacting == 1005) SetStage(3, 3);
                    else if (Near(1005, FirstMissionApproachRange)) SetStage(3, 1);
                    break;
                case 1: if (interacting == 1005) SetStage(3, 3); break;
                case 3: if (missionSelected) SetStage(3, 100); break;
                case 100: if (stageTime >= 9 && GuidanceVoiceFinished) SetStage(3, 101); break;
                case 101:
                    if (accepted)
                    {
                        playHudSound?.Invoke("mission_accepted");
                        AdvanceTutorialTask(2248);
                        SetStage(3, 102);
                    }
                    break;
                case 102:
                    if (interacting == 0)
                    {
                        SpawnActor(2000, 2374, new Vector3(697, -82, 794));
                        SpawnActor(1100, 2676, new Vector3(697, -82, 794), WorldCoordinates.FromServerHeading(90));
                        SetStage(3, 4);
                    }
                    break;
                case 4: if (currentTask == 2249) SetStage(3, 5); break;
                case 5: if (stageTime >= 3.5f && GuidanceVoiceFinished) SetStage(3, 6); break;
                case 6: if (mainMenu) { RemoveActor(1100); SetStage(3, 7); } break;
                case 7: if (journal) { mainMenu = false; SetStage(3, 8); } break;
                case 8: if (journal && GuidanceVoiceFinished && stageTime >= 4) SetStage(3, 9); break;
                case 9: if (journal && GuidanceVoiceFinished && stageTime >= 2.5f) SetStage(3, 10); break;
                case 10: if (journal && GuidanceVoiceFinished && stageTime >= 2.5f) SetStage(3, 11); break;
                case 11: if (journal && GuidanceVoiceFinished && stageTime >= 4.2f) SetStage(3, 12); break;
                case 12: if (!journal) SetStage(3, 13); break;
                case 13: if (Near(1005, 15)) SetStage(3, 14); break;
                case 14: if (interacting == 1005) SetStage(3, 16); break;
                case 16: if (missionSelected) SetStage(3, 17); break;
                case 17:
                    if (rewardClaimed)
                    {
                        var completion = ContentAssets.Load<AudioClip>("audio/sfx/ui/mission_completed");
                        if (completion && sound) sound.PlayOneShot(completion);
                        SetStage(3, 18);
                    }
                    break;
                case 18:
                    if (interacting == 0)
                    {
                        SpawnActor(1007, 2672, new Vector3(624, -82, 772), WorldCoordinates.FromServerHeading(275));
                        var gate = new Vector3(596, -82, 784);
                        SpawnActor(1008, 2375, gate);
                        SpawnActor(1009, 2694, gate, WorldCoordinates.FromServerHeading(291));
                        AdvanceTutorialTask(2250);
                        SetStage(4, 0);
                    }
                    break;
            }
        }
        void InfectionProgress()
        {
            switch (Stage.Step)
            {
                case 0: if (Near(1007, 10)) SetStage(4, 1); break;
                case 1: if (interacting == 1007) SetStage(4, 2); break;
                case 2:
                    if (accepted)
                    {
                        AdvanceTutorialTask(2251);
                        SetStage(4, 101);
                    }
                    break;
                case 101: if (stageTime >= 6.3f && GuidanceVoiceFinished) SetStage(4, 102); break;
                case 102:
                    if (interacting == 0) SetStage(4, 3);
                    break;
                case 3: if (SceneDone) { RemoveActor(1012); SetStage(4, 4); } break;
                case 4:
                    if (interacting == 1009) SetStage(4, 6);
                    else if (Near(1009, 20)) SetStage(4, 5);
                    break;
                case 5: if (interacting == 1009) SetStage(4, 6); break;
                case 6:
                    if (warped)
                    {
                        SpawnActor(1010, 2376, new Vector3(595, -92, 745));
                        SpawnActor(1011, 2377, new Vector3(564.5f, -91, 724));
                        SpawnActor(1012, 2695, FusionPortal);
                        RemoveActor(1005); AdvanceTutorialTask(2252); SetStage(4, 8);
                    }
                    break;
                case 8: if (Near(1012, 15)) SetStage(4, 200); break;
                case 200: if (interacting == 1012) SetStage(4, 201); break;
                case 201:
                    if (warped)
                    {
                        SetAmbient(lairLoop);
                        SpawnActor(3001, 2378, LairDexter);
                        SpawnActor(3000, 2673, LairDexter, WorldCoordinates.FromServerHeading(262)); AdvanceTutorialTask(2253); SetStage(4, 9);
                    }
                    break;
                case 9: if (interacting == 3000) SetStage(4, 109); break;
                case 109: if (missionSelected) { AdvanceTutorialTask(2254); SetStage(4, 210); } break;
                case 210:
                    if (SceneDone)
                    {
                        // Both the Timeline and its skip actions have already staged the duel.
                        FacePlayer(Heading(Player.position, Actor(4000).transform.position, Player.rotation));
                        SetStage(4, 10);
                    }
                    break;
                case 10:
                    if (deaths > 0) SetStage(4, 13);
                    else if (Near(4000, 20)) SetStage(4, 11);
                    break;
                case 11: if (deaths > 0) SetStage(4, 13); break;
                case 13:
                    if (SceneDone)
                    {
                        FacePlayer(Heading(Player.position, Actor(4001).transform.position, Player.rotation));
                        SetStage(4, 15);
                    }
                    break;
                case 15: if (interacting == 4001) SetStage(4, 16); break;
                case 16: if (warped) { StopLoops(); SetAmbient(outdoorLoop); SetStage(5, 0); } break;
            }
        }
        void NanoProgress()
        {
            switch (Stage.Step)
            {
                case 0:
                    SpawnActor(5100, 2671, BridgeGuide, 180);
                    // Match NanoPowerA's Angle command even when the player skips the flyover.
                    SpawnActor(5101, 2800, new Vector3(908, 11, 682), 104 + 180);
                    SetStage(5, 1);
                    break;
                case 1: if (SceneDone) { RemoveActor(2); SetStage(5, 2); } break;
                case 2: if (Near(5100, 28)) SetStage(5, 3); break;
                case 3:
                    if (SceneDone)
                    {
                        SetStage(5, 4);
                    }
                    break;
                case 4: if (nanoActive) SetStage(5, 6); break;
                case 6: if (nanoPowerUsed) SetStage(5, 7); break;
                case 7: if (interacting == 5100) SetStage(5, 8); break;
                case 8: if (SceneDone) SetStage(5, 9); break;
                case 9: Finish(); break;
            }
        }
        void RequestWarp()
        {
            if (pendingWarp >= 0) return;
            // Accepted XDT m_pWarpData rows 253,254,255. Unity axis order is X,Z,Y /100.
            warpTarget = interacting switch {
                1009 => new Vector3(595.73f, -90.66f, 745.45f),
                1012 => new Vector3(596.12f, -133, 985.67f),
                4001 => new Vector3(907.65f, 10.43f, 715.58f),
                _ => throw new InvalidOperationException("No tutorial warp owned by this actor.")
            };
            PlayServiceVoice("ClickWarp");
            pendingWarp = 0;
            var departure = effects.Spawn(TutorialEffectPlayback.WarpEffect, Player.position);
            departure.transform.rotation = Player.rotation;
            if (sound && warpSound) sound.PlayOneShot(warpSound);
        }
        int ObjectiveNpc => Stage.Chapter switch {
            2 => 1005,
            3 => Stage.Step == 4 ? 1100 : 1005,
            4 => Stage.Step < 3 || Stage.Step == 101 || Stage.Step == 102 ? 1007
                : Stage.Step <= 6 ? 1009 : Stage.Step == 8 || Stage.Step == 200 || Stage.Step == 201 ? 1012
                : Stage.Step == 9 || Stage.Step == 109 ? 3000 : Stage.Step == 10 || Stage.Step == 11 ? 4000 : 4001,
            5 => Stage.Step == 4 || Stage.Step == 6 ? 5000 : 5100,
            _ => 0
        };
    }
}
