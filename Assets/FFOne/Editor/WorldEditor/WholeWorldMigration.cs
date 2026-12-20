using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.Content;
using FFOne.World;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FFOne.Editor
{
    public static class WholeWorldMigration
    {
        public const string Receipt="Tools/ContentMigration/whole-world-scenes.json";
        public const string DemoPath="Assets/FFOne/Scenes/Development/WorldOverview.unity";
        public static WorldCatalog Catalog => AssetDatabase.LoadAssetAtPath<WorldCatalog>(EnvironmentWorldWorkspace.WorldPath);
        public static void Write(string path,object value)
        {
            string temporary=path+".tmp";
            File.WriteAllText(temporary,JsonConvert.SerializeObject(value,Formatting.Indented));
            if(File.Exists(path))File.Replace(temporary,path,null);else File.Move(temporary,path);
        }
        public static void Prepare()
        {
            if(!Application.isBatchMode)throw new InvalidOperationException("Use batch mode for whole-world migration.");
            EditorSceneManager.OpenScene(WorldDistrictAcceptance.DemoPath);
            var rows=File.Exists(Receipt) ? JArray.Parse(File.ReadAllText(Receipt)) : new JArray();
            var ids=Catalog.Tiles.OrderBy(t=>t.Z).ThenBy(t=>t.X).Select(t=>t.Id).ToArray();
            if(ids.Length!=170)throw new InvalidDataException("Expected 170 accepted tiles");
            foreach(string id in ids)
            {
                string path=EnvironmentWorldWorkspace.ScenePath(id);
                var row=rows.FirstOrDefault(r=>(string)r["id"]==id);
                if(row==null)
                {
                    if (!File.Exists(path) || !File.Exists(EnvironmentWorldWorkspace.DefinitionPath(id)))
                        throw new InvalidDataException("Missing authored cell: " + id);
                    string before = EnvironmentWorldWorkspace.Hash(path);
                    row = JObject.FromObject(new { id, kind = "preserved-existing", beforeSha256 = before,
                        acceptedSha256 = before, guid = AssetDatabase.AssetPathToGUID(path) });
                    rows.Add(row);Write(Receipt,rows);
                }
                EnvironmentWorldWorkspace.Publish(id);
                ValidateCell(id);
                Debug.Log("WHOLE WORLD PREPARED "+id+" "+row["kind"]);
                EditorUtility.UnloadUnusedAssetsImmediate();GC.Collect();
            }
            if(!File.Exists(DemoPath))
            {
                var scene=EditorSceneManager.OpenScene(WorldDistrictAcceptance.DemoPath);
                var stream=UnityEngine.Object.FindAnyObjectByType<WorldStreamer>();
                stream.CatalogOverride=null;stream.CatalogAddress="World/Catalog";
                EditorSceneManager.SaveScene(scene,DemoPath,true);
            }
            AssetDatabase.SaveAssets();ContentLayoutSetup.Rebuild();
            Debug.Log("WHOLE WORLD PREPARATION PASSED: "+ids.Length);
        }
        public static void ValidateCell(string id)
        {
            string path=EnvironmentWorldWorkspace.ScenePath(id),hash=EnvironmentWorldWorkspace.Hash(path);
            EnvironmentCellBinding.Read(id, cell =>
            {
                var roots = cell.gameObject.scene.GetRootGameObjects();
                if(roots[0].GetComponentsInChildren<Camera>(true).Any(c=>c.enabled))throw new InvalidDataException("Active cell camera: "+id);
                foreach(var renderer in roots[0].GetComponentsInChildren<Renderer>(true))
                    if(renderer.sharedMaterials.Any(m=>!m))throw new InvalidDataException("Missing material: "+id+"/"+renderer.name);
                if(AssetDatabase.AssetPathToGUID(path)!=cell.Definition.SceneAddress.Substring("ffone/".Length))throw new InvalidDataException("Scene GUID mismatch: "+id);
                return true;
            });
            if(EnvironmentWorldWorkspace.Hash(path)!=hash)throw new InvalidDataException("Read-only reopening changed scene: "+id);
        }
        [MenuItem("FFOne/World/Open Whole World Workspace")]
        public static void OpenWorkspace()
        {
            if(!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())return;
            EditorSceneManager.OpenScene(DemoPath);
            EnvironmentWorldWorkspace.OpenNeighborhood("map_03_05");
            EnvironmentWorldWorkspaceWindow.Open();
        }
        public static void Build()
        {
            ContentLayoutSetup.Rebuild();
            foreach(var tile in Catalog.Tiles)
            {
                var entry=AddressableAssetSettingsDefaultObject.Settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(EnvironmentWorldWorkspace.ScenePath(tile.Id)));
                if(string.IsNullOrEmpty(tile.SceneAddress) || entry==null || entry.address!=tile.SceneAddress)throw new InvalidDataException("Unpublished cell "+tile.Id);
            }
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);EditorUtility.UnloadUnusedAssetsImmediate();GC.Collect();
            UnityEditor.AddressableAssets.Settings.ProjectConfigData.GenerateBuildLayout=true;
            UnityEditor.AddressableAssets.Settings.ProjectConfigData.BuildLayoutReportFileFormat=UnityEditor.AddressableAssets.Settings.ProjectConfigData.ReportFileFormat.JSON;
            AddressableAssetSettings.BuildPlayerContent(out var content);
            if(!string.IsNullOrEmpty(content.Error))throw new InvalidOperationException(content.Error);
            BuildPlayerOnly();
        }
        public static void BuildPlayerOnly()
        {
            var settings=AddressableAssetSettingsDefaultObject.Settings;var previous=settings.BuildAddressablesWithPlayerBuild;
            try
            {
                settings.BuildAddressablesWithPlayerBuild=AddressableAssetSettings.PlayerBuildOption.DoNotBuildWithPlayer;
                EditorUtility.UnloadUnusedAssetsImmediate();GC.Collect();Directory.CreateDirectory("Builds/WholeWorld/Windows");
                var report=BuildPipeline.BuildPlayer(new BuildPlayerOptions{scenes=new[]{"Assets/FFOne/Scenes/Bootstrap/Main.unity",WorldDistrictAcceptance.DemoPath,DemoPath},target=BuildTarget.StandaloneWindows64,locationPathName="Builds/WholeWorld/Windows/FFOne.exe",options=BuildOptions.Development});
                Write("Tools/ContentMigration/whole-world-build.json",new{result=report.summary.result.ToString(),bytes=report.summary.totalSize,errors=report.summary.totalErrors,warnings=report.summary.totalWarnings});
                if(report.summary.result!=UnityEditor.Build.Reporting.BuildResult.Succeeded)throw new InvalidOperationException("World build failed");
                File.WriteAllText("Builds/WholeWorld/Windows/OpenWorld.cmd","@echo off\r\n\"%~dp0FFOne.exe\" --whole-world-demo %*\r\n");
            }
            finally{settings.BuildAddressablesWithPlayerBuild=previous;EditorUtility.SetDirty(settings);AssetDatabase.SaveAssets();}
        }
    }
}
