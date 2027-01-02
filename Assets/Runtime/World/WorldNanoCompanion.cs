using System;
using FFOne.Content;
using FFOne.UI;
using UnityEngine;
using Random = UnityEngine.Random;

namespace FFOne.World
{
    internal static class NanoClipNames
    {
        internal static string Skill(int nanoId, int skillId)
        {
            var tunes = GameplayUiCatalog.Load().Tunes(nanoId);
            // NanoContainer.SetPassiveSkill writes each matching slot in turn.
            // When several tunes share an ID, the last assignment wins.
            for (int i = Math.Min(tunes.Count, 3) - 1; i >= 0; i--)
                if (tunes[i].Skill == skillId) return "skill" + (i + 1);
            return null;
        }

        // The accepted GLBs retain these two case-sensitive source names.
        internal static string Resolve(string resource, string motion) => (resource, motion) switch
        {
            ("characters/nanos/nano_cheese/nano_cheese", "skill1") => "Skill1",
            ("characters/nanos/nano_ghostfreak/nano_ghostfreak", "stand1") => "Stand1",
            _ => motion
        };
    }

    // The owner drives identity and lifetime. The model is a sibling so its follow
    // interpolation is in world space and the avatar's render/bone queries exclude it.
    [DisallowMultipleComponent]
    internal sealed partial class WorldNanoCompanion : MonoBehaviour
    {
        internal int NanoId { get; private set; }
        internal GameObject Model { get; private set; }
        internal bool ModelPending => request != null && !Model;
        NativeModelAssets.Request request;
        GeneratedRenderResources previewResources;
        Action<string> contentFailure;
        Func<string> voiceLocale;
        Func<bool, float> audioGain;
        Func<Transform> listener;
        Camera view;
        WorldCameraProjection projection;
        static readonly int SelfLit = Shader.PropertyToID("_SelfLit");
        Light companionLight;
        Color lightColor;
        bool remote;
        int residentNanoId;
        Vector3 prefabScale;
        float summonedScale = 1;
        Animation animationPlayer;
        NativeAvatarPreview danceOwner;
        Vector3 position;
        Quaternion rotation;
        float side, patternAt, orbitSpeed, turnSpeed, pulseHeight, pulseHz, offsetYaw;
        int orbit, turn, pulse;
        bool compact, calling, withdrawing, lowStamina;
        int maxStamina;
        string modelResource;
        int hand = -1;

        internal void Initialize(NetworkWorldEntities entities, Camera worldCamera, bool leftSide)
        {
            var world = entities.GetComponentInParent<NetworkWorldController>();
            // Only the local player's Nano competes with nearby world lights for shadows.
            remote = !world || world.LocalNano != this;
            if (!remote) SetSummonedScale(SettingsPreferences.NanoScale(world.Preferences));
            Initialize(worldCamera, leftSide, entities.ContentFailure, () => world ? world.Player : null,
                () => world ? (string)world.Preferences["voice_locale"] : "en",
                voice => world ? FrontendController.AudioGain(world.Preferences, voice ? "voice" : "effects") : 0);
        }

        internal void InitializeResident(Camera worldCamera, int id, Action<string> failure)
        {
            residentNanoId = id;
            Initialize(worldCamera, true, failure, null, null, null);
        }

        internal void Initialize(Camera worldCamera, bool leftSide, Action<string> failure, Func<Transform> audioListener,
            Func<string> locale, Func<bool, float> gain)
        {
            contentFailure = failure;
            listener = audioListener;
            voiceLocale = locale;
            audioGain = gain;
            view = worldCamera;
            projection = worldCamera ? worldCamera.GetComponent<WorldCameraProjection>() : null;
            side = leftSide ? -1 : 1;
        }

        internal bool RewardPreview { get; set; }

        internal void SetSummonedScale(float scale)
        {
            summonedScale = scale;
            if (Model && !RewardPreview && residentNanoId == 0)
                Model.transform.localScale = prefabScale * scale;
        }

        internal bool SkillPresentationFinished => Model && !calling && pendingAction == null &&
            activeClip is not ("skill1" or "skill2" or "skill3");

        internal void SetWeapon(int id)
        {
            if (hand == id) return;
            hand = id;
            compact = id > 0 && WorldWeaponCatalog.Load().Find(id)?.Projectile == true;
        }

        internal static bool IsLowStamina(int stamina, int maximum) =>
            maximum > 0 && stamina >= 0 && stamina * 5 < maximum;

        // The model follows in world space. Carry its current orbit across a
        // teleport even if the prefab is still loading, without replaying call.
        internal void MoveWithOwner(Vector3 displacement)
        {
            if (!Model && request == null) return;
            position += displacement;
            if (Model) Model.transform.position = position;
        }

        internal void SetNano(int id, int stamina = -1, bool exhausted = false, int? style = null)
        {
            if (id < 0 || exhausted)
            {
                // Withdrawal at exhaustion uses its own clip instead of the manual farewell.
                if (withdrawing) return;
                NanoId = 0;
                withdrawing = true;
                // The shard can spend the last charge in the very frame that
                // starts the cast. Keep its timed cues until the motion finishes.
                if (exhausted && (pendingAction != null || activeClip is "skill1" or "skill2" or "skill3" or "win" or "tie" or "lose"))
                    return;
                PlayWithdrawal();
                return;
            }
            if (id == NanoId)
            {
                if (style.HasValue && lightColor != NanoLightColor(style))
                {
                    lightColor = NanoLightColor(style);
                    if (companionLight) companionLight.color = lightColor;
                }
                if (stamina >= 0) lowStamina = IsLowStamina(stamina, maxStamina);
                return;
            }
            bool hide = id == 0 && (Model || request != null);
            Vector3 previous = position;
            var outgoing = presentation;
            var outgoingRotation = rotation;
            if (hide && outgoing != null) QueueVoice(outgoing.voiceOwner, outgoing.dismiss, true);
            RetireModel();
            if (hide) SpawnDetachedEffect(10, previous, outgoingRotation);
            if (id == 0) return;

            NanoId = id;
            var content = GameplayUiCatalog.Load().Nano(id);
            if (string.IsNullOrEmpty(content?.NanoModelResource))
            {
                contentFailure($"Nano {id}: accepted model route is missing.");
                return;
            }
            presentation = NanoPresentationCatalog.Find(content.NanoModelResource);
            maxStamina = content.NanoMaxStamina ?? 0;
            lowStamina = IsLowStamina(stamina, maxStamina);
            modelResource = content.NanoModelResource;
            style ??= content.NanoStyle;
            lightColor = NanoLightColor(style);
            offsetYaw = transform.eulerAngles.y;
            // The acquisition anchor is already the world-space destination of
            // both creation trails. Its call effect must start there as well.
            rotation = RewardPreview ? transform.rotation : Quaternion.Euler(0, offsetYaw, 0);
            position = transform.position;
            if (!RewardPreview)
            {
                position += rotation * new Vector3(.7f * side, 1.12f, 0);
                NewPattern();
            }
            // The request can be issued before the preview has ever been activated.
            if (!previewResources && (!gameObject.activeInHierarchy || !Application.IsPlaying(gameObject)))
            {
                previewResources = GeneratedRenderResources.For(gameObject);
                previewResources.Destroyed += Clear;
            }
            request = NativeModelAssets.LoadAsync(content.NanoModelResource);
            if (residentNanoId == 0 && style.HasValue)
                SpawnDetachedEffect(527 + style.Value, position, rotation);
        }

        void PlayWithdrawal()
        {
            calling = false;
            pendingAction = null;
            if (Model) SpawnDetachedEffect(10, position, rotation);
            if (!Model || !Play("withdraw")) RetireModel();
        }

        void LateUpdate()
        {
            // Timeline can reactivate an actor after switching costumes. Wait for
            // its first evaluated pose and resume without replaying a summon.
            if (residentNanoId > 0 && NanoId == 0) SetNano(residentNanoId);
            UpdateModel();
            UpdateLight();
            UpdateSounds();
        }

        internal static Color NanoLightColor(int? style) => style switch
        {
            0 => new Color(.52f, .8f, 1f),   // Adaptium
            1 => new Color(1f, .53f, .48f),   // Blastons
            2 => new Color(1f, .93f, .25f),   // Cosmix
            _ => Color.clear
        };

        void UpdateLight()
        {
            float strength = projection && !RewardPreview && NanoId > 0 ? projection.NanoLightStrength : 0;
            if (!Model || strength <= 0 || lightColor.a == 0)
            {
                if (companionLight && companionLight.enabled)
                {
                    if (projection) projection.ReleasePointShadow(companionLight);
                    companionLight.enabled = false;
                }
                return;
            }
            if (!companionLight)
            {
                // The light follows the visible Nano through its orbit and retires with its model.
                var lamp = new GameObject("Nano light");
                lamp.transform.SetParent(Model.transform, false);
                companionLight = lamp.AddComponent<Light>();
                companionLight.type = LightType.Point;
                // Skip the Nano's own mesh around the point source.
                companionLight.shadowNearPlane = .3f;
                companionLight.range = 5.5f;
                companionLight.color = lightColor;
                companionLight.cullingMask = view.cullingMask;
            }
            companionLight.intensity = 3.2f * strength;
            companionLight.enabled = true;
            if (!remote) projection.OfferPointShadow(companionLight);
        }

        static void IlluminateModel(GameObject model)
        {
            var properties = new MaterialPropertyBlock();
            foreach (var renderer in model.GetComponentsInChildren<Renderer>(true))
            {
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                // Face animation also uses per-slot overrides, which take precedence over a renderer block.
                var materials = renderer.sharedMaterials;
                for (int i = 0; i < materials.Length; i++)
                {
                    if (!materials[i] || !materials[i].HasProperty(SelfLit)) continue;
                    renderer.GetPropertyBlock(properties, i);
                    properties.SetFloat(SelfLit, 1);
                    renderer.SetPropertyBlock(properties, i);
                }
            }
        }

        void UpdateModel()
        {
            if (!Model)
            {
                if (request == null || !request.isDone) return;
                if (request.asset is not GameObject prefab || !prefab)
                {
                    request.Dispose();
                    request = null;
                    contentFailure($"Nano {NanoId}: accepted model failed to load.");
                    return;
                }
                // A cinematic actor can survive the destruction of its stage by
                // reparenting. Keep its resident Nano in the same hierarchy.
                Model = Instantiate(prefab, position, rotation, residentNanoId > 0 ? transform : transform.parent);
                prefabScale = prefab.transform.localScale;
                SetSummonedScale(summonedScale);
                Model.name = $"World Nano {NanoId} ({gameObject.name})";
                foreach (var collider in Model.GetComponentsInChildren<Collider>(true)) collider.enabled = false;
                IlluminateModel(Model);
                animationPlayer = Model.GetComponentInChildren<Animation>(true);
                IndexEffectAnchors();
                calling = residentNanoId == 0 && Play("call");
                if (!calling && !PlayPendingAction()) PlayIdle();
            }
            AdvanceEvents();
            if (withdrawing && PresentationEnded)
            {
                calling = false;
                if (activeClip == "withdraw") RetireModel();
                else if (!PlayPendingAction()) PlayWithdrawal();
                if (!Model) return;
            }
            else if (calling && PresentationEnded)
            {
                calling = false;
                if (!PlayPendingAction()) PlayIdle();
            }
            else if (danceOwner && (!danceOwner.HasActiveEmote || lowStamina))
                PlayIdle();
            else if (danceOwner && PresentationEnded)
            {
                animationPlayer.Play(activeAssetClip);
                StartEvents(activeClip, activeAssetClip);
            }
            else if (!calling && !withdrawing && activeClip != null && PresentationEnded)
                PlayIdle();

            if (RewardPreview)
            {
                position = transform.position;
                rotation = transform.rotation;
            }
            else if (residentNanoId > 0)
            {
                rotation = transform.rotation;
                position = transform.position + rotation * new Vector3(side * 1.05f, 1.32f + .08f * Mathf.Sin(Time.time * 2), 0);
            }
            else Follow(Time.deltaTime);
            Model.transform.SetPositionAndRotation(position, rotation);
        }

        internal void ShowEmote(int code, NativeAvatarPreview actor)
        {
            if (withdrawing || !SkillPresentationFinished) return;
            string motion = GameplayUiCatalog.Load().NanoEmote(code);
            if (motion == null)
            {
                if (danceOwner) PlayIdle();
                return;
            }
            bool dance = motion.StartsWith("dance", StringComparison.Ordinal);
            if (dance && (lowStamina || danceOwner == actor && activeClip == motion)) return;
            if (Play(motion, .3f) && dance) danceOwner = actor;
        }

        bool Play(string clip, float fade = .1f)
        {
            string assetClip = NanoClipNames.Resolve(modelResource, clip);
            if (!animationPlayer) return false;
            // Some paired passive powers share the first motion. Keep each
            // power's own sound events even when the second take is absent.
            if (clip == "skill2" && !animationPlayer[assetClip] && presentation?.FindCues(clip) != null)
                assetClip = NanoClipNames.Resolve(modelResource, "skill1");
            if (!animationPlayer[assetClip]) return false;
            danceOwner = null;
            animationPlayer.cullingType = AnimationCullingType.AlwaysAnimate;
            animationPlayer[assetClip].wrapMode = WrapMode.Once;
            animationPlayer[assetClip].time = 0;
            animationPlayer.CrossFade(assetClip, fade);
            StartEvents(clip, assetClip);
            return true;
        }

        void PlayIdle()
        {
            string clip = lowStamina ? "discharge" : "stand" + Random.Range(1, 4);
            if (!Play(clip)) Play("stand1");
        }

        void NewPattern()
        {
            patternAt = Time.time;
            orbit = Direction(Random.Range(0, 10));
            pulse = compact ? 2 : Random.Range(0, 3);
            turn = -Direction(Random.Range(0, 10));
            orbitSpeed = Random.Range(1f, 2f) * Mathf.Rad2Deg;
            turnSpeed = Random.Range(.5f, 2f) * Mathf.Rad2Deg;
            pulseHeight = Random.Range(.1f, .3f);
            pulseHz = Random.Range(.5f, 1.5f);
        }

        static int Direction(int choice) => choice == 0 ? 1 : choice == 1 ? -1 : 0;

        void Follow(float delta)
        {
            bool skill = activeClip is "skill1" or "skill2" or "skill3";
            if (skill) rotation = transform.rotation;
            if (!calling && !skill && Time.time - patternAt > 10)
            {
                if (Random.Range(0, 3) == 0) NewPattern();
                else patternAt = Time.time;
            }
            float phase = pulseHz * patternAt * Mathf.PI;
            float height = 1.12f + (pulse == 0 ? Mathf.Sin(phase) : pulse == 1 ? Mathf.Cos(phase) : 0) * pulseHeight;
            if (compact)
            {
                offsetYaw = Mathf.LerpAngle(offsetYaw, transform.eulerAngles.y, delta * 5);
                var target = transform.position + Quaternion.Euler(0, offsetYaw, 0) * new Vector3(side * .45f, height, -.45f);
                var horizontal = target - position; horizontal.y = 0;
                float rate = Mathf.Lerp(3, 18, 1 - horizontal.magnitude / 3);
                position += horizontal * Mathf.Clamp01(delta * rate);
                position.y = Mathf.Lerp(position.y, target.y, delta * 6);
                if (!calling && !skill) rotation = Quaternion.Slerp(rotation, transform.rotation, delta * 4);
                return;
            }
            if (!calling && !skill)
            {
                offsetYaw += orbit * orbitSpeed * delta;
                rotation *= Quaternion.Euler(0, turn * turnSpeed * delta, 0);
            }
            var destination = transform.position + Quaternion.Euler(0, offsetYaw, 0) * new Vector3(.7f * side, height, 0);
            position = Vector3.LerpUnclamped(position, destination, delta * 4.25f);
        }

        void RetireModel()
        {
            CancelPendingModelSounds();
            presentation = null; modelResource = activeClip = activeAssetClip = pendingAction = null; events = null;
            if (companionLight && projection) projection.ReleasePointShadow(companionLight);
            if (Model) { Model.SetActive(false); UnityEngine.Rendering.CoreUtils.Destroy(Model); }
            companionLight = null;
            Model = null; animationPlayer = null; danceOwner = null;
            request?.Dispose(); request = null;
            effectAnchors.Clear();
            maxStamina = NanoId = 0;
            lowStamina = calling = withdrawing = false;
        }

        internal void Clear()
        {
            RetireModel();
            ClearPresentation();
        }

        void OnDisable() => Clear();
    }
}
