using System.Collections.Generic;
using FFOne.World;

namespace FFOne.UI
{
    public sealed partial class FrontendController
    {
        readonly Queue<(int task, GameplayMissionEdge edge)> pendingMissionDialogues = new();

        void QueueMissionDialogue(int task, GameplayMissionEdge edge) => pendingMissionDialogues.Enqueue((task, edge));

        void BindMissionUi()
        {
            var missions = networkWorld.Missions;
            gameplayUi.ConfigureMissions(missions.StartNpcMission, missions.EndNpcMission, missions.StopMission, missions.TrackMission);
            gameplayUi.MissionTimeRemaining = missions.TimeRemaining;
            missions.InteractionError += gameplayUi.ShowSystemChat;
            missions.RewardOffered += gameplayUi.OpenMissionReward;
        }

        void UnbindMissionUi()
        {
            if (gameplayState != null) gameplayState.MissionEdge -= QueueMissionDialogue;
            pendingMissionDialogues.Clear();
            if (!networkWorld || networkWorld.Missions == null || gameplayUi == null) return;
            networkWorld.Missions.InteractionError -= gameplayUi.ShowSystemChat;
            networkWorld.Missions.RewardOffered -= gameplayUi.OpenMissionReward;
        }

        NetworkEntityView FindMissionSpeaker(int type)
        {
            if (!networkWorld || !networkWorld.Replicas || !networkWorld.Player) return null;
            var player = networkWorld.Player.position;
            var source = networkWorld.MapNumber == 0 ? null : WorldNpcCatalog.Load().Find(type);
            NetworkEntityView nearby = null;
            float best = 30 * 30;
            foreach (var actor in networkWorld.Replicas.Actors)
            {
                if (!GameplayMissionProgression.InSpeechRange(actor, player)) continue;
                if (actor.Entity.NpcType == type) return actor;
                if (!GameplayMissionProgression.SameMissionSpeaker(source, actor.Definition)) continue;
                float distance = (actor.transform.position - player).sqrMagnitude;
                if (distance >= best) continue;
                best = distance;
                nearby = actor;
            }
            return nearby;
        }

        void PresentMissionDialogues()
        {
            while (pendingMissionDialogues.Count > 0)
            {
                var dialogue = pendingMissionDialogues.Dequeue();
                gameplayUi.QueueMissionDialogue(dialogue.task, dialogue.edge);
            }
        }
    }
}
