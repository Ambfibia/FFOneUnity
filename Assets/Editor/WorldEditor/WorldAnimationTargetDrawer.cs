using FFOne.World;
using UnityEditor;
using UnityEngine;

namespace FFOne.Editor
{
    [CustomPropertyDrawer(typeof(WorldSceneAnimation.Target))]
    sealed class WorldAnimationTargetDrawer : PropertyDrawer
    {
        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            float line = EditorGUIUtility.singleLineHeight;
            if (!property.isExpanded) return line;
            return 2 * (line + EditorGUIUtility.standardVerticalSpacing) +
                EditorGUI.GetPropertyHeight(property.FindPropertyRelative("Models"), true);
        }

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            EditorGUI.BeginProperty(position, label, property);
            var slot = property.FindPropertyRelative("Slot");
            var path = property.FindPropertyRelative("Path");
            var clip = property.serializedObject.FindProperty("Clip").objectReferenceValue as WorldAnimationClip;
            var row = new Rect(position.x, position.y, position.width, EditorGUIUtility.singleLineHeight);
            var foldout = row;
            foldout.width = EditorGUIUtility.labelWidth;
            property.isExpanded = EditorGUI.Foldout(foldout, property.isExpanded, label, true);
            var selection = row;
            selection.xMin = foldout.xMax;
            if (clip && clip.TargetPaths.Length > 0)
            {
                // A path and its channel index must always change together.
                int current = slot.intValue;
                if ((uint)current >= clip.TargetPaths.Length || clip.TargetPaths[current] != path.stringValue)
                    current = -1;
                EditorGUI.BeginChangeCheck();
                int index = EditorGUI.Popup(selection, current, clip.TargetPaths);
                if (EditorGUI.EndChangeCheck() && index >= 0)
                {
                    slot.intValue = index;
                    path.stringValue = clip.TargetPaths[index];
                }
            }
            else EditorGUI.LabelField(selection, "Select a clip first");
            if (property.isExpanded)
            {
                EditorGUI.indentLevel++;
                row.y += row.height + EditorGUIUtility.standardVerticalSpacing;
                EditorGUI.PropertyField(row, property.FindPropertyRelative("Billboard"));
                row.y += row.height + EditorGUIUtility.standardVerticalSpacing;
                row.height = position.yMax - row.y;
                EditorGUI.PropertyField(row, property.FindPropertyRelative("Models"), true);
                EditorGUI.indentLevel--;
            }
            EditorGUI.EndProperty();
        }
    }
}
