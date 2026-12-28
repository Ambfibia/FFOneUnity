using System;
using System.Threading;
using System.Threading.Tasks;

namespace FFOne.Network
{
    public sealed partial class FusionClient
    {
        // The operator requests carry one ID. A normal hand-in also carries the NPC and reward choices.
        internal Task CompleteOperatorMissionAsync(int missionId, CancellationToken token)
        {
            if (missionId is < 1 or > 2048) throw new ArgumentOutOfRangeException(nameof(missionId));
            return MissionNumber(0x13000076, missionId, token);
        }

        internal Task CompleteOperatorTaskAsync(int taskId, CancellationToken token)
        {
            if (taskId <= 0) throw new ArgumentOutOfRangeException(nameof(taskId));
            return MissionNumber(0x13000077, taskId, token);
        }
    }
}
