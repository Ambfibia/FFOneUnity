using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using UnityEngine;
using UnityEngine.Rendering;

namespace FFOne.World
{
    internal enum NpcMissionStatus { None, Offer, TurnIn }

    public sealed partial class NetworkEntityView
    {
        enum NpcMotion { Unset, Idle, Walk, Run, Ready, Attack, Hit, Stun, Sleep, Death }

        public WorldEntity Entity { get; internal set; }
        Characters.PlayerContactShadow contactShadow;

        internal void SetContactShadow(bool visible, NetworkWorldEntities replicas)
        {
            visible &= !Entity.Hidden && (Entity.Kind == WorldEntityKind.Player ||
                Definition != null && !Definition.HiddenMarker && Definition.Height > 0);
            if (visible && !contactShadow)
            {
                contactShadow = gameObject.AddComponent<Characters.PlayerContactShadow>();
                contactShadow.Replicas = replicas;
            }
            if (contactShadow) contactShadow.enabled = visible;
        }
        public WorldNpcDefinition Definition { get; internal set; }
        internal bool CanInteract => Entity.Interactable && Definition?.AmbientOnly != true;
        internal BoxCollider Body { get; private set; }
        internal void RefreshBody()
        {
            if (Body) Body.enabled = Entity is { Hidden: false, Scenery: false, Hp: > 0 };
        }
        internal Vector3 Destination;
        internal Quaternion? DesiredHeading;
        internal float Speed;
        internal Animation LegacyAnimation;
        internal NativeNpcAnimator NpcAnimator;
        internal WorldLightRange BossLight;
        internal NativeAvatarPreview Avatar;
        internal bool WantsComputer => Entity.FullUi && Entity.Hp > 0 && !Entity.Hidden &&
            !Entity.Ziplining && !Entity.LauncherFlight && Entity.RideState == 0 && Entity.SlopeId == 0;
        internal WorldNanoCompanion Nano;
        internal string LastClip;
        Coroutine modelFade;
        bool fadingOut;
        static readonly int AvatarVisibility = Shader.PropertyToID("_AvatarVisibility");
        MaterialPropertyBlock fadedMaterial;
        float modelOpacity;

        internal void FadeModel(bool visible)
        {
            if (modelFade != null) StopCoroutine(modelFade);
            fadingOut = !visible;
            modelFade = StartCoroutine(Fade());
            IEnumerator Fade()
            {
                var renderers = GetComponentsInChildren<Renderer>(true);
                float delta = 0;
                while (!StepModelFade(renderers, visible, delta))
                {
                    yield return null;
                    delta = Time.deltaTime;
                }
                modelFade = null;
                fadingOut = false;
                if (!visible) Destroy(gameObject);
            }
        }

        internal bool StepModelFade(Renderer[] renderers, bool visible, float delta)
        {
            float target = visible ? 1 : 0;
            modelOpacity = Mathf.MoveTowards(modelOpacity, target, delta / .35f);
            fadedMaterial ??= new MaterialPropertyBlock();
            foreach (var renderer in renderers)
            {
                if (!renderer) continue;
                renderer.GetPropertyBlock(fadedMaterial);
                fadedMaterial.SetFloat(AvatarVisibility, modelOpacity);
                renderer.SetPropertyBlock(fadedMaterial);
            }
            return modelOpacity == target;
        }

        NpcMotion npcMotion;
        internal bool NpcMoving => npcMotion is NpcMotion.Walk or NpcMotion.Run;
        bool readyAfterOverlay, spellPreparation, spellStarted;
        string spellMotion;
        float spellUntil;
        float npcActionUntil;
        float escortReadyUntil;
        internal float NpcMovingUntil;
        const int EscortWaypointLimit = 16; // Two seconds of movement at 8 Hz.
        Queue<(Vector3 Target, float Speed, bool Running)> escortPath;
        bool IsEscorting => Definition?.IsGroupNpc == true && !Entity.Interactable && !Entity.Scenery;
        bool NpcRunning => escortPath is { Count: > 0 } ? escortPath.Peek().Running : Entity.NpcRunning;
        internal float NextFloorCheck;
        int idleCycles;
        string humanIdle;
        float humanIdleStarted, humanIdleDuration;
        bool humanIdleSoundPending;
        NetworkWorldController humanWorld;
        public bool IsNpc => Entity?.Kind == WorldEntityKind.Npc;
        public bool Hostile => Definition?.Hostile == true && Entity?.Scenery != true;
        internal bool TryWeaponDistance(WeaponTargetCone cone, out float distance)
        {
            distance = 0;
            return Hostile && Entity is { Kind: WorldEntityKind.Npc, Hidden: false, Hp: > 0 } &&
                isActiveAndEnabled && cone.TryDistance(transform.position, Definition.Height, Definition.Radius, out distance);
        }

        float modelHeight;
        Renderer[] mobSurfaces;
        bool radarMarked;
        internal float TargetHeight => modelHeight > 0 ? modelHeight : Definition?.Height ?? 1.8f;

        internal void BindNpcRenderers(Renderer[] renderers)
        {
            // The interaction capsule can be much taller than a small mob. Measure
            // the model once, before status effects or markers can inflate its bounds.
            modelHeight = 0;
            mobSurfaces = Hostile ? renderers : null;
            radarMarked = false;
            foreach (var renderer in renderers)
            {
                if (Definition?.Hostile == true && renderer is SkinnedMeshRenderer or MeshRenderer)
                {
                    float top = renderer.bounds.max.y - transform.position.y;
                    if (float.IsFinite(top)) modelHeight = Mathf.Max(modelHeight, top);
                }
                renderer.enabled = !Entity.Hidden;
            }
        }

        internal void ShowRadarMark(bool marked)
        {
            if (mobSurfaces == null || radarMarked == marked) return;
            radarMarked = marked;
            WorldNpcSkins.SetRadarMark(mobSurfaces, marked);
        }

        bool standingSpeaker;
        Vector3? lastSpeakerFloor;
        internal bool FollowsFloor => Definition is { Height: > 0, HiddenMarker: false } &&
            (Definition.Hostile || Definition.IsNanoStation || standingSpeaker);

        internal static bool IsStandingSpeaker(WorldNpcDefinition npc, int map, Transform root, Transform[] bones,
            NativeNpcAnimator animator)
        {
            // Some friendly characters hover even with the same XDT leg style as
            // pedestrians. Check the authored support point before idle animation.
            if (npc is not { Team: 1, FixedConversationHeading: false }) return false;
            // Ordinary conversations also take place inside the mentor room.
            // Keep authored heights in lairs and unknown instances.
            if (map != 0)
            {
                var travel = WorldTravelCatalog.Load();
                if (!travel.Maps.ContainsKey(map) || travel.LairMaps.Contains(map)) return false;
            }
            // The same ground rig can be a vendor, a warp contact or an ambient
            // animal. A service category says nothing about its stance.
            if (npc.HnpcAppearance >= 0 || animator && animator.RootSupport) return true;
            // A warp robot needs its ground chassis. A substitute character
            // playing a pose for this service does not provide that support.
            if (npc.IsWarpAgent) return false;
            bool AtBase(Transform bone) => bone && Mathf.Abs(root.InverseTransformPoint(bone.position).y) <= .05f;
            var feet = Array.Find(bones, bone => bone.name is "Bip01 Footsteps" or "Bip01_Footsteps");
            // Some rigs place the helper above the floor even while both
            // toes rest on it. Prefer either positive support measurement.
            if (AtBase(feet)) return true;
            var (left, right) = GroundLegPose.FindFeet(bones);
            var leftToe = GroundLegPose.FindToe(left);
            var rightToe = GroundLegPose.FindToe(right);
            // A relaxed pose can raise one heel and its toe together.
            if (leftToe || rightToe) return AtBase(leftToe) || AtBase(rightToe);
            if (feet) return false;
            // Some rigs end at the ankles. Only fall back to them when there
            // are no toe helpers, so airborne rigs keep their authored pose.
            bool LowAnkle(Transform bone) => bone && Mathf.Abs(root.InverseTransformPoint(bone.position).y)
                <= Mathf.Min(.2f, npc.Height * .1f);
            return LowAnkle(left) && LowAnkle(right);
        }

        internal float FloorHeight(WorldStreamer stream, Vector3 position)
        {
            position.y = Destination.y;
            if (!standingSpeaker) return stream.NpcFloor(position, Definition.Height) ?? position.y;

            // A missing tile returns the packet height for this frame. Keep the
            // last confirmed support until the speaker actually moves away.
            if (lastSpeakerFloor is Vector3 last && (last.x != position.x || last.z != position.z))
                lastSpeakerFloor = null;
            float? floor = stream.StandingNpcFloor(position, Definition.Height,
                vehicle: NpcAnimator && NpcAnimator.HasGroundAnchor, summoned: Entity.Summoned,
                previousFloor: lastSpeakerFloor?.y);
            if (floor.HasValue)
            {
                position.y = floor.Value;
                if (!Entity.Summoned) lastSpeakerFloor = position;
            }
            return position.y;
        }

        internal Vector3 PathTarget(float currentY)
        {
            var target = Destination;
            if (FollowsFloor) target.y = currentY;
            return target;
        }

        internal void SnapToDestination(WorldStreamer stream)
        {
            escortPath?.Clear();
            var position = Destination;
            if (stream && FollowsFloor && Entity.Hp > 0) position.y = FloorHeight(stream, position);
            transform.position = position;
        }

        internal bool HasPath
        {
            get
            {
                if (escortPath is { Count: > 0 }) return true;
                var position = transform.position;
                return (PathTarget(position.y) - position).sqrMagnitude > .0001f;
            }
        }

        internal void RecordNpcWaypoint(float now)
        {
            NextFloorCheck = 0;
            if (!IsEscorting || Speed <= 0 || Entity.Hp <= 0)
                escortPath?.Clear();
            else if (HasPath)
            {
                // Several 8 Hz samples can arrive together or while a melee clip
                // holds the actor. Preserve each bend and the gait of its own leg.
                escortPath ??= new();
                if (escortPath.Count >= EscortWaypointLimit) escortPath.Clear();
                escortPath.Enqueue((Destination, Speed, Entity.NpcRunning));
            }
            if (Speed <= 0) NpcMovingUntil = 0;
            else if (HasPath) NpcMovingUntil = now + .21f;
        }

        internal Vector3 StepPath(Vector3 position, float deltaTime, out Vector3 direction)
        {
            direction = Vector3.zero;
            if (HoldNpcMovement) return position;
            if (escortPath is not { Count: > 0 })
            {
                var target = PathTarget(position.y);
                direction = target - position;
                return direction.sqrMagnitude is 0 or > 900 ? target :
                    Vector3.MoveTowards(position, target, Mathf.Max(.1f, Speed) * deltaTime);
            }

            while (escortPath.Count > 0 && deltaTime > 0)
            {
                var leg = escortPath.Peek();
                var target = leg.Target;
                if (FollowsFloor) target.y = position.y;
                var delta = target - position;
                float distance = delta.magnitude;
                if (distance > 0) direction = delta;
                // Recover a backlog after combat without taking a shortcut
                // across corners or slowing the whole route to the last step.
                float speed = leg.Speed * Mathf.Clamp(1 + .25f * (escortPath.Count - 2), 1, 2);
                if (distance <= 30)
                {
                    if (distance > speed * deltaTime) return position + delta * (speed * deltaTime / distance);
                    deltaTime -= distance / speed;
                }
                position = target;
                escortPath.Dequeue();
            }
            return position;
        }

        internal const int MissionOfferEffect = 866, MissionTurnInEffect = 865;
        Transform iconAnchor, headBone;
        GameObject overheadIcon;
        Renderer overheadSymbol;
        Renderer[] overheadRenderers;
        internal bool InConversation { get; set; }
        internal bool HasMissionIcon => overheadEffect != serviceEffect && overheadSymbol && !overheadSymbol.forceRenderingOff;
        internal float NpcHeadTop => headBone
            ? headBone.position.y + Mathf.Clamp(Definition.Height * .16f, .25f, .45f)
            : transform.position.y + Definition.Height * transform.lossyScale.y * .8f;
        internal float NpcLookHeight => headBone ? headBone.position.y : NpcHeadTop;
        internal Transform HeadBone => headBone;

        // Particle bounds enclose a rotating billboard, including its transparent margin.
        internal float OverheadIconTop => overheadSymbol && !overheadSymbol.forceRenderingOff
            ? overheadSymbol.bounds.center.y + Mathf.Min(overheadSymbol.bounds.extents.y, .26f)
            : float.NegativeInfinity;
        int serviceEffect, overheadEffect;

        internal void BindNpcRig(NetworkWorldController world, Transform model = null)
        {
            var bones = Definition.Hostile || Definition.HiddenMarker ? null : GetComponentsInChildren<Transform>(true);
            if (model) model.localScale = Vector3.one * Definition.Scale;
            bool traffic = NpcAnimator && NpcAnimator.HasGroundAnchor;
            standingSpeaker = bones != null && world &&
                (world.MapNumber == 0 && traffic ||
                    IsStandingSpeaker(Definition, world.MapNumber, transform, bones, NpcAnimator));
            // The model can arrive between periodic floor checks. Settle the
            // actor before its first visible frame, including hostile rigs.
            if (FollowsFloor && world && world.Stream && Entity is { Hp: > 0 })
            {
                var position = transform.position;
                position.y = FloorHeight(world.Stream, position);
                transform.position = position;
            }
            if (bones == null) return;
            iconAnchor = Array.Find(bones, t => t.name == "GameIcon");
            if (!iconAnchor) iconAnchor = transform;
            headBone = NpcDialogueLook.FindHead(bones);
            if (NpcAnimator && Definition is { Team: 1, FixedConversationHeading: false } && !traffic)
                NpcAnimator.BindLegs(transform, bones);
            // Traffic already has a solid mesh that follows the animated chassis.
            if (!Body && !traffic) Body = Definition.CreateBody(transform, headBone);
            RefreshBody();
            SetMissionIcon(NpcMissionStatus.None, world ? world.View : null, raceRunning: null);
        }

        internal void SetMissionIcon(NpcMissionStatus status, Camera camera, bool? raceRunning)
        {
            // Interest and quest updates can arrive before the NPC model and its socket.
            if (!iconAnchor) return;
            serviceEffect = Definition.ServiceIcon(raceRunning);
            int id = Entity.Hidden || Entity.Hp <= 0 || !CanInteract ? 0 : status switch {
                NpcMissionStatus.TurnIn => MissionTurnInEffect,
                NpcMissionStatus.Offer => MissionOfferEffect,
                _ => serviceEffect
            };
            if (id == overheadEffect) return;
            if (overheadIcon)
            {
                overheadIcon.SetActive(false);
                Destroy(overheadIcon);
            }
            overheadEffect = id;
            overheadSymbol = null;
            overheadRenderers = null;
            if (id == 0) return;
            float iconScale = id == serviceEffect ? 1.05f : 1;
            overheadIcon = NativeCombatEffect.Spawn(iconAnchor, id, iconScale, false, camera, -1);
            overheadIcon.name = id == serviceEffect ? "NPC service icon ES" + id : "NPC mission icon ES" + id;
            overheadRenderers = overheadIcon.GetComponentsInChildren<Renderer>(true);
            overheadSymbol = Array.Find(overheadRenderers, renderer => renderer.gameObject.activeInHierarchy);
            PlaceNpcIcon();
            var texture = id == serviceEffect && overheadSymbol && !string.IsNullOrEmpty(Definition.OverheadIconAddress)
                ? ContentAssets.Load<Texture2D>(Definition.OverheadIconAddress) : null;
            // Both the particle cards and the animated mission meshes share materials with world effects.
            var overrides = new MaterialPropertyBlock();
            foreach (var renderer in overheadRenderers)
            {
                renderer.GetPropertyBlock(overrides);
                overrides.SetFloat("_FFOverhead", 1);
                if (renderer == overheadSymbol && texture) overrides.SetTexture("_MainTex", texture);
                renderer.SetPropertyBlock(overrides);
            }
            float scale = Mathf.Abs(iconAnchor.lossyScale.y);
            if (scale > .0001f) overheadIcon.transform.localScale = Vector3.one / scale;
        }
        internal void PlaceNpcIcon(bool speaking = false)
        {
            // A projected greeting owns the space above the speaker during dialogue.
            if (overheadRenderers == null) return;
            bool hidden = speaking || InConversation;
            foreach (var renderer in overheadRenderers)
                if (renderer && renderer.forceRenderingOff != hidden)
                    renderer.forceRenderingOff = hidden;
            if (!overheadIcon || iconAnchor != transform) return;
            // XDT height describes the interaction capsule. Short shopkeepers and
            // transport agents can have the same capsule as a full-size avatar.
            var center = transform.position;
            center.y = NpcHeadTop + (overheadEffect == serviceEffect ? .36f : .08f);
            overheadIcon.transform.position = center;
        }

        internal void Animate(string clip)
        {
            if (!isActiveAndEnabled) return;
            if (Entity.Kind == WorldEntityKind.Player && Entity.Hp <= 0 && clip != "death") return;
            bool attack = clip == "attack1";
            if (attack && Avatar && (Avatar.PersonalVehicleId > 0 || WantsComputer || Entity.Ziplining || Entity.LauncherFlight || Entity.RideState != 0)) return;
            if (LastClip == clip && !attack) return;
            // A shot occupies the upper layer. Keep the current gait and jump phase.
            if (!attack || !Avatar) LastClip = clip;
            if (Avatar)
            {
                if (!Avatar.IsReady) return; // Replay the latest requested pose when the appearance arrives.
                if (attack)
                {
                    Avatar.CancelEmote();
                    var animation = Avatar.PlayerAnimation;
                    string attackClip = WorldWeaponCatalog.AttackClip(WorldWeaponCatalog.AnimationEquipType(Entity.Character));
                    if (animation && animation.Play(attackClip, true))
                    {
                        attackUntil = Time.time + animation.Duration(attackClip);
                        PresentPlayerMovement();
                    }
                    return;
                }
                if (Avatar.PersonalVehicleId == 0 && clip is "stand1" or "run" or "jumpstart")
                {
                    if (Avatar.HasActiveEmote && clip == "stand1") return;
                    Avatar.CancelEmote();
                    Avatar.UpdateTravel(clip, PlayerLocomotionPrefix);
                    return;
                }
                Avatar.PlayLocomotion(clip, attack);
                return;
            }
            if (!LegacyAnimation) return;
            var candidates = clip == "attack1" ? new[] { "melee1", "attack1" } : clip == "hit" ? new[] { "wound", "hit" } : new[] { clip };
            foreach (var name in candidates) if (LegacyAnimation[name]) { LegacyAnimation.CrossFade(name, .15f); break; }
        }

        float attackUntil;

        string PlayerLocomotionPrefix => Avatar.WeaponHolstered ? "" :
            WorldWeaponCatalog.AnimationPrefix(WorldWeaponCatalog.AnimationEquipType(Entity.Character));

        internal void PresentWeaponPose()
        {
            // A stationary peer can holster or draw without sending another MOVE.
            if (!Avatar || Avatar.WeaponHolstered == Entity.Pose.Holstered) return;
            Avatar.SetWeaponHolstered(Entity.Pose.Holstered);
            if (!Avatar.IsReady || Avatar.HasActiveEmote || Avatar.HasTransportPose) return;
            if (Avatar.WeaponHolstered && attackUntil > 0)
            {
                attackUntil = 0;
                var animation = Avatar.PlayerAnimation;
                if (animation) animation.CancelUpperMotion();
            }
            PresentPlayerMovement();
        }

        internal void FinishPlayerAttack(float now)
        {
            if (attackUntil == 0 || now < attackUntil) return;
            attackUntil = 0;
            if (Avatar && !Avatar.HasActiveEmote) PresentPlayerMovement();
        }

        internal void PresentPlayerMovement()
        {
            if (!Avatar || !Avatar.IsReady || Entity.Hp <= 0) return;
            if (Avatar.HasActiveEmote && !Entity.Jumping && Entity.Speed == 0 && Entity.MoveDirection == 0 &&
                Entity.RideState == 0 && !WantsComputer && Avatar.PersonalVehicleId == 0) return;
            if (Avatar.CancelEmote()) LastClip = null;
            if (Entity.RideState != 0)
            {
                LastClip = "mount1";
                return;
            }
            Avatar.SetZiplinePresentation(Entity.Ziplining);
            Avatar.SetLauncherPresentation(Entity.LauncherFlight);
            if (Entity.Ziplining || Entity.LauncherFlight)
            {
                // The pose is owned by the attachment until dismount. A return to
                // the same pre-flight gait must still request that state again.
                LastClip = null;
                return;
            }
            if (NativeBuffPresentation.OverridesLocomotion(Entity.ConditionFlags, Avatar.HasTransportPose)) return;
            if (WantsComputer)
            {
                Animate("inven");
                return;
            }
            if (Entity.SlopeId != 0)
            {
                Animate("slide");
                return;
            }
            // JUMP is streamed throughout flight. Trigger takeoff once, then let
            // the same graph as the local motor select flight and landing.
            bool launch = Entity.Jumping && LastClip != "jumpstart";
            var input = WorldCoordinates.MovementAxes(Entity.MoveDirection);
            if (input == Vector2.zero && Avatar.PersonalVehicleId == 0 && !Entity.Jumping && Entity.Speed > 0)
                input = Vector2.up;
            // MOVE carries speed in cm/s but no gait flag. Use the same crossover
            // as the local motor, including its lower top speed when backing up.
            bool ready = !Avatar.WeaponHolstered && (Entity.InCombat || Time.time < attackUntil);
            bool walking = Avatar.PersonalVehicleId == 0 && !Entity.Jumping && Entity.Speed > 0 &&
                Entity.Speed <= Mathf.RoundToInt(NativePlayerMotor.WalkRunCrossover(input.y) * 100);
            LastClip = Entity.Jumping ? "jumpstart" : walking && !ready ? "walk" : input.y < 0 ? "runback" : input == Vector2.zero ? "stand1" : "run";
            if (Avatar.PersonalVehicleId > 0)
                Avatar.UpdateVehicleTravel(input.x, input.y, !Entity.Jumping, launch, 1);
            else
            {
                var animation = Avatar.PlayerAnimation;
                if (animation)
                    animation.UpdateLocomotion(input.x, input.y, !Entity.Jumping, launch,
                        PlayerLocomotionPrefix, ready, 1, walking: walking);
            }
        }

        internal void PresentPlayerHealth(int previousHp)
        {
            if (!Avatar || !Avatar.IsReady || Entity.Hp == previousHp) return;
            if (Entity.Hp <= 0)
            {
                LastClip = "death";
                Avatar.SetZiplinePresentation(false);
                Avatar.SetLauncherPresentation(false);
                Avatar.SetPersonalVehicle(0);
                Avatar.PlayDeath();
            }
            else if (previousHp <= 0)
                Animate(Entity.Speed > 0 ? "run" : "stand1");
            else if (Entity.Hp < previousHp && !Entity.Ziplining && !Entity.LauncherFlight && Avatar.PersonalVehicleId == 0)
            {
                var animation = Avatar.PlayerAnimation;
                if (animation) animation.Play(NativePlayerAnimator.DamageClip, true);
            }
        }

        NpcMotion NpcCondition => Entity.Hp <= 0 ? NpcMotion.Death
            : (Entity.ConditionFlags & (1 << 10)) != 0 ? NpcMotion.Sleep
            : (Entity.ConditionFlags & (1 << 9)) != 0 ? NpcMotion.Stun : NpcMotion.Unset;

        // A model may contain disabled rigs for alternate appearances. Their controllers
        // cannot accept parameters or report a motion state until the rig becomes active.
        internal static bool CanAnimate(NativeNpcAnimator rig)
        {
            if (!rig) return false;
            var animator = rig.Animator;
            return animator.isActiveAndEnabled && animator.runtimeAnimatorController;
        }

        bool NpcModelReady => Avatar ? Avatar.IsReady : CanAnimate(NpcAnimator);

        internal bool HoldNpcMovement => IsNpc && (Entity.Hp <= 0 || CanAnimate(NpcAnimator) &&
            (NpcAnimator.HoldsWorldMovement || readyAfterOverlay && escortReadyUntil > 0 && NpcAnimator.ActionPlaying(NativeNpcAnimator.AttackLayer)));

        internal void RefreshNpcAnimation(float now)
        {
            if (Entity.Hp <= 0)
            {
                escortPath?.Clear();
                Destination = transform.position;
                Speed = NpcMovingUntil = 0;
            }
            if (!NpcModelReady) return;
            var desired = NpcCondition;
            if (desired != NpcMotion.Unset)
            {
                readyAfterOverlay = false;
                escortReadyUntil = 0;
                spellMotion = null;
            }
            if (desired == NpcMotion.Unset)
            {
                if (spellMotion != null && AdvanceSpell(now)) return;
                if ((npcMotion is NpcMotion.Attack or NpcMotion.Hit) &&
                    (NpcAnimator ? !NpcAnimator.ReachedEnd : now < npcActionUntil)) return;
                bool overlays = readyAfterOverlay && NpcAnimator &&
                    (NpcAnimator.ActionPlaying(NativeNpcAnimator.AttackLayer) || NpcAnimator.ActionPlaying(NativeNpcAnimator.WoundLayer));
                if (Speed > 0 && !HoldNpcMovement && (HasPath || now < NpcMovingUntil))
                    desired = NpcRunning ? NpcMotion.Run : NpcMotion.Walk;
                else if (overlays)
                {
                    if (npcMotion == NpcMotion.Ready || npcMotion == NpcMotion.Idle && !IsEscorting) return;
                    desired = NpcMotion.Ready;
                }
                else if (escortReadyUntil > 0)
                {
                    // A companion has no combat-end packet. Keep its guard between
                    // swings, then let it rest even if released during the last hit.
                    desired = IsEscorting && now < escortReadyUntil ? NpcMotion.Ready : NpcMotion.Idle;
                    if (desired == NpcMotion.Idle) escortReadyUntil = 0;
                }
                else
                    desired = readyAfterOverlay || npcMotion is NpcMotion.Attack or NpcMotion.Hit or NpcMotion.Ready ? NpcMotion.Ready : NpcMotion.Idle;
                if (!overlays) readyAfterOverlay = false;
            }
            if (npcMotion == desired)
            {
                if (desired == NpcMotion.Idle && Avatar)
                {
                    float age = now - humanIdleStarted;
                    if (humanIdleSoundPending && age >= .25f)
                    {
                        humanIdleSoundPending = false;
                        if (!humanWorld) humanWorld = GetComponentInParent<NetworkWorldController>();
                        // Retrobution plays HNPC animation events as effects, even for localized voice clips.
                        if (humanWorld && humanWorld.Player)
                            Avatar.PlayNpcIdleSounds(humanIdle, (string)humanWorld.Preferences["voice_locale"],
                                FFOne.UI.FrontendController.AudioGain(humanWorld.Preferences, "effects"),
                                (humanWorld.Player.position - transform.position).sqrMagnitude <= 100);
                    }
                    if (humanIdleDuration > 0 && age >= humanIdleDuration)
                        PlayNpcMotion(desired, false, out _);
                }
                else if (desired == NpcMotion.Idle && NpcAnimator && NpcAnimator.CurrentMotion &&
                    NpcAnimator.CurrentMotion.isLooping && NpcAnimator.CurrentMotion.length > 0)
                {
                    int completed = Mathf.FloorToInt(NpcAnimator.MotionTime / NpcAnimator.CurrentMotion.length);
                    if (completed > idleCycles)
                    {
                        idleCycles = completed;
                        PlayNpcMotion(desired, false, out _);
                    }
                }
                return;
            }
            PlayNpcMotion(desired, npcMotion == NpcMotion.Unset, out _);
            npcMotion = desired;
        }

        internal bool FaceNpcTarget(Vector3 point)
        {
            if (Entity.Hidden || NpcCondition != NpcMotion.Unset) return false;
            var direction = point - transform.position;
            direction.y = 0;
            if (direction.sqrMagnitude <= .001f) return false;
            transform.rotation = Quaternion.LookRotation(direction);
            return true;
        }

        internal void PlayNpcAction(bool attack, float now)
        {
            if (!NpcModelReady || NpcCondition != NpcMotion.Unset) return;
            if (NpcAnimator && !attack && NpcAnimator.ActionPlaying(NativeNpcAnimator.WoundLayer)) return;
            // A companion and its opponent can hit on the same tick. A full-body
            // wound must not swallow the companion's actual counterattack.
            if (IsEscorting && !attack && HoldNpcMovement && !NpcAnimator.HasOverlay("wound")) return;
            if (!IsEscorting && attack && npcMotion == NpcMotion.Hit && (!NpcAnimator || !NpcAnimator.HasOverlay("melee1"))
                && (NpcAnimator ? !NpcAnimator.ReachedEnd : now < npcActionUntil))
                return;
            var action = attack ? NpcMotion.Attack : NpcMotion.Hit;
            if (!PlayNpcMotion(action, true, out float duration)) return;
            escortReadyUntil = IsEscorting ? now + Definition.AttackDelay + .25f : 0;
            if (NpcAnimator && NpcAnimator.HasOverlay(NpcAnimator.CurrentClip))
            {
                readyAfterOverlay = true;
                return;
            }
            npcMotion = action;
            npcActionUntil = now + duration;
        }

        internal void SetNpcSpell(uint packet, int skill)
        {
            if (Entity.Hp <= 0) return;
            var previous = spellMotion;
            spellPreparation = packet is 0x31000020 or 0x31000023;
            spellMotion = packet switch
            {
                0x31000020 => Definition?.EruptionSkill == skill && WorldSkillCatalog.Load().Find(skill) is { Type: not 23 }
                    ? "megatak_readyspell" : "readyspell",
                0x31000023 => "corruptak_readyspell",
                ProtocolNpcSkill.Corruption => "corruptak",
                ProtocolNpcSkill.Hit => SkillMotion(skill),
                _ => null
            };
            if (spellMotion == null && previous == null) return;
            spellStarted = readyAfterOverlay = false;
            npcMotion = NpcMotion.Unset;
            RefreshNpcAnimation(Time.time);
        }

        string SkillMotion(int skill)
        {
            if (skill <= 0 || Definition == null) return null;
            foreach (var slot in Definition.SkillMotions)
                if (slot.Id == skill) return slot.Motion is >= 0 and <= 3 ? "skill" + slot.Motion : null;
            return null;
        }

        bool AdvanceSpell(float now)
        {
            if (spellStarted && now < spellUntil) return true;
            if (spellStarted && !spellPreparation) { spellMotion = null; return false; }
            bool played;
            if (NpcAnimator)
            {
                // Most recovered prepare clips are authored as once. Repeat them until hit/cancel.
                played = spellPreparation && NpcAnimator.Play(spellMotion, true, restart: true)
                    || NpcAnimator.Play(spellMotion, false, restart: true)
                    || spellPreparation && NpcAnimator.Play("ready", true);
                if (played) spellUntil = spellPreparation && NpcAnimator.CurrentMotion.isLooping
                    ? float.PositiveInfinity : now + Mathf.Max(.01f, NpcAnimator.CurrentMotion.length);
            }
            else
            {
                var animator = Avatar.PlayerAnimation;
                string supported = animator && animator.Supports(spellMotion) ? spellMotion : spellPreparation ? "ready" : null;
                played = supported != null && animator && animator.Supports(supported) && Avatar.PlayLocomotion(supported, true);
                if (played) spellUntil = now + Mathf.Max(.01f, animator.Duration(supported));
            }
            if (!played) spellMotion = null;
            spellStarted = played;
            return played;
        }

        internal static string SelectHumanIdle(string[] choices, int roll, string previous, string weaponIdle = null)
        {
            if (choices == null) return weaponIdle ?? NativeNpcAnimator.SelectStand(roll, previous);
            int index = roll < 34 ? 0 : roll < 67 ? 1 : 2;
            string clip = index != 0 && choices[index] == previous ? choices[0] : choices[index];
            // The stand table can mix unarmed gestures with guard poses. Keep
            // both hands on the weapon, including the authored launcher variants.
            if (weaponIdle != null)
                return weaponIdle == "rocketstand1" && clip is "rocketstand3" or "rocketstand4" ? clip : weaponIdle;
            // Some HNPC stand tables include travel clips. Only a path can
            // request those poses, even when the first choice is also "run".
            return clip is "run" or "walk" ? "stand1" : clip;
        }

        bool PlayNpcMotion(NpcMotion motion, bool restart, out float duration)
        {
            duration = 0;
            var (clip, alternative, loop) = motion switch
            {
                NpcMotion.Walk => ("walk", "run", true),
                NpcMotion.Run => ("run", "walk", true),
                NpcMotion.Ready => ("ready", "stand1", true),
                NpcMotion.Attack => ("melee1", "attack1", false),
                NpcMotion.Hit => ("wound", "hit", false),
                NpcMotion.Stun => ("stun", "stand1", true),
                NpcMotion.Sleep => ("sleep", "stand1", true),
                NpcMotion.Death => ("death", "die", false),
                _ => ("stand1", "nif-default", true)
            };
            if (Avatar)
            {
                var animator = Avatar.PlayerAnimation;
                if (!animator) return false;
                if (motion == NpcMotion.Idle)
                {
                    string weaponIdle = Avatar.HnpcWeaponIdle;
                    clip = SelectHumanIdle(Definition?.IdleClips, UnityEngine.Random.Range(0, 100), humanIdle, weaponIdle);
                    if (!animator.Supports(clip)) clip = weaponIdle ?? "stand1";
                    humanIdle = clip;
                    humanIdleStarted = Time.time;
                    humanIdleDuration = animator.Duration(clip);
                    humanIdleSoundPending = weaponIdle == null;
                    // Guard clips loop in the controller. Reissuing RestartMotion
                    // here loses the fraction of the frame past the loop boundary.
                    return Avatar.PlayLocomotion(clip, weaponIdle == null);
                }
                humanIdle = null;
                humanIdleSoundPending = false;
                if (motion == NpcMotion.Attack) clip = WorldWeaponCatalog.AttackClip(0);
                if (motion == NpcMotion.Ready && Avatar.HnpcWeaponIdle != null) clip = Avatar.HnpcWeaponIdle;
                if (!animator.Supports(clip)) clip = alternative;
                duration = animator.Duration(clip);
                return Avatar.PlayLocomotion(clip, restart);
            }
            if (motion == NpcMotion.Idle)
            {
                string previous = NpcAnimator.CurrentClip;
                if (!NpcAnimator.PlayWorldIdle(UnityEngine.Random.Range(0, 100), restart)) return false;
                if (NpcAnimator.CurrentClip != previous || restart)
                {
                    idleCycles = 0;
                    if (Hostile && NpcAnimator.CurrentClip == "stand4" && !Entity.Hidden)
                        NativeCombatEffect.PresentIdleSplash(transform.parent, transform, Definition.Radius, Definition.Height, null);
                }
                return true;
            }
            if (motion is NpcMotion.Attack or NpcMotion.Hit)
            {
                if (motion == NpcMotion.Attack && UnityEngine.Random.Range(0, 2) == 1 && NpcAnimator.PlayWorldAction("melee2")) return true;
                return NpcAnimator.PlayWorldAction(clip) || NpcAnimator.PlayWorldAction(alternative);
            }
            if (motion is NpcMotion.Stun or NpcMotion.Sleep)
            {
                if (NpcAnimator.Play(clip, true, restart: restart)) return true;
                NpcAnimator.ClearWorldActions();
                return NpcAnimator.PlayWorldIdle(0, restart);
            }
            if (NpcAnimator.Play(clip, loop, restart: restart, speed: PlaybackSpeed(clip)) ||
                NpcAnimator.Play(alternative, loop, restart: restart, speed: PlaybackSpeed(alternative))) return true;
            return motion is NpcMotion.Walk or NpcMotion.Run or NpcMotion.Ready &&
                NpcAnimator.PlayWorldIdle(0, restart);
        }

        float PlaybackSpeed(string clip) => clip switch
        {
            "walk" => Definition?.WalkAnimationSpeed ?? 1,
            "run" => Definition?.RunAnimationSpeed ?? 1,
            _ => 1
        };
    }

    /// <summary>Owns the active shard's visual actors and their asynchronous asset handles.</summary>
    [DefaultExecutionOrder(-100)]
    public sealed partial class NetworkWorldEntities : MonoBehaviour
    {
        readonly Dictionary<(WorldEntityKind, int), NetworkEntityView> views = new();
        readonly List<(NetworkEntityView Passenger, NetworkEntityView Platform)> passengers = new();
        public WorldEntitySession Session { get; private set; }
        public int VisibleCount => views.Count;
        public IEnumerable<NetworkEntityView> Actors => views.Values;
        internal NetworkEntityView NearestLookNpc(Transform player, int talkNpc)
        {
            var search = new NativeAvatarPreview.NpcLookSearch(player);
            NetworkEntityView nearest = null;
            foreach (var actor in views.Values)
            {
                if (!actor || !actor.isActiveAndEnabled || !actor.IsNpc || actor.Entity.Scenery || actor.Entity.Hp <= 0 ||
                    actor.Definition is not { Team: 1, AmbientOnly: false } || actor.LoadingModel) continue;
                if ((actor.Entity.Hidden || actor.Definition.HiddenMarker) &&
                    (talkNpc <= 0 || actor.Entity.NpcType != talkNpc || !actor.CanInteract)) continue;
                if (search.Consider(actor.transform.position)) nearest = actor;
            }
            return nearest;
        }

        internal bool ModelsPending
        {
            get
            {
                foreach (var view in views.Values)
                    if (view && view.isActiveAndEnabled && (view.LoadingModel || view.Nano && view.Nano.ModelPending)) return true;
                return false;
            }
        }

        internal float MobFootstepGain(NetworkEntityView source)
        {
            if (!source || !source.Hostile) return 1;
            // 0104 sends no pack ID. Roaming trios span up to 8 m and can play
            // identical samples in sync. Share one step's gain across the formation.
            const float radius = 9;
            Vector3 position = source.transform.position;
            int walkers = 1;
            foreach (var actor in views.Values)
            {
                if (!actor || !actor.isActiveAndEnabled || !actor.Hostile || actor == source || actor.Entity is not { Hidden: false, Hp: > 0 }) continue;
                var rig = actor.NpcAnimator;
                if (!rig || !rig.isActiveAndEnabled || rig.CurrentClip is not ("walk" or "run")) continue;
                if ((actor.transform.position - position).sqrMagnitude > radius * radius) continue;
                if (++walkers == 3) break;
            }
            return 1f / walkers;
        }

        internal WeaponSelection SelectEnemies(NetworkEntityView primary, WeaponTargetCone cone, int limit)
        {
            if (!primary || !primary.TryWeaponDistance(cone, out _)) return default;
            var selection = new WeaponSelection(primary);
            if (limit < 2) return selection;
            foreach (var actor in views.Values)
            {
                if (!actor || actor == primary || !actor.TryWeaponDistance(cone, out var distance)) continue;
                selection.ConsiderExtra(actor, distance, limit);
            }
            return selection;
        }

        internal NetworkEntityView FindActor(WorldEntityKind kind, int id) =>
            views.TryGetValue((kind, id), out var actor) && actor ? actor : null;
        internal NetworkEntityView FindNpc(int id) => FindActor(WorldEntityKind.Npc, id);
        bool TryActiveActor(WorldEntityKind kind, int id, out NetworkEntityView actor) =>
            views.TryGetValue((kind, id), out actor) && actor && actor.isActiveAndEnabled;
        readonly List<string> contentFailures = new();
        public IReadOnlyList<string> ContentFailures => contentFailures.AsReadOnly();
        public event Action<string> ContentError;
        WorldNpcCatalog catalog;
        NetworkWorldController world;
        readonly FusionMatterDrops drops = new();
        bool retainingWarpActors;
        int selectedRecallPoint;
        public int SelectedRecallPointId => selectedRecallPoint;
        void SelectRecallPoint(int npcId)
        {
            selectedRecallPoint = npcId;
            foreach (var actor in views.Values)
                if (actor && actor.isActiveAndEnabled && actor.TryGetComponent<RecallPointPresentation>(out var recall))
                    recall.SetSelected(actor.Entity.Id == selectedRecallPoint);
        }

        public void Begin(int playerId, IReadOnlyList<ProtocolFrame> prelude)
        {
            selectedRecallPoint = 0;
            world = GetComponentInParent<NetworkWorldController>();
            Session = new WorldEntitySession(playerId); catalog = WorldNpcCatalog.Load(); Session.Changed += Changed;
            if (prelude != null) foreach (var frame in prelude) Receive(frame);
        }
        public void Receive(ProtocolFrame frame)
        {
            if (Session == null) return;
            ProtocolProjectiles.TryDecode(frame, out var projectile);
            if (world && world.PhotoMode)
            {
                if (frame.PacketType == ProtocolTravel.WarpOk || projectile is { Own: true, Phase: ProjectilePhase.Fire })
                    world.ExitDetachedCamera();
                else
                {
                    // Keep the shard state current without starting transient effects.
                    ApplyEntityState(frame);
                    world.RecordPhotoEffects(frame, projectile);
                    return;
                }
            }
            if (world)
            {
                if (frame.PacketType == 0x31000023) world.ReceiveCorruptionReady(frame.Payload);
                if (frame.PacketType is 0x31000020 or ProtocolNpcSkill.Hit or 0x31000025)
                    world.ReceiveEruption(frame);
                if (projectile != null) world.ReceiveProjectile(projectile);
            }
            // The original ReceivePacket stores REP_REGIST_RXCOM's first word in
            // iRXCom, despite the historic wire field being named iMapNum.
            if (ProtocolRecall.TryDecode(frame, out var recall) && !recall.Failed)
                SelectRecallPoint(recall.NpcId);
            if (frame.PacketType == ProtocolTravel.WarpOk)
            {
                ProtocolTravel.TryDecode(frame, out _);
                // A group passenger has no outgoing request. Its exits follow WarpOk.
                RetainWarpActors(true);
                drops.Clear();
                if (world)
                {
                    world.ClearProjectiles();
                    world.ClearEruptions();
                }
                SelectRecallPoint(0);
            }
            if (frame.PacketType is 0x31000020 or 0x31000023 or 0x31000025)
            {
                bool cancel = frame.PacketType == 0x31000025;
                Protocol0104.RequireSize(frame.Payload, cancel ? 4 : 20);
                if (TryActiveActor(WorldEntityKind.Npc, Protocol0104.Read32(frame.Payload, 0), out var casterView))
                {
                    // The windup fixes a point in the world, even if the victim dodges.
                    if (!cancel)
                        casterView.FaceNpcTarget(WorldCoordinates.FromServer(Protocol0104.Read32(frame.Payload, 8),
                            Protocol0104.Read32(frame.Payload, 12), Protocol0104.Read32(frame.Payload, 16)));
                    casterView.SetNpcSpell(frame.PacketType, cancel ? 0 : Protocol0104.Read16(frame.Payload, 4));
                }
            }
            // Resolve the caster and queue the final motion before the same packet
            // can exhaust the Nano. Session.Apply publishes the post-hit state.
            if (ProtocolNpcSkill.TryDecode(frame, out var npcEffects))
            {
                var controller = world;
                int npc = Protocol0104.Read32(frame.Payload, 0);
                bool corruption = frame.PacketType == ProtocolNpcSkill.Corruption;
                if (TryActiveActor(WorldEntityKind.Npc, npc, out var casterView))
                    casterView.SetNpcSpell(frame.PacketType, Protocol0104.Read16(frame.Payload, 4));
                if (corruption)
                {
                    if (controller) controller.CancelEruption(npc);
                    foreach (var effect in npcEffects)
                        if (effect.Kind == WorldEntityKind.Player && effect.NanoId is int nanoId &&
                            effect.Corruption != CorruptionOutcome.None)
                        {
                            WorldNanoCompanion companion;
                            if (effect.Id == Session.LocalPlayerId)
                                companion = controller ? controller.LocalNano : null;
                            else
                            {
                                companion = TryActiveActor(WorldEntityKind.Player, effect.Id, out var player) ? player.Nano : null;
                            }
                            if (companion) companion.ShowCorruption(nanoId, effect.Corruption);
                        }
                }
                if (controller)
                    controller.PresentSkill(Protocol0104.Read16(frame.Payload, 4), WorldEntityKind.Npc, npc,
                        npcEffects, corruption ? Protocol0104.Read16(frame.Payload, 6) : 0);
            }
            if (frame.PacketType == ProtocolBuff.Tick && ProtocolBuff.TryEffects(frame, out var ticks) &&
                Protocol0104.Read16(frame.Payload, 8) == 24 && world)
                world.PresentHealingTick(ticks);
            if (ProtocolNanoSkill.TryDecode(frame, out var skill))
            {
                // A corruption counter reports Damage under the equipped skill's ID.
                // It has its own reaction and must not fire the equipped power.
                bool local = skill.CasterId == Session.LocalPlayerId;
                if (local == (frame.PacketType == ProtocolNanoSkill.Success) &&
                    WorldSkillCatalog.Load().Find(skill.SkillId)?.Type == skill.Type)
                {
                    if (!local && TryActiveActor(WorldEntityKind.Player, skill.CasterId, out var caster) && caster.Nano)
                        caster.Nano.ShowSkill(skill.NanoId, skill.SkillId);
                    if (world) world.PresentSkill(skill.SkillId, WorldEntityKind.Player, skill.CasterId, skill.Effects);
                }
            }
            var combat = ApplyEntityState(frame);
            if (frame.PacketType == ProtocolGameplay.NanoActiveBroadcast && Protocol0104.Read32(frame.Payload, 16) != 0 &&
                TryActiveActor(WorldEntityKind.Player, Protocol0104.Read32(frame.Payload, 0), out var activeOwner) && activeOwner.Nano)
                activeOwner.Nano.ShowSkill(activeOwner.Entity.NanoId, activeOwner.Entity.NanoSkill);
            if (combat != null)
            {
                if (TryActiveActor(combat.AttackerKind, combat.AttackerId, out var attacker))
                {
                    if (attacker.IsNpc)
                    {
                        // Attacking from rest need not produce a new path or heading packet.
                        foreach (var hit in combat.Hits)
                        {
                            var target = CombatTarget(hit, out _);
                            if (target && attacker.FaceNpcTarget(target.position)) break;
                        }
                        attacker.PlayNpcAction(true, Time.time);
                        if (world && world.View && !attacker.Entity.Hidden && attacker.Entity.Hp > 0 &&
                            attacker.Definition is { Effect: > 0 } npc && WorldWeaponCatalog.Load().Bullet(npc.Effect) is { } bullet)
                        {
                            bool flash = true;
                            foreach (var hit in combat.Hits)
                            {
                                var target = CombatTarget(hit, out var victim);
                                if (!target) continue;
                                attacker.StartCoroutine(PresentNpcAttack(attacker, target, CombatTargetHeight(victim), bullet, flash));
                                flash = false;
                            }
                        }
                    }
                    // Projectile launches already played their own animation and sound on FIRE.
                    else if (projectile == null && attacker.Entity.Hp > 0 && !attacker.Entity.Hidden)
                        PresentPeerAttack(attacker, combat.Hits);
                }
            }
        }

        CombatUpdate ApplyEntityState(ProtocolFrame frame)
        {
            Session.Apply(frame);
            if (!ProtocolGameplay.TryCombat(frame, out var combat)) return null;
            foreach (var hit in combat.Hits) Session.SetHealth(hit.Kind, hit.Id, hit.Hp);
            return combat;
        }

        static float CombatTargetHeight(NetworkEntityView view) =>
            view && view.Definition != null ? view.Definition.Height * .5f : .8f;

        Transform CombatTarget(CombatHit hit, out NetworkEntityView view)
        {
            // Player and NPC IDs overlap. A lethal hit still has a valid target.
            bool local = hit.Kind == WorldEntityKind.Player && hit.Id == Session.LocalPlayerId;
            view = local ? null : FindActor(hit.Kind, hit.Id);
            if (local && !world) return null;
            if (!local && (!view || !view.isActiveAndEnabled || view.Entity.Hidden)) return null;
            var target = local ? world.Player : view.transform;
            return target && target.gameObject.activeInHierarchy ? target : null;
        }

        IEnumerator PresentNpcAttack(NetworkEntityView attacker, Transform target, float targetHeight,
            WorldBulletDefinition bullet, bool flash)
        {
            if (bullet.NpcWindUp > 0) yield return new WaitForSeconds(bullet.NpcWindUp);
            if (!this || !isActiveAndEnabled || !world || !world.View || !attacker || !attacker.isActiveAndEnabled ||
                attacker.Entity.Hidden || attacker.Entity.Hp <= 0 ||
                !target || !target.gameObject.activeInHierarchy) yield break;
            try
            {
                NativeCombatEffect.PresentNpcAttack(transform, attacker.transform, attacker.Definition.Height,
                    target, targetHeight, bullet, world.View, UI.FrontendController.AudioGain(world.Preferences, "effects") *
                    NativeNpcAnimator.SoundGain(attacker.Hostile, 1), flash);
            }
            catch (Exception error) { ContentFailure("NPC attack " + bullet.Id + ": " + error.Message); }
        }

        void PresentPeerAttack(NetworkEntityView attacker, IReadOnlyList<CombatHit> hits)
        {
            attacker.Animate("attack1");
            var equipment = attacker.Entity.Character?.Equipment;
            if (!world || !attacker.Avatar || !attacker.Avatar.IsReady || equipment is not { Length: > 0 }) return;
            var weapon = WorldWeaponCatalog.Load().Find(equipment[0].ItemId);
            if (weapon == null || weapon.Projectile) return;
            try
            {
                // A normal attack broadcast has no battery field for a remote player.
                float gain = UI.FrontendController.AudioGain(world.Preferences, "effects");
                var origin = attacker.transform.position + Vector3.up * .8f;
                NativeCombatEffect.QueueAttackSound(attacker.Avatar, transform, weapon, false, origin, gain,
                    local: false, listener: world.Player);
                var bullet = weapon.Bullet(false);
                if (bullet == null || !world.View) return;
                var muzzle = attacker.Avatar.FindWeaponLink(bullet.FireLink);
                if (hits.Count == 0)
                {
                    // PC_ATTACK_NPCs has no aim point on a miss. Use the replicated heading.
                    NativeCombatEffect.PresentShot(attacker.Avatar, transform, bullet, muzzle, origin,
                        null, origin + attacker.transform.forward * weapon.Range, world.View, gain, hit: false, flash: true);
                    return;
                }
                bool flash = true;
                foreach (var hit in hits)
                {
                    var target = CombatTarget(hit, out var view);
                    if (!target) continue;
                    var contact = target.position + Vector3.up * CombatTargetHeight(view);
                    NativeCombatEffect.PresentShot(attacker.Avatar, transform, bullet, muzzle, origin,
                        target, contact, world.View, gain, hit: true, flash: flash);
                    flash = false;
                }
            }
            catch (Exception error) { ContentFailure("Remote weapon presentation " + weapon.Id + ": " + error.Message); }
        }

        internal void ReceiveFusionMatter(int npcType)
        {
            if (npcType > 0) MatchDrop(npcType, null);
        }

        void MatchDrop(int npcType, Vector3? position)
        {
            if (world && drops.Match(npcType, position, Time.unscaledTime, out var source))
                world.PresentFusionMatter(source);
        }

        internal void RetainWarpActors(bool retain)
        {
            if (retainingWarpActors == retain) return;
            retainingWarpActors = retain;
            if (retain) return;
            // The shard removes the initiator from its visibility grid before WarpOk.
            // Session still processes every exit immediately. On refusal, only retire
            // actors that actually left, including any that went out of range.
            foreach (var view in new List<NetworkEntityView>(views.Values))
                if (!Session.TryGet(view.Entity.Kind, view.Entity.Id, out _))
                    RemoveView(view.Entity, fade: false);
        }

        internal void ClearWarpSource()
        {
            Session.Clear();
            RetainWarpActors(false);
        }

        // Scene teardown can destroy an actor before the shard reports its departure.
        // Leave the session intact and never release a replacement with the same ID.
        internal void ForgetView(NetworkEntityView view)
        {
            var key = (view.Entity.Kind, view.Entity.Id);
            if (!views.TryGetValue(key, out var current) || current != view) return;
            views.Remove(key);
        }

        void RemoveView(WorldEntity entity, bool fade)
        {
            var key = (entity.Kind, entity.Id);
            if (entity.Kind == WorldEntityKind.Npc && world) world.CancelEruption(entity.Id);
            if (!views.Remove(key, out var old) || !old) return;
            old.Detach();
            if (old.Avatar)
            {
                old.Avatar.ClearComputer();
                old.Avatar.MotionVoiceSettings = null;
                old.Avatar.MotionSound = null;
                var animation = old.Avatar.PlayerAnimation;
                if (animation) animation.CancelUpperMotion();
            }
            if (fade && entity.Kind == WorldEntityKind.Player && old.isActiveAndEnabled && old.Avatar && old.Avatar.IsReady && !old.Entity.Hidden)
            {
                old.GetComponent<CapsuleCollider>().enabled = false;
                if (old.Nano) old.Nano.Clear();
                old.FadeModel(false);
            }
            else
            {
                old.gameObject.SetActive(false);
                CoreUtils.Destroy(old.gameObject);
            }
        }

        void Changed(WorldUpdate update)
        {
            if (world && world.PhotoMode)
            {
                RememberChange(update);
                return;
            }
            var entity = update.Entity; var key = (entity.Kind, entity.Id);
            if (update.Kind == WorldUpdateKind.Leave)
            {
                if (!retainingWarpActors) RemoveView(entity, fade: true);
                return;
            }
            if (update.Kind == WorldUpdateKind.Enter)
            {
                if (views.TryGetValue(key, out var old) && old)
                {
                    old.Detach();
                    old.gameObject.SetActive(false);
                    CoreUtils.Destroy(old.gameObject);
                }
                var go = new GameObject(entity.Kind + " " + entity.Id); go.transform.SetParent(transform, false);
                var view = go.AddComponent<NetworkEntityView>();
                view.Attach(this, entity);
                views[key] = view;
                view.Destination = WorldCoordinates.FromServer(entity.X, entity.Y, entity.Z);
                go.transform.SetPositionAndRotation(view.Destination, entity.Kind == WorldEntityKind.Transportation
                    ? Quaternion.identity : Quaternion.Euler(0, WorldCoordinates.FromServerHeading(entity.Angle), 0));
                if (entity.Kind == WorldEntityKind.Transportation)
                {
                    if (entity.TransportationType == 1) view.RefreshWorldModel();
                    else ContentFailure($"Transportation type {entity.TransportationType}: no accepted model route.");
                    return;
                }
                if (entity.Kind == WorldEntityKind.Player)
                {
                    view.Avatar = go.AddComponent<NativeAvatarPreview>();
                    if (world && !entity.Hidden)
                    {
                        view.Avatar.MotionVoiceSettings = world.MotionVoiceSettings;
                        view.Avatar.MotionSound = world.PlayAnimationSound;
                    }
                    view.Nano = go.AddComponent<WorldNanoCompanion>();
                    view.Nano.Initialize(this, PlayerCamera, true);
                    view.RefreshPlayerModel();
                }
                else
                {
                    view.Definition = catalog.Find(entity.NpcType);
                    if (view.Definition?.HnpcAppearance >= 0)
                        view.Avatar = go.AddComponent<NativeAvatarPreview>();
                    else if (view.Definition?.HiddenMarker != true && string.IsNullOrEmpty(view.Definition?.Model))
                        ContentFailure($"NPC type {entity.NpcType}: accepted model route is missing.");
                    view.RefreshWorldModel();
                }
                if (world) world.ConfigureAvatarPose(view.Avatar, view.Definition);
                var collider = go.AddComponent<CapsuleCollider>();
                collider.isTrigger = true;
                collider.height = Mathf.Max(1, view.Definition?.Height ?? 1.8f); collider.radius = Mathf.Max(.3f, view.Definition?.Radius ?? .45f);
                collider.center = Vector3.up * (collider.height * .5f);
                view.SetContactShadow(world && world.UseContactShadows, this);
                go.AddComponent<NativeBuffPresentation>().SetCondition(entity.ConditionFlags, Camera.main, view.Avatar ? 1 : Mathf.Max(.01f, (view.Definition?.Radius ?? .5f) * 2));
                return;
            }
            if (!views.TryGetValue(key, out var current) || !current) return;
            if (!current.isActiveAndEnabled)
            {
                current.DeferPresentation(update);
                return;
            }
            int previousHp = current.Entity.Hp;
            bool hadComputer = current.WantsComputer;
            bool combatChanged = current.Entity.InCombat != entity.InCombat;
            current.Entity = entity;
            if (update.Kind == WorldUpdateKind.Pose)
            {
                current.Nano.SetSummonedScale(entity.Pose.NanoPercent * .01f);
                current.PresentWeaponPose();
                return;
            }
            if (current.IsNpc && update.Kind is WorldUpdateKind.Settings or WorldUpdateKind.Health)
                current.RefreshBody();
            if (update.Kind == WorldUpdateKind.Riding && current.Avatar && current.Avatar.IsReady)
            {
                current.Avatar.SetSkywayPresentation(entity.RideState != 0);
                current.PresentPlayerMovement();
            }
            if (update.Kind == WorldUpdateKind.Condition) ApplyCondition(current);
            if (update.Kind == WorldUpdateKind.Settings) ApplySettings(current);
            if (current.Nano && current.Avatar && current.Avatar.IsReady && (update.Kind == WorldUpdateKind.Nano || update.Kind == WorldUpdateKind.Settings))
            {
                if (entity.Hidden) current.Nano.Clear();
                else current.Nano.SetNano(entity.NanoId, entity.NanoStamina, update.NanoExhausted, entity.NanoStyleOverride);
            }
            if (update.Kind == WorldUpdateKind.Equipment && update.EquipmentSlot == 0)
            {
                var animation = current.Avatar ? current.Avatar.PlayerAnimation : null;
                if (animation) animation.CancelUpperMotion();
                if (current.Nano && current.Avatar && current.Avatar.IsReady)
                {
                    current.Nano.SetWeapon(entity.Character.Equipment[0].ItemId);
                    // Stance follows the actual weapon even if a combined skin stays the same.
                    if (current.Avatar.PersonalVehicleId == 0 && !current.Avatar.HasActiveEmote)
                        current.PresentPlayerMovement();
                }
            }
            if (entity.Kind == WorldEntityKind.Player &&
                update.Kind is WorldUpdateKind.Equipment or WorldUpdateKind.Appearance or WorldUpdateKind.State)
                current.RefreshPlayerModel();
            if (update.Kind == WorldUpdateKind.Health)
            {
                if (entity.Kind == WorldEntityKind.Npc && previousHp > 0 && entity.Hp <= 0 && !entity.Hidden)
                    MatchDrop(entity.NpcType, current.transform.position);
                if (entity.Kind == WorldEntityKind.Player)
                {
                    current.PresentPlayerHealth(previousHp);
                    if ((previousHp > 0) != (entity.Hp > 0)) current.RefreshPlayerModel();
                    if (world && update.Respawned && !entity.Hidden) world.PlayRemoteRespawn(current.Avatar, current.Destination);
                }
                else if (entity.Hp > 0 && entity.Hp < previousHp) current.PlayNpcAction(false, Time.time);
            }
            if (update.Kind == WorldUpdateKind.Move)
            {
                current.Destination = WorldCoordinates.FromServer(entity.X, entity.Y, entity.Z);
                current.Speed = entity.Speed * .01f;
                if (entity.Kind == WorldEntityKind.Player && entity.RideState == 0)
                {
                    // JUMP carries the launch impulse in iSpeed. Follow the actual
                    // XYZ samples, including the final STOP, within one send interval.
                    float distance = Vector3.Distance(current.transform.position, current.Destination);
                    current.Speed = entity.Jumping && !entity.LauncherFlight ? distance / .1f : Mathf.Max(current.Speed, distance / .1f);
                }
                // SLOPE carries a surface factor rather than the avatar's travel speed.
                if (entity.SlopeId != 0)
                    current.Speed = Mathf.Max(current.Speed, Vector3.Distance(current.transform.position, current.Destination) / .1f);
                if (current.IsNpc) current.RecordNpcWaypoint(Time.time);
                if (update.HasHeading && !current.HoldNpcMovement)
                {
                    var heading = Quaternion.Euler(0, WorldCoordinates.FromServerHeading(entity.Angle), 0);
                    if (entity.Kind == WorldEntityKind.Player) current.DesiredHeading = heading;
                    else current.transform.rotation = heading;
                }
                if (entity.Kind == WorldEntityKind.Player) current.PresentPlayerMovement();
            }
            if (entity.Kind == WorldEntityKind.Player && current.Avatar && current.Avatar.IsReady)
            {
                if (hadComputer || current.WantsComputer)
                    current.Avatar.SetComputerPresentation(current.WantsComputer, PlayerCamera);
                if (hadComputer != current.WantsComputer || combatChanged) current.PresentPlayerMovement();
            }
            if (current.IsNpc) current.RefreshNpcAnimation(Time.time);
        }

        internal void ResumeView(NetworkEntityView current, WorldEntity previous, bool moved, bool hasHeading)
        {
            var entity = current.Entity;
            if (previous.Hidden != entity.Hidden || previous.Scale != entity.Scale) ApplySettings(current);
            if (previous.ConditionFlags != entity.ConditionFlags) ApplyCondition(current);
            if (moved)
            {
                current.Destination = WorldCoordinates.FromServer(entity.X, entity.Y, entity.Z);
                current.Speed = entity.Speed * .01f;
                var delta = current.Destination - current.transform.position;
                delta.y = 0;
                current.SnapToDestination(world ? world.Stream : null);
                if (hasHeading && !current.HoldNpcMovement)
                {
                    current.DesiredHeading = null;
                    current.transform.rotation = Quaternion.Euler(0, WorldCoordinates.FromServerHeading(entity.Angle), 0);
                }
                else if (current.IsNpc && delta.sqrMagnitude > .001f)
                    current.transform.rotation = Quaternion.LookRotation(delta);
            }
            if (current.IsNpc)
            {
                current.RefreshBody();
                current.RefreshNpcAnimation(Time.time);
            }
        }

        static void ApplyCondition(NetworkEntityView current)
        {
            if (current.TryGetComponent<NativeBuffPresentation>(out var buffs))
                buffs.SetCondition(current.Entity.ConditionFlags, Camera.main, current.Avatar ? 1 : Mathf.Max(.01f, (current.Definition?.Radius ?? .5f) * 2));
        }

        void ApplySettings(NetworkEntityView current)
        {
            var entity = current.Entity;
            if (!current.IsNpc && current.Avatar && world)
            {
                current.Avatar.MotionVoiceSettings = entity.Hidden ? null : world.MotionVoiceSettings;
                current.Avatar.MotionSound = entity.Hidden ? null : world.PlayAnimationSound;
                if (entity.Hidden)
                {
                    var animation = current.Avatar.PlayerAnimation;
                    if (animation) animation.CancelUpperMotion();
                }
            }
            current.transform.localScale = Vector3.one * entity.Scale;
            foreach (var renderer in current.GetComponentsInChildren<Renderer>(true)) renderer.enabled = !entity.Hidden;
            if (!entity.Hidden && current.Avatar) current.Avatar.RefreshWeaponVisibility();
            if (current.BossLight) current.BossLight.enabled = !entity.Hidden;
            current.SetContactShadow(world && world.UseContactShadows, this);
        }

        internal async Task LoadHnpcAsync(NetworkEntityView view, CancellationToken token)
        {
            var scope = new ContentAssets.Scope();
            try
            {
                var loading = NativeAvatarPreview.PrepareHnpcAsync(view.Definition.HnpcAppearance, token, scope);
                // Even a fully resident appearance must not assemble inside a burst of interest packets.
                if (loading.IsCompletedSuccessfully) await Awaitable.NextFrameAsync(token);
                var appearance = await loading;
                while (view.IsCurrentModel(token) && (!isActiveAndEnabled || !CanBindModel))
                    await Awaitable.NextFrameAsync(token);
                if (!view.IsCurrentModel(token) || !view.Avatar) return;
                double started = Time.realtimeSinceStartupAsDouble;
                view.Avatar.ApplyHnpc(appearance, ref scope);
                RecordModelWork(started);
                if (!view.Avatar.IsReady) { ContentFailure($"HNPC type {view.Entity.NpcType}: {view.Avatar.LastError}"); return; }
                view.BindNpcRig(world);
                if (view.Entity.Hidden)
                    foreach (var renderer in view.Avatar.GetComponentsInChildren<Renderer>(true)) renderer.enabled = false;
                view.RefreshNpcAnimation(Time.time);
            }
            finally { scope?.Dispose(); }
        }

        // Instantiating a rig or adding a shadow renderer takes the same loader lock
        // as deserializing scenes and NPC prefabs. Count only reads, never their consumers.
        internal bool WaitingForAssets => npcReads != 0 || world && world.Stream && world.Stream.PendingSceneLoads != 0;

        // A district can publish an entire crowd at once. Bound the number of
        // outstanding acquisitions and share the main-thread rig setup cost across frames.
        const int ConcurrentNpcLoads = 8;
        int npcLoads, npcReads, modelSetupFrame;
        double modelSetupSeconds;

        // Player equipment lookup and rig binding compete with the same NPC setup
        // work. Finish a started rig atomically, then defer the next one if needed.
        internal bool ModelBudgetAvailable => !Application.isPlaying || modelSetupFrame != Time.frameCount || modelSetupSeconds < .002;
        internal bool CanBindModel => !WaitingForAssets && ModelBudgetAvailable;

        internal void RecordModelWork(double started)
        {
            if (modelSetupFrame != Time.frameCount)
            {
                modelSetupSeconds = 0;
                modelSetupFrame = Time.frameCount;
            }
            modelSetupSeconds += Time.realtimeSinceStartupAsDouble - started;
        }

        internal async Task LoadPrefabAsync(NetworkEntityView view, CancellationToken token)
        {
            bool slider = view.Entity.Kind == WorldEntityKind.Transportation;
            if (!slider)
            {
                // Once a batch starts binding, finish it before admitting the next reads.
                while (npcLoads >= ConcurrentNpcLoads || npcLoads != npcReads)
                {
                    await Awaitable.NextFrameAsync(token);
                    if (!view.IsCurrentModel(token)) return;
                }
                npcLoads++;
            }
            NativeModelAssets.Request pending = null;
            GameObject model = null;
            try
            {
                pending = NativeModelAssets.LoadAsync(slider ? ProtocolSlider.Model : view.Definition.Model);
                if (!slider) npcReads++;
                try
                {
                    // Resume outside the receive loop even when the prefab is already resident.
                    do
                    {
                        await Awaitable.NextFrameAsync(token);
                        if (!view.IsCurrentModel(token)) return;
                    } while (!pending.isDone);
                }
                finally { if (!slider) npcReads--; }
                while (!isActiveAndEnabled || !slider && !CanBindModel)
                {
                    await Awaitable.NextFrameAsync(token);
                    if (!view.IsCurrentModel(token)) return;
                }
                var prefab = pending.asset as GameObject;
                if (!prefab)
                {
                    ContentFailure(slider ? "Slider model cannot load." :
                        $"NPC type {view.Entity.NpcType}: cannot load {view.Definition.Model}.");
                    return;
                }
                double started = Time.realtimeSinceStartupAsDouble;
                model = Instantiate(prefab, view.transform, false);
                if (slider)
                {
                    if (!BindSliderModel(view, model)) return;
                }
                else
                {
                    BindNpcModel(view, model);
                    RecordModelWork(started);
                }
                // Only a fully bound model keeps the request through the view's lifetime.
                if (!view.IsCurrentModel(token)) return;
                view.PrefabRequest = pending;
                pending = null;
            }
            finally
            {
                if (pending != null && model)
                {
                    model.SetActive(false);
                    CoreUtils.Destroy(model);
                }
                pending?.Dispose();
                if (!slider) npcLoads--;
            }
        }

        void BindNpcModel(NetworkEntityView view, GameObject model)
        {
            var animators = model.GetComponentsInChildren<NativeNpcAnimator>(true);
            foreach (var animator in animators)
            {
                animator.EventWorld = world;
                animator.EventActor = view;
            }
            if (animators.Length > 0)
            {
                view.NpcAnimator = Array.Find(animators, NetworkEntityView.CanAnimate);
                if (!view.NpcAnimator) view.NpcAnimator = animators[0];
            }
            view.BindNpcRig(world, model.transform);
            view.BossLight = WorldNpcSkins.Apply(model, view.Definition, PlayerCamera);
            if (view.BossLight) view.BossLight.enabled = !view.Entity.Hidden;
            if (view.Definition.Type == 1386) view.gameObject.AddComponent<RecallPointPresentation>().Initialize(view.Definition, Camera.main, view.Entity.Id == selectedRecallPoint);
            view.BindNpcRenderers(model.GetComponentsInChildren<Renderer>(true));
            view.RefreshNpcAnimation(Time.time);
        }
        internal void ContentFailure(string message) { contentFailures.Add(message); ContentError?.Invoke(message); }
        void Update()
        {
            if (photoChanges.Count != 0 && world && !world.PhotoMode) ResumePresentation();
            bool moved = false;
            float now = Time.time;
            float deltaTime = Time.deltaTime;
            passengers.Clear();
            int radarId = world ? world.RadarTargetId : 0;
            foreach (var view in views.Values)
            {
                if (!view || !view.isActiveAndEnabled) continue;
                if (view.Hostile)
                    view.ShowRadarMark(radarId != 0 && view.Entity.Id == radarId && view.Entity is { Hidden: false, Hp: > 0 });
                if (view.IsNpc) view.PlaceNpcIcon(world && (world.DetachedCameraActive || world.ConversationNpcId == view.Entity.Id));
                if (world && world.PhotoMode) continue;
                if (view.Entity.Kind == WorldEntityKind.Player)
                {
                    view.FinishPlayerAttack(now);
                    if (view.Entity.RideState != 0) view.DesiredHeading = null;
                    if (view.DesiredHeading is Quaternion heading)
                    {
                        var rootRotation = view.transform.rotation;
                        if (Quaternion.Angle(rootRotation, heading) < .1f)
                        {
                            view.transform.rotation = heading;
                            view.DesiredHeading = null;
                        }
                        else view.transform.rotation = Quaternion.Slerp(rootRotation, heading, 1 - Mathf.Exp(-18 * deltaTime));
                        moved = true;
                    }
                }
                if (view.Entity.Kind == WorldEntityKind.Player && view.Entity.TransportId > 0 &&
                    views.TryGetValue((WorldEntityKind.Transportation, view.Entity.TransportId), out var platform))
                {
                    passengers.Add((view, platform));
                    continue;
                }
                // A held path still accepts new waypoints. Only death discards the path.
                var root = view.transform;
                var position = root.position;
                var next = view.StepPath(position, deltaTime, out var delta);
                if (view.FollowsFloor && view.Entity.Hp > 0 && world && world.Stream &&
                    (delta.sqrMagnitude > 0 || now >= view.NextFloorCheck))
                {
                    // Waypoint altitude is a reference, not a second movement target.
                    // Keep the packet height until the cell's colliders become ready.
                    next.y = view.FloorHeight(world.Stream, next);
                    view.NextFloorCheck = now + .25f;
                }
                if (!next.Equals(position))
                {
                    moved = true;
                    root.position = next;
                }
                if (view.Avatar && view.Avatar.PersonalVehicleId > 0 && !view.WantsComputer &&
                    !view.Entity.Hidden && world && world.Stream)
                {
                    // GotoDir normalizes the transmitted horizontal velocity before applying iSpeed.
                    var (x, y) = view.Entity.HorizontalVelocity;
                    var velocity = new Vector3(x, 0, y).normalized * (view.Entity.Speed * .01f);
                    var normal = view.Entity.Jumping ? Vector3.up : world.Stream.VehicleGroundNormal(next);
                    view.Avatar.UpdateVehicleTilt(normal, velocity, view.Entity.Jumping, deltaTime);
                }
                if (view.IsNpc)
                {
                    delta.y = 0; if (delta.sqrMagnitude > .001f) root.rotation = Quaternion.LookRotation(delta);
                    view.RefreshNpcAnimation(now);
                }
                else if (view.Entity.RideState != 0)
                    root.rotation = NetworkWorldController.SkywayRotation(root.rotation, delta, deltaTime);
            }
            // Interest packets can add a passenger before its platform. Resolve
            // attachments after movement so both use the current frame's pose.
            foreach (var (view, platform) in passengers)
            {
                if (!view || !view.isActiveAndEnabled || !platform || !platform.isActiveAndEnabled) continue;
                var position = platform.transform.TransformPoint(WorldCoordinates.FromServer(view.Entity.LocalX, view.Entity.LocalY, view.Entity.LocalZ));
                if (view.transform.position.Equals(position)) continue;
                view.transform.position = position;
                moved = true;
            }
            // The motor and reticle query these colliders before the next physics step.
            if (moved) Physics.SyncTransforms();
        }
        void OnDestroy()
        {
            if (Session != null) { Session.Changed -= Changed; Session.Clear(); }
            views.Clear();
            passengers.Clear();
        }
    }
}
