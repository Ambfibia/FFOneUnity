using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using FFOne.Content;
using FFOne.Network;
using FFOne.Tutorial;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;
using CharacterInfo = FFOne.Network.CharacterInfo;

namespace FFOne.UI
{
    public sealed partial class FrontendController
    {
        static async Task PrepareShortEffectAsync(string address, CancellationToken cancellation)
        {
            var clip = await ContentAssets.GetAsync<AudioClip>(address, cancellation);
            // These short effects have preloadAudioData disabled on import. Loading the
            // Addressable alone otherwise leaves the first notification to decode it.
            if (clip && clip.loadState == AudioDataLoadState.Unloaded && !clip.LoadAudioData())
                Debug.LogWarning("Unable to prepare sound effect " + address);
        }

        async Task PrepareWorldAssetsAsync(CharacterInfo character, CancellationToken cancellation)
        {
            var requests = new List<Task> {
                NativeAvatarPreview.PreloadAsync(character, cancellation, scope: ContentAssets.Gameplay),
                NativeAvatarPreview.PreloadMovementVoicesAsync(character, (string)preferences.Committed["voice_locale"], cancellation),
                ContentAssets.GetAsync<Texture2D>("ui/en/gameplay/player/character_info", cancellation),
                ContentAssets.GetAsync<Texture2D>("ui/ru/gameplay/player/character_info", cancellation),
                ContentAssets.GetAsync<Texture2D>(GameplayTargetHud.Art + "combat-frame", cancellation),
                ContentAssets.GetAsync<Texture2D>("ui/" + language + "/gameplay/shared/danger", cancellation),
                ContentAssets.GetAsync<VisualTreeAsset>("ui/views/GameplayPrompt", cancellation),
                GameplayRewardCounters.PreloadAsync(language, cancellation),
                ContentAssets.GetAsync<NativeDataDocument>(NativeData.Resource("data/tables/xdt"), cancellation),
                ContentAssets.GetAsync<StyleSheet>("ui/styles/Gameplay", cancellation)
            };
            for (int i = 0; i < 8; i++)
                requests.Add(ContentAssets.GetAsync<Texture2D>(NanoCooldownOverlay.Address(i), cancellation));
            foreach (int id in TutorialOniProjectile.EffectIds)
                requests.Add(TutorialEffectAssets.PreloadAsync(id, cancellation));
            foreach (string view in new[] { "NanoCom", "MissionJournal", "MissionRow", "WorldMap", "QuitMenu" })
                requests.Add(ContentAssets.GetAsync<VisualTreeAsset>("ui/views/Retrobution/" + view, cancellation));
            // The tutorial prepares its own HUD. The remaining windows are first used after entering the world.
            if (character.Style.TutorialComplete)
            {
                foreach (string view in new[]
                {
                    "GameplayHud", "GameplayNanoHud", "GameplayBuffEffects", "CombatHud", "TargetHud", "TargetReticle",
                    "GameplayMinimap", "Chat", "ChatRow", "WorldSpeech", "WorldAnnotations", "WorldNameplate",
                    "WorldDamage", "WorldLocationCaption", "WorldUseTrigger", "WorldLauncher", "WorldWarpBars",
                    "DialogueFade", "RaceHud", "RaceCountdown", "RaceFinish",
                    "Inventory", "InventoryBag", "InventoryService", "InventoryItemSlot", "InventoryItemDetail", "NanoInventorySlot",
                    "NanoStation", "NanoStationControls", "NanoPresetPicker", "Mail", "MailRow", "MailComposeItem",
                    "CrocWorkshop", "BankSearch", "CashMallList", "Vendor", "VendorRow", "VendorItem"
                })
                    requests.Add(ContentAssets.GetAsync<VisualTreeAsset>("ui/views/Retrobution/" + view, cancellation));
            }
            foreach (string art in new[] { "mission/journal/fmicon", "mission/npc/npcicon_exit" })
                requests.Add(ContentAssets.GetAsync<Texture2D>("ui/en/gameplay/" + art, cancellation));
            foreach (string icon in GameplayNpcMissionView.OptionIcons)
                requests.Add(ContentAssets.GetAsync<Texture2D>(icon, cancellation));
            foreach (string art in new[] { "fusionmeter/regular", "fusionmeter/regular_right", "fusionmatter_us", "camera", "map_icon_00", "map_icon_02", "map_icon_03", "map_icon_15", "map_icon_16", "line_minimap" })
                requests.Add(ContentAssets.GetAsync<Texture2D>(GameplayMinimap.Art + art, cancellation));
            if (character.Style.TutorialComplete)
            {
                // The delayed guide call and new NPCs can arrive while a cell is loading.
                // A synchronous icon lookup then waits for unrelated scene work as well.
                requests.Add(ContentAssets.PreloadTexturesAsync("icons/entities/npc/", cancellation));
                requests.Add(ContentAssets.PreloadTexturesAsync("ui/en/world-map/markers/", cancellation));
                requests.Add(ContentAssets.GetAsync<AudioClip>("audio/sfx/nano/nano_creation_complete", cancellation));
                requests.Add(ContentAssets.GetAsync<AudioClip>("audio/sfx/nano/nano_potion", cancellation));
                requests.Add(ContentAssets.GetAsync<Texture2D>("ui/en/gameplay/journal/world_icon", cancellation));
                requests.Add(ContentAssets.GetAsync<NativeDataDocument>(NativeData.Resource("data/missions/client-npc-waypoints"), cancellation));
                foreach (string art in new[] { "new-mail", "zoom-in", "zoom-out" })
                    requests.Add(ContentAssets.GetAsync<Texture2D>(GameplayMinimap.Art + art, cancellation));
                requests.Add(GameplayMinimap.PreloadTilesAsync(WorldCoordinates.FromServer(character.X, character.Y, character.Z), cancellation));
            }
            else
                requests.Add(GameplayMinimap.PreloadTilesAsync(TutorialController.StartPosition, cancellation));
            foreach (string cue in new[] { "open_screen", "close_screen", "mission_accepted", "task_completed", "mission_completed", "comm_slidein", "comm_slideout",
                "abandon_mission", "email_arrived", "weapon_equipped", "weapon_unequipped", "clothing_equipped", "clothing_unequipped",
                "affirmation_screen_popup", "action_sucess", "action_failure01", "outgoing_chat", "incoming_tell",
                "nano_equipped", "nano_unequipped", "treasure_chest_open", "racestart", "ring", "timer_race", "racefinish" })
                requests.Add(PrepareShortEffectAsync("audio/sfx/ui/" + cue, cancellation));
            requests.Add(PrepareShortEffectAsync("audio/sfx/environment/taros", cancellation));
            requests.Add(PrepareShortEffectAsync("audio/sfx/world_events/fusionmatter", cancellation));
            requests.Add(PrepareShortEffectAsync("audio/sfx/world_events/resurrectm_warp", cancellation));
            requests.Add(ContentAssets.GetAsync<AudioClip>("audio/sfx/world_events/sfx_poisondamage", cancellation));
            if (!character.Style.TutorialComplete) requests.Add(TutorialController.PreloadResourcesAsync(character, cancellation));
            int completed = 0, total = requests.Count;
            await Task.WhenAll(requests.Select(async request => {
                await request; SetLoadingProgress(.9f * ++completed / total, 1);
            }));
            // Build table adapters before starting asynchronous additive scene activation.
            // Their synchronous consumers now read the already resident document.
            var infectionIcon = GameplayUiCatalog.Load().BuffIcon(GameplayHudController.InfectionId);
            if (!string.IsNullOrEmpty(infectionIcon))
                await ContentAssets.GetAsync<Texture2D>(infectionIcon, cancellation);
            await NativeEffectLoading.PrepareWorldAsync(cancellation);
            await Task.Yield(); cancellation.ThrowIfCancellationRequested();
            WorldMissionCatalog.Load();
            await Task.Yield(); cancellation.ThrowIfCancellationRequested();
            WorldTravelCatalog.Load();
            // The destination is authoritative only after world entry. Reserve
            // the final part for its exact music/ambient clips before area load.
            SetLoadingProgress(.95f, 1);
        }
    }
}
