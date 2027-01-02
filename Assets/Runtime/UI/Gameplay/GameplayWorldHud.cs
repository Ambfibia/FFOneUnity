using System.Linq;
using FFOne.Content;
using FFOne.Network;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        GameplayTargetHud targetHud;
        Image useTrigger;
        GameplayLauncherHud launcherHud;

        internal void ShowLauncher(bool active, float charge)
        {
            if (!active)
            {
                launcherHud?.Dispose();
                launcherHud = null;
                return;
            }
            launcherHud ??= new GameplayLauncherHud(parent, layers, language);
            launcherHud.SetCharge(charge);
        }

        GameplayHudStatus hudStatus;
        NetworkEntityView targetActor;

        internal void ReceiveCombat(ProtocolFrame frame)
        {
            int player = session.Snapshot.PlayerId;
            if (!ProtocolGameplay.TryCombat(frame, out var combat)) return;
            bool outgoing = combat.WeaponBattery.HasValue || combat.AttackerKind == WorldEntityKind.Player && combat.AttackerId == player;
            RecordCombatPresentation(combat, outgoing);
        }

        internal void UpdateTarget(NetworkEntityView aim, Transform player, Camera view, bool blocked, bool hasUseTarget = false,
            NetworkEntityView nanoTarget = null, WeaponSelection selection = default)
        {
            if (hasUseTarget && !blocked)
            {
                if (useTrigger == null)
                {
                    useTrigger = FFView.InstantiateRoot<Image>("ui/views/Retrobution/WorldUseTrigger");
                    useTrigger.image = FFWidgets.Texture("ui/en/gameplay/interaction/icons/use-trigger");
                    Hud.View.Add(useTrigger);
                }
                useTrigger.style.display = DisplayStyle.Flex;
                float pulse = .75f + Mathf.Sin(Time.time * 5) * .25f;
                useTrigger.tintColor = new Color(pulse, pulse, pulse, pulse);
            }
            else if (useTrigger != null) useTrigger.style.display = DisplayStyle.None;
            var state = session.Snapshot;
            if (blocked || WorldHudBlocked || !player || !view || !state.IsActive || state.Hp <= 0)
                targetActor = null;
            else if (IsVisible(aim)) targetActor = aim;
            else if (!IsVisible(targetActor) || !targetActor.Hostile) targetActor = null;

            if (targetActor)
            {
                var actor = targetActor;
                bool playerTarget = actor.Entity.Kind == WorldEntityKind.Player;
                float distance = Vector3.Distance(player.position, actor.transform.position);
                if (!actor.Hostile && distance >= 10 || actor.Hostile && distance > 25)
                    targetActor = null;
                else
                {
                    targetHud.SetPlayerPortrait(playerTarget ? actor : null);
                    if (playerTarget)
                    {
                        var character = actor.Entity.Character;
                        targetHud.Bind(actor, character.DisplayName, character.Level > 0 ? character.Level : null,
                            false, session.PlayerHealthFraction(character.Level, actor.Entity.Hp), -1, null, null, language);
                    }
                    else BindNpcTarget(actor, state);
                    targetHud.SetConditions(actor.Entity.ConditionFlags);
                    if (actor == aim && (actor.Hostile || worldAnnotations?.HasVisibleSpeech(actor.Entity) != true))
                    {
                        float? overhead = playerTarget ? actor.transform.position.y + actor.TargetHeight :
                            actor.IsNpc && !actor.Hostile && actor.Definition != null
                            ? Mathf.Max(actor.NpcHeadTop, actor.OverheadIconTop) : null;
                        // Projectiles use their own trajectory or crosshair. Keep the target card and friendly interaction.
                        var weapon = WorldWeaponCatalog.Load().Find(state.Equipment[0].ItemId);
                        if (actor.Hostile && weapon?.Projectile == true) nanoTarget = null;
                        if (!actor.Hostile || view.orthographic || InWeaponReticleRange(player.position, view.transform.forward, actor, weapon))
                        {
                            targetHud.AimAt(view, actor.transform.position, actor.TargetHeight,
                                actor.Hostile, overheadTop: overhead, night: cameraWorld && cameraWorld.StreetLampsOn);
                            if (selection.Primary == actor)
                            {
                                if (selection.Secondary) targetHud.AimAt(view, selection.Secondary.transform.position,
                                    selection.Secondary.TargetHeight, true, slot: 1);
                                if (selection.Tertiary) targetHud.AimAt(view, selection.Tertiary.transform.position,
                                    selection.Tertiary.TargetHeight, true, slot: 2);
                            }
                        }
                        if (nanoTarget)
                            targetHud.AimNanoAt(view, nanoTarget.transform.position + Vector3.up * (nanoTarget.TargetHeight * .5f));
                    }
                }
            }
            if (!targetActor) targetHud.Hide();
            hudStatus.ShowCombat(!blocked && !WorldHudBlocked && state.Hp > 0 && session.Combat.InDanger(Time.realtimeSinceStartup));
        }

        internal static bool InWeaponReticleRange(Vector3 player, Vector3 forward, NetworkEntityView actor, WorldWeaponDefinition weapon)
        {
            if (weapon?.Projectile == true) return false;
            var cone = new WeaponTargetCone(player, forward, weapon);
            return cone.InRange(actor.transform.position, actor.Definition.Height, actor.Definition.Radius);
        }

        void BindNpcTarget(NetworkEntityView actor, GameplayUiState state)
        {
            var npc = actor.Definition;
            int type = actor.Entity.NpcType;
            var catalog = GameplayUiCatalog.Load();
            string key = "content.npc." + type + ".name";
            string title = LocalizationCatalog.Lookup(key, language);
            float? hp = npc.MaxHp >= actor.Entity.Hp && npc.MaxHp > 0 ? (float)actor.Entity.Hp / npc.MaxHp : null;
            int? nanoStyle = state.ActiveNanoSlot >= 0 && state.ActiveNanoSlot < state.NanoSlots.Count
                ? state.NanoStyle(state.NanoSlots[state.ActiveNanoSlot]) : null;
            targetHud.Bind(actor, title == key ? npc.Name : title, catalog.NpcLevel(type), actor.Hostile,
                hp, npc.Style, nanoStyle, FFWidgets.Texture(catalog.NpcPortrait(type, language)), language);
        }

        static bool IsVisible(NetworkEntityView actor) => actor && actor.isActiveAndEnabled && actor.Entity != null &&
            !actor.Entity.Hidden && actor.Entity.Hp > 0 &&
            (actor.Entity.Kind == WorldEntityKind.Npc && actor.Definition != null && (actor.Hostile || actor.CanInteract) ||
                actor.Entity.Kind == WorldEntityKind.Player && actor.Entity.Character != null && actor.Avatar && actor.Avatar.IsReady);

        internal void ShowNanoCooldown(int slot, float fraction)
        {
            if (fraction > 0) coolingNanoSlots |= 1 << slot;
            else coolingNanoSlots &= ~(1 << slot);
            NanoHud.ShowCooldown(slot, fraction);
            if (slot == session.Snapshot.ActiveNanoSlot) hudStatus.Cooldown.Set(fraction);
        }

        void BindActiveNano(GameplayUiState state)
        {
            var nano = state.ActiveNanoSlot >= 0 && state.ActiveNanoSlot < state.NanoSlots.Count
                ? state.Nanos.FirstOrDefault(value => value.Id == state.NanoSlots[state.ActiveNanoSlot]) : default;
            int? max = nano.IsOwned ? GameplayUiCatalog.Load().Nano(nano.Id)?.NanoMaxStamina : null;
            hudStatus.BindNano(nanoVisibility.Enabled ? nano.Id : 0, nano.SkillId, max > 0 ? (float)nano.Stamina / max.Value : 0);
        }
    }
}
