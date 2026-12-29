using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
using Entry = FFOne.Editor.EnvironmentLibrary.Entry;

namespace FFOne.Editor
{
    internal sealed partial class PlacementWindow
    {
        const string DragKey = "FFOne.EnvironmentEntry";
        SceneView hoverView;
        RaycastHit hoverHit;
        string hoverTitle;

        void WatchDrop(bool visible)
        {
            SceneView.beforeSceneGui -= HandleDrop;
            Undo.undoRedoEvent -= PlacementUndone;
            if (visible)
            {
                SceneView.beforeSceneGui += HandleDrop;
                Undo.undoRedoEvent += PlacementUndone;
            }
            else ClearHover();
        }

        void PlacementUndone(in UndoRedoInfo info)
        {
            if (location == null || ShowNpcs || info.undoName?.StartsWith(PlacementHierarchy.UndoPrefix, StringComparison.Ordinal) != true) return;
            string name = info.undoName.Substring(PlacementHierarchy.UndoPrefix.Length);
            Status(info.isRedo ? $"Снова на карте · {name}" : $"Размещение отменено · {name}");
        }

        void BindDragSource(VisualElement element, Func<Entry> getEntry)
        {
            Entry pressed = null;
            Vector2 start = default;
            element.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0 || ShowNpcs) return;
                pressed = getEntry();
                if (pressed == null) return;
                start = evt.position;
                element.CapturePointer(evt.pointerId);
            });
            element.RegisterCallback<PointerCaptureOutEvent>(_ => pressed = null);
            element.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (evt.button == 0 && element.HasPointerCapture(evt.pointerId))
                    element.ReleasePointer(evt.pointerId);
            });
            element.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (pressed == null || (evt.pressedButtons & 1) == 0 ||
                    ((Vector2)evt.position - start).sqrMagnitude < 16) return;
                var entry = pressed;
                pressed = null;
                element.ReleasePointer(evt.pointerId);
                if (entry != getEntry()) return;
                evt.StopPropagation();
                StartPlacementDrag(entry);
            });
        }

        void StartPlacementDrag(Entry entry)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || PrefabStageUtility.GetCurrentPrefabStage() != null)
            {
                Status("Вернитесь в сцену карты и выйдите из Play Mode.");
                return;
            }
            if (!LoadPrefab(entry))
            {
                Status($"В проекте отсутствует префаб {entry.Name}.");
                return;
            }
            placing = false;
            if (!CurrentScene.isLoaded && !OpenScene(dragging: true)) return;
            UpdateToolbar();
            // Passing an object reference would also enable Unity's default drop onto a scene root.
            DragAndDrop.PrepareStartDrag();
            DragAndDrop.SetGenericData(DragKey, entry);
            DragAndDrop.StartDrag(entry.Name);
        }

        Entry DraggedEntry()
        {
            if (DragAndDrop.GetGenericData(DragKey) is Entry entry) return entry;
            // Accept direct Project drags only for a single known library prefab.
            var objects = DragAndDrop.objectReferences;
            if (objects.Length != 1 || objects[0] is not GameObject asset ||
                !AssetDatabase.Contains(asset) || asset.transform.parent) return null;
            return library.FindPrefab(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(asset)));
        }

        void HandleDrop(SceneView view)
        {
            var evt = Event.current;
            if (evt.type == EventType.DragExited)
            {
                ClearHover();
                return;
            }
            if (evt.type != EventType.DragUpdated && evt.type != EventType.DragPerform) return;
            if (location == null || ShowNpcs || !CurrentScene.isLoaded || EditorApplication.isPlayingOrWillChangePlaymode ||
                PrefabStageUtility.GetCurrentPrefabStage() != null) return;
            var entry = DraggedEntry();
            if (entry == null) return;

            bool perform = evt.type == EventType.DragPerform;
            var ray = HandleUtility.GUIPointToWorldRay(evt.mousePosition);
            evt.Use();
            if (!FindSurface(ray, data.World, instances ? CurrentScene : default, out var hit))
            {
                DragAndDrop.visualMode = DragAndDropVisualMode.Rejected;
                ClearHover();
                if (perform) Status("Укажите поверхность с коллайдером на открытой карте.");
                return;
            }

            var scene = hit.collider.gameObject.scene;
            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (!perform)
            {
                hoverView = view;
                hoverHit = hit;
                hoverTitle = $"{entry.Name}   ·   {scene.name}";
                view.Repaint();
                return;
            }
            ClearHover();
            if (PlacePrefab(scene, scene.name, entry, LoadPrefab(entry), hit.point)) DragAndDrop.AcceptDrag();
            else DragAndDrop.visualMode = DragAndDropVisualMode.Rejected;
        }

        internal static bool FindSurface(Ray ray, List<PlacementLocation> world, Scene required, out RaycastHit surface)
        {
            foreach (var hit in Physics.RaycastAll(ray, Mathf.Infinity, Physics.DefaultRaycastLayers,
                         QueryTriggerInteraction.Ignore).OrderBy(h => h.distance))
            {
                var scene = hit.collider.gameObject.scene;
                if (required.IsValid() && scene != required) continue;
                string id = scene.name;
                if (!world.Any(l => l.Tile.Id == id) || scene.path != EnvironmentWorldWorkspace.ScenePath(id)) continue;
                surface = hit;
                return true;
            }
            surface = default;
            return false;
        }

        void ClearHover()
        {
            if (hoverView) hoverView.Repaint();
            hoverView = null;
            hoverHit = default;
        }

        void DrawDropPosition(SceneView view)
        {
            if (view != hoverView || Event.current.type != EventType.Repaint || !hoverHit.collider) return;
            var point = hoverHit.point;
            var normal = hoverHit.normal;
            float size = HandleUtility.GetHandleSize(point);
            using var scope = new Handles.DrawingScope(Color.cyan);
            Handles.DrawWireDisc(point, normal, size * .2f, 3f);
            Handles.DrawLine(point, point + normal * size * .35f, 3f);
            Handles.Label(point + normal * size * .4f, hoverTitle);
        }

        bool PlacePrefab(Scene scene, string id, Entry entry, GameObject model, Vector3 position)
        {
            try
            {
                var placed = PlacementHierarchy.Place(scene, id, entry, model, position);
                Status($"{id} / {placed.transform.parent.name} / {placed.name}   ·   Ctrl+Z — отменить");
                return true;
            }
            catch (Exception ex)
            {
                Status(ex.Message);
                return false;
            }
        }
    }
}
