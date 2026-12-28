using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FFOne.UI;
using FFOne.World;

namespace FFOne.Content
{
    public static class NativeEffectLoading
    {
        public static async Task PrepareWorldAsync(CancellationToken cancellation)
        {
            var skillCatalog = NativeData.ObjectAsync("effects/skills/catalog", cancellation);
            await Task.WhenAll(ContentAssets.GetAsync<UnityEngine.TextAsset>(NpcAnimationCues.Catalog, cancellation),
                NativeData.ObjectAsync("map/shared/projectiles/catalog",cancellation), skillCatalog,
                WorldNanoEffectLibrary.PrepareAsync(cancellation));
            var addresses=new HashSet<string>();
            void Add(int id,bool projectile=false){if(id>0)addresses.Add(NativeEffectDefinition.Resource(id,projectile));}
            foreach (var bullet in WorldWeaponCatalog.Load().Bullets)
            {
                Add(bullet.Fire);
                Add(bullet.Particle, true);
                Add(bullet.Impact);
            }
            var ui=GameplayUiCatalog.Load();for(int i=1;i<=25;i++){Add(ui.BuffEffect(i));Add(ui.BuffEffect(i,true));}
            var skills = await skillCatalog;
            foreach(var effect in skills["effects"])Add((int)effect["id"]);
            foreach(var npc in WorldNpcCatalog.Load().Definitions)Add(npc.Effect);
            Add(NetworkEntityView.MissionOfferEffect);
            Add(NetworkEntityView.MissionTurnInEffect);
            Add(GameplayMissionProgression.WaypointEffect);
            Add(GameplayMissionProgression.NanoTimeEffect);
            Add(RecallPointPresentation.SelectedEffect);
            Add(Tutorial.TutorialEffectPlayback.WarpEffect);
            Add(NativeCombatEffect.IdleSplash.Particle, true);
            Add(NativeCombatEffect.IdleSplash.Impact);
            Add(10); Add(527); Add(528); Add(529);
            Add(425); Add(833); Add(834);
            foreach(string style in new[]{"standard","board","cloud"})addresses.Add(NativeEffectDefinition.VehicleResource(style));
            await Task.WhenAll(addresses.Select(a=>ContentAssets.GetAsync<NativeEffectDefinition>(a,cancellation)));
        }
    }
}
