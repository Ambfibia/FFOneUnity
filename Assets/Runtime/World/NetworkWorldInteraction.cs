using FFOne.Network;

namespace FFOne.World
{
    public sealed partial class NetworkWorldController
    {
        internal bool InInteractionRange(WorldEntity target)
        {
            // The shard truncates RANGE_INTERACT to centimetres before comparing with 800.
            var player = WorldCoordinates.ToServer(Player.position);
            double x = (double)player.x - target.X, y = (double)player.y - target.Y, z = (double)player.z - target.Z;
            return x*x + y*y + z*z < 801d*801d;
        }

        internal bool CanTalkToNpc(NetworkEntityView target) =>
            target && target.Entity.Kind == WorldEntityKind.Npc && target.Definition?.Team == 1 &&
            target.Entity.Hp > 0 && !target.Entity.Hidden && target.CanInteract && InInteractionRange(target.Entity) &&
            AllowsConversation(target);
    }
}
