using System.Collections.Generic;
using System.Linq;
using FFOne.Network;
using FFOne.UI;

namespace FFOne.Gameplay
{
    internal static class NanoPresets
    {
        internal static int[] Read(string value)
        {
            string[] parts = value.Split(',');
            if (parts.Length != 3) return null;
            var ids = new int[3];
            for (int i = 0; i < ids.Length; i++)
                if (!int.TryParse(parts[i], out ids[i])) return null;
            return ProtocolItemUse.ValidPreset(ids) ? ids : null;
        }

        internal static bool CanLoad(GameplayUiState state, int[] ids) =>
            ProtocolItemUse.ValidPreset(ids) && state.NanoSlots.Count == 3 &&
            ids.All(id => id == 0 || state.Nanos.Any(n => n.Id == id && n.IsOwned && n.SkillId > 0));

        // Clear displaced Nanos before equipping them elsewhere, including cyclic swaps.
        internal static (int slot, int id) NextChange(IReadOnlyList<int> current, IReadOnlyList<int> desired)
        {
            for (int i = 0; i < 3; i++)
                if (current[i] > 0 && current[i] != desired[i] && (desired[i] == 0 || desired.Contains(current[i])))
                    return (i, 0);
            for (int i = 0; i < 3; i++)
                if (current[i] != desired[i]) return (i, desired[i]);
            return (-1, 0);
        }
    }
}
