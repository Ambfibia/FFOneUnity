namespace FFOne.UI
{
    public sealed partial class FrontendController
    {
        void BindWorldEffects()
        {
            gameplayState.PeriodicHealing += ShowPeriodicHealing;
            gameplayState.NanoRelocation += TeleportTo;
            networkWorld.Shinies.PickupSound += PlayEggSound;
            networkWorld.Shinies.PickedUp += ShowEggPickup;
        }

        void StopBuffEffects()
        {
            if (gameplayState != null)
            {
                gameplayState.PeriodicHealing -= ShowPeriodicHealing;
                gameplayState.NanoRelocation -= TeleportTo;
            }
            if (!networkWorld || !networkWorld.Shinies) return;
            networkWorld.Shinies.PickupSound -= PlayEggSound;
            networkWorld.Shinies.PickedUp -= ShowEggPickup;
        }

        void PlayEggSound(int skill)
        {
            if (audio) audio.PlayEggPickup(skill);
        }
        void ShowEggPickup(int skill, int buff) => gameplayUi?.ShowEggPickup(skill, buff);
        void ShowPeriodicHealing(int amount) => gameplayUi?.RecordEggHealing(amount);

        void TickBuffEffects()
        {
            var buffs = gameplayState.Buffs;
            int conditions = buffs.Condition;
            // Contact lights the icon immediately. Damage and protection remain server-driven.
            if (networkWorld && networkWorld.PoisonContact) conditions |= GameplayHudController.Infection;
            gameplayUi.Hud.ShowConditions(conditions, buffs);
        }
    }
}
