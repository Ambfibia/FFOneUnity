using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace FFOne.Editor
{
    internal sealed class QuestData
    {
        public readonly JArray Tasks, Rewards, Strings, Journal;
        public readonly Dictionary<int, JObject> ById, RewardById;

        public QuestData(JToken table)
        {
            Tasks = (JArray)table["m_pMissionData"];
            Rewards = (JArray)table["m_pRewardData"];
            Journal = (JArray)table["m_pJournalData"];
            Strings = (JArray)table["m_pMissionStringData"];
            ById = Tasks.Cast<JObject>().ToDictionary(TaskId);
            RewardById = Rewards.Cast<JObject>().ToDictionary(v => (int)v["m_iMissionRewardID"]);
        }

        public static int TaskId(JToken row) => (int)row["m_iHTaskID"];
        public static int MissionId(JToken row) => (int)row["m_iHMissionID"];
        public string Text(int index) => index > 0 && index < Strings.Count ? (string)Strings[index]["m_pstrNameString"] : "";

        public int AddText(string text)
        {
            Strings.Add(new JObject { ["m_pstrNameString"] = text });
            return Strings.Count - 1;
        }

        // The first and final stages are defined by serialized order. Keep the
        // sentinel and all existing rows in place, even when IDs have gaps.
        public JObject AppendTask(JObject previous = null)
        {
            if (previous != null && (int)previous["m_iSUOutgoingTask"] != 0)
                throw new InvalidOperationException("У этого этапа уже есть продолжение.");
            int id = checked(ById.Keys.Max() + 1);
            int mission = previous == null ? Tasks.Max(MissionId) + 1 : MissionId(previous);
            if (mission > 2048) throw new InvalidDataException("Закончились ID квестов для флагов завершения 0104.");
            var task = (JObject)ById[0].DeepClone();
            task["m_iHTaskID"] = id;
            task["m_iHMissionID"] = mission;
            task["m_iHMissionType"] = (int?)previous?["m_iHMissionType"] ?? 3;
            task["m_iHTaskType"] = 1;
            task["m_iHMissionName"] = (int?)previous?["m_iHMissionName"] ?? AddText($"Новый квест {mission}");
            task["m_iHCurrentObjective"] = AddText("Поговорите с персонажем.");
            task["m_iSTJournalIDAdd"] = Journal.Count;
            task["m_iSUJournaliDAdd"] = Journal.Count;
            Journal.Add(Journal[0].DeepClone());
            Tasks.Add(task);
            ById.Add(id, task);
            if (previous != null) previous["m_iSUOutgoingTask"] = id;
            return task;
        }

        public void ForkReward(JObject task)
        {
            int id = checked(RewardById.Keys.Max() + 1);
            var reward = (JObject)RewardById[(int)task["m_iSUReward"]].DeepClone();
            reward["m_iMissionRewardID"] = id;
            Rewards.Add(reward);
            RewardById.Add(id, reward);
            task["m_iSUReward"] = id;
        }

        public void Validate(QuestLookups names)
        {
            var missions = new HashSet<int>(Tasks.Select(MissionId));
            var started = new HashSet<int>();
            foreach (var task in Tasks)
            {
                int id = TaskId(task);
                if (id == 0) continue;
                void Require(bool ok, string error)
                {
                    if (!ok) throw new InvalidDataException($"Этап {id}. {error}");
                }

                Require(MissionId(task) > 0 && MissionId(task) <= 2048, "Проверьте номер квеста.");
                int type = (int)task["m_iHTaskType"];
                Require(type is >= 0 and <= 7 && (int)task["m_iHMissionType"] is >= 1 and <= 7,
                    "Проверьте тип квеста и этапа.");
                if (started.Add(MissionId(task)) && (int)task["m_iHMissionType"] is >= 3 and <= 6 && type != 7)
                    Require((int)task["m_iHNPCID"] > 0, "Выберите NPC, выдающего квест.");
                if (type is >= 1 and <= 4) Require((int)task["m_iHTerminatorNPCID"] > 0, "Выберите NPC или точку завершения.");
                if (type == 5) Require(task["m_iCSUEnemyID"].Values<int>().Any(v => v > 0), "Выберите противника.");
                if (type == 6) Require((int)task["m_iCSUDEFNPCID"] > 0, "Выберите сопровождаемого NPC.");
                Require(RewardById.ContainsKey((int)task["m_iSUReward"]), "Не найдена награда.");
                Require((int)task["m_iSTJournalIDAdd"] >= 0 && (int)task["m_iSTJournalIDAdd"] < Journal.Count, "Не найдена запись журнала.");
                Require((int)task["m_iCTRReqLvMin"] is >= 0 and <= short.MaxValue &&
                    (int)task["m_iSTGrantTimer"] >= 0 && (int)task["m_iCSUCheckTimer"] >= 0, "Проверьте уровень и таймер.");
                Require(task["m_iCSTReqMission"].Values<int>().All(missions.Contains), "Не найден обязательный квест.");
                Require(task["m_iCSUEnemyID"].Values<int>().All(names.Npcs.ContainsKey), "Не найден противник.");
                Require(task["m_iCSUItemNumNeeded"].Values<int>().All(v => v >= 0) &&
                    task["m_iCSUNumToKill"].Values<int>().All(v => v >= 0), "Количество не может быть отрицательным.");
                // The server reads these arrays as i16. Some legacy drop rates
                // exceed 100 and existing quest counters may have no item row.
                foreach (string key in ShortArrays)
                    Require(task[key].Values<int>().All(v => v is >= 0 and <= short.MaxValue), $"Недопустимое значение в {key}.");
                foreach (string key in NpcLinks)
                    Require(names.Npcs.ContainsKey((int)task[key]), $"Не найден NPC в {key}.");
                foreach (string key in Edges)
                {
                    int next = (int)task[key];
                    Require(next == 0 || ById.TryGetValue(next, out var linked) && MissionId(linked) == MissionId(task),
                        $"Этап {next} не найден в этом квесте.");
                }
            }
            foreach (var reward in Rewards)
            {
                int id = (int)reward["m_iMissionRewardID"];
                if ((int)reward["m_iCash"] < 0 || (int)reward["m_iFusionMatter"] < 0)
                    throw new InvalidDataException($"Награда {id}. Количество не может быть отрицательным.");
                for (int i = 0; i < 4; ++i)
                {
                    int type = (int)reward["m_iMissionRewarItemType"][i], item = (int)reward["m_iMissionRewardItemID"][i];
                    if (!QuestLookups.ItemTypes.ContainsKey(type) || item != 0 && !names.Stats.ContainsKey((type, item)))
                        throw new InvalidDataException($"Награда {id}. Не найден предмет {type}/{item}.");
                }
            }
        }

        static readonly string[] Edges = { "m_iSUOutgoingTask", "m_iFOutgoingTask" };
        static readonly string[] ShortArrays = { "m_iSTItemDropRate", "m_iSUItem", "m_iFItemID", "m_iDelItemID",
            "m_iCSUItemID", "m_iSTItemID", "m_iCSTRReqNano" };
        static readonly string[] NpcLinks = { "m_iHNPCID", "m_iHTerminatorNPCID", "m_iHJournalNPCID", "m_iSTGrantWayPoint", "m_iCSUDEFNPCID" };
    }
}
