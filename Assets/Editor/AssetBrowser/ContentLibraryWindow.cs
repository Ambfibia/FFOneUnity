using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace FFOne.Editor
{
    /// <summary>Lazy, GUID-based browser of published prefabs. Source meshes are not cards.</summary>
    public sealed class ContentLibraryWindow : EditorWindow
    {
        string[] entries = Array.Empty<string>(), filtered = Array.Empty<string>();
        string query="";
        int category, page;
        bool technical;
        Vector2 scroll;
        static readonly string[] Categories =
        {
            "All", "Environment", "Environment/Interactive", "Environment/Vehicles",
            "Characters", "Characters/Player", "Characters/Player/Base",
            "Characters/Player/Base/Male", "Characters/Player/Base/Female",
            "Characters/Player/Equipment", "Characters/Player/Equipment/Tops", "Characters/Player/Equipment/Bottoms",
            "Characters/Player/Equipment/Shoes", "Characters/Player/Equipment/Headwear",
            "Characters/Player/Equipment/Facewear", "Characters/Player/Equipment/Facewear/Glasses",
            "Characters/Player/Equipment/Facewear/Goggles", "Characters/Player/Equipment/Facewear/Masks",
            "Characters/Player/Equipment/Back", "Characters/Player/Equipment/Weapons",
            "Characters/Player/Vehicles", "Characters/Player/Traversal", "VFX"
        };
        const int PageSize=48;
        [MenuItem("FFOne/Content/Asset Browser",priority=0)]
        public static void Open() => GetWindow<ContentLibraryWindow>("Asset Browser");
        void OnEnable()
        {
            entries = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/Environment", "Assets/Characters", "Assets/VFX" })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => path, StringComparer.Ordinal).ToArray();
            Filter();
        }
        void Filter()
        {
            filtered = entries.Where(path => (category == 0 || path.StartsWith("Assets/" + Categories[category] + "/", StringComparison.Ordinal))
                && (technical || !(path.Contains("/Technical/") || path.Contains(".collision.") || EnvironmentAssetRules.IsCollider(path)))
                && (string.IsNullOrWhiteSpace(query) || path.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)).ToArray();
            page=0;
        }
        void OnGUI()
        {
            EditorGUILayout.LabelField("Published game objects",EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("Drag a prefab into the scene. Technical parts are hidden by default. The Environment Library contains assembled environment cards and manual classification.",MessageType.Info);
            EditorGUI.BeginChangeCheck();
            using(new EditorGUILayout.HorizontalScope())
            {
                query=EditorGUILayout.TextField(query,EditorStyles.toolbarSearchField);
                category = EditorGUILayout.Popup(category, Categories, GUILayout.Width(245));
                technical=GUILayout.Toggle(technical,"Technical parts",GUILayout.Width(115));
            }
            if(EditorGUI.EndChangeCheck())Filter();
            using(new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(filtered.Length+" prefabs");
                if(GUILayout.Button("Environment Library"))EnvironmentLibraryWindow.Open();
                if(GUILayout.Button("World Editor"))EnvironmentWorldWorkspaceWindow.Open();
            }
            int pages=Math.Max(1,(filtered.Length+PageSize-1)/PageSize);
            using(new EditorGUILayout.HorizontalScope())
            {
                using(new EditorGUI.DisabledScope(page==0))if(GUILayout.Button("Previous"))page--;
                GUILayout.Label((page+1)+" / "+pages,GUILayout.Width(90));
                using(new EditorGUI.DisabledScope(page+1>=pages))if(GUILayout.Button("Next"))page++;
            }
            scroll=EditorGUILayout.BeginScrollView(scroll);
            foreach(var entry in filtered.Skip(page*PageSize).Take(PageSize))
            {
                var prefab=AssetDatabase.LoadAssetAtPath<GameObject>(entry);
                using(new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                {
                    var preview=prefab ? AssetPreview.GetAssetPreview(prefab) ?? AssetPreview.GetMiniThumbnail(prefab) : null;
                    Rect image=GUILayoutUtility.GetRect(64,64,GUILayout.Width(64));
                    if(preview)GUI.DrawTexture(image,preview,ScaleMode.ScaleToFit);
                    string owner=entry.Replace("Assets/","").Replace("/Prefabs/"," / ");
                    using(new EditorGUILayout.VerticalScope())
                    {
                        GUILayout.Label(owner,EditorStyles.wordWrappedLabel);
                        if(GUILayout.Button("Inspect",GUILayout.Width(80))){ Selection.activeObject=prefab; EditorGUIUtility.PingObject(prefab); }
                    }
                    if(prefab && Event.current.type==EventType.MouseDrag && image.Contains(Event.current.mousePosition))
                    { DragAndDrop.PrepareStartDrag(); DragAndDrop.objectReferences=new UnityEngine.Object[]{prefab}; DragAndDrop.StartDrag(prefab.name); Event.current.Use(); }
                }
            }
            EditorGUILayout.EndScrollView();
            if(AssetPreview.IsLoadingAssetPreviews())Repaint();
        }
    }
}
