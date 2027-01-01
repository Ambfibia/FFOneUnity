using FFOne.World;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace FFOne.Editor
{
    [CustomEditor(typeof(WorldCellLighting))]
    public sealed class WorldCellLightingEditor : UnityEditor.Editor
    {
        readonly BoxBoundsHandle box = new();

        void OnSceneGUI()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorUtility.IsPersistent(target)) return;
            var lighting = (WorldCellLighting)target;
            if (!WorldTileReference.TryParse(lighting.gameObject.scene.name, out var grid)) return;
            var origin = new Vector3(grid.x, 0, grid.y) * WorldTileReference.Size;
            serializedObject.Update();
            var rooms = serializedObject.FindProperty("settings.rooms");
            for (int i = 0; i < rooms.arraySize; i++)
            {
                var room = rooms.GetArrayElementAtIndex(i);
                var property = room.FindPropertyRelative("bounds");
                var bounds = property.boundsValue;
                float exposure = room.FindPropertyRelative("exposure").floatValue;
                box.center = origin + bounds.center;
                box.size = bounds.size;
                box.SetColor(Color.Lerp(Color.cyan, Color.yellow, exposure - 1));
                EditorGUI.BeginChangeCheck();
                box.DrawHandle();
                if (EditorGUI.EndChangeCheck())
                    property.boundsValue = new Bounds(box.center - origin, box.size);
            }
            serializedObject.ApplyModifiedProperties();
        }
    }
}
