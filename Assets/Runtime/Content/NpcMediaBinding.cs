using System.Collections.Generic;

namespace FFOne.Content
{
    // Keep per-NPC overrides separate from shared atlas rows and voice banks.
    internal readonly struct NpcMediaBinding
    {
        internal const string Table = "m_pNpcMediaData";
        internal const string Portrait = "Portrait";
        internal readonly int Npc;
        internal readonly string Cue, English, Russian;

        NpcMediaBinding(int npc, string cue, string english, string russian)
        {
            Npc = npc;
            Cue = cue;
            English = english;
            Russian = russian;
        }

        internal string Address(string language) => language == "ru" && Russian != null ? Russian : English;

        internal static IEnumerable<NpcMediaBinding> Read(NativeDataDocument.RowReader document, int npcTable)
        {
            int rows = document.Child(npcTable, Table);
            if (rows < 0) yield break;
            foreach (int row in document.Children(rows))
            {
                string Text(string key)
                {
                    int child = document.Child(row, key);
                    string value = child < 0 ? null : document.Nodes[child].Value;
                    return string.IsNullOrWhiteSpace(value) ? null : value;
                }

                string cue = Text("cue");
                if (cue != null && int.TryParse(Text("m_iNpcNumber"), out int npc) && npc > 0)
                    yield return new NpcMediaBinding(npc, cue, Text("en"), Text("ru"));
            }
        }
    }
}
