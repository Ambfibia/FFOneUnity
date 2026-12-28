using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FFOne.Content;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace FFOne.Editor
{
    /// <summary>Explicitly publish the reviewed server XDT revision without replacing its GUID.</summary>
    public static class InstanceRoutesPublication
    {
        const string Source = "Tools/SourceData/data/tables/xdt.json";
        const string Asset = "Assets/Data/Tables/data/tables/xdt.asset";
        const string AssetGuid = "c635281f5113ba14a9711e00976122f4";
        static string Hash(byte[] bytes)
        { using var hash = SHA256.Create(); return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", ""); }
        public static void Publish()
        {
            string server = Path.GetFullPath("../RustyFusion/tabledata/xdt.json");
            var data = AssetDatabase.LoadAssetAtPath<NativeDataDocument>(Asset);
            if (!data || data.Identity != "data/tables/xdt.json" || AssetDatabase.AssetPathToGUID(Asset) != AssetGuid)
                throw new InvalidDataException("The accepted XDT publication identity has changed.");

            // Compare the serialized values after the same whitespace and escaping
            // normalization used by the native document. Never overwrite local edits.
            var previous = ScriptableObject.CreateInstance<NativeDataDocument>();
            try
            {
                previous.Import(File.ReadAllText(Source));
                if (!string.Equals(previous.ToJson(), data.ToJson(), StringComparison.Ordinal))
                    throw new InvalidDataException("Authored XDT changes require review before server route publication.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(previous);
            }
            byte[] bytes = File.ReadAllBytes(server);
            string json = Encoding.UTF8.GetString(bytes).TrimStart('\ufeff');
            var input = JObject.Parse(json);
            var maps = (JArray)input["m_pInstanceTable"]["m_pInstanceData"];
            var acceptedMaps = (JArray)data.ToToken()["m_pInstanceTable"]["m_pInstanceData"];
            if (!maps.Select(m => (int)m["m_iInstanceNameID"]).OrderBy(n => n).SequenceEqual(
                acceptedMaps.Select(m => (int)m["m_iInstanceNameID"]).OrderBy(n => n)))
                throw new InvalidDataException("Instance route repair cannot change accepted map identities.");
            string merged = XdtModelRoutePublication.PreserveDirectRoutes(json, data.ToJson());
            if (!ReferenceEquals(merged, json)) bytes = Encoding.UTF8.GetBytes(merged);
            Undo.RecordObject(data, "Update XDT routes");
            data.Import(merged);
            File.WriteAllBytes(Source, bytes);
            EditorUtility.SetDirty(data);
            AssetDatabase.SaveAssetIfDirty(data);
            Debug.Log("INSTANCE ROUTE XDT PUBLISHED: " + Hash(bytes));
        }
    }
}
