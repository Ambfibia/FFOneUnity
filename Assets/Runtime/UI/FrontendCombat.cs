using FFOne.World;
using UnityEngine;

namespace FFOne.UI
{
    public sealed partial class FrontendController
    {
        void ChangeEquippedWeapon()
        {
            if (gameplayUi.CanRequestItemMove)
                _ = gameplayUi.RunInventoryAction(networkWorld.Weapons.ChangeEquippedWeaponAsync(Time.time));
        }

        void CancelProjectileInput()
        {
            networkWorld.Weapons.CancelProjectileInput();
            gameplayUi.Hud.SetRocketAim(false);
        }

        bool TickProjectileInput(NetworkEntityView direct)
        {
            const GameplayAction fire = GameplayAction.Fire1;
            bool handled = networkWorld.Weapons.ProcessProjectileInput(direct, GameplayInput.Pressed(fire), GameplayInput.Held(fire),
                GameplayInput.Released(fire), worldTransition, out var rocketDepth);
            gameplayUi.Hud.SetRocketAim(rocketDepth.HasValue, rocketDepth.GetValueOrDefault(),
                rocketDepth.HasValue && !networkWorld.Weapons.WeaponAttackReady(worldTransition));
            return handled;
        }
    }
}
