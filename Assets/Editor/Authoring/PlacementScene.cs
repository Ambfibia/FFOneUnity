using System;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FFOne.Editor
{
    internal sealed partial class PlacementWindow
    {
        Scene opened;

        Scene CurrentScene => SceneManager.GetSceneByPath(EnvironmentWorldWorkspace.ScenePath(location.Tile.Id));
        Vector3 Center => (location.Tile.Minimum + location.Tile.Maximum) * .5f;

        static SceneView PlacementView()
        {
            var view = SceneView.lastActiveSceneView;
            return view ? view : GetWindow<SceneView>();
        }

        bool OpenScene(bool neighborhood = false, JObject target = null, bool dragging = false)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                Status("Для работы со сценами выйдите из Play Mode.");
                return false;
            }
            try
            {
                string tile = location.Tile.Id;
                bool alreadyOpen = CurrentScene.isLoaded;
                if (neighborhood) EnvironmentWorldWorkspace.OpenNeighborhood(tile);
                else EnvironmentWorldWorkspace.Open(tile);

                // Only retire a clean, single cell opened by this window. Preserve the user's scene setup.
                var scene = CurrentScene;
                if (opened.IsValid() && opened.isLoaded && opened != scene && !opened.isDirty && !neighborhood)
                    EditorSceneManager.CloseScene(opened, true);
                if (opened != scene) opened = !alreadyOpen && !neighborhood ? scene : default;
                var view = PlacementView();
                var focus = target != null ? PlacementData.Position(target) : Center;
                var rotation = Quaternion.Euler(target == null ? 68 : 24, 0, 0);
                if (dragging) view.LookAtDirect(focus, rotation, 310);
                else
                {
                    view.LookAt(focus, rotation, target == null ? 310 : 6);
                    view.Focus();
                }
                UpdateToolbar();
                view.Repaint();
                return true;
            }
            catch (Exception ex)
            {
                Status(ex.Message);
                return false;
            }
        }

        void CloseScene()
        {
            var scene = CurrentScene;
            if (EditorApplication.isPlayingOrWillChangePlaymode || !scene.isLoaded || SceneManager.loadedSceneCount <= 1)
            {
                Status("Можно выгрузить только дополнительную открытую сцену вне Play Mode.");
                return;
            }
            if (scene.isDirty)
            {
                Status("Сначала сохраните изменения сцены в Unity.");
                return;
            }
            if (!EditorSceneManager.CloseScene(scene, true)) return;
            if (opened == scene) opened = default;
            placing = false;
            UpdateToolbar();
            Status($"Сцена {location.Tile.Id} закрыта. Расстановка остаётся в этом окне.");
        }

        void TogglePlacement()
        {
            if (!placing && !PreparePlacement()) return;
            placing = !placing;
            if (placing)
            {
                if (ShowNpcs) markers.value = true;
                PlacementView().Focus();
            }
            UpdateToolbar();
            SceneView.RepaintAll();
        }

        bool Surface(Ray ray, out Vector3 position)
        {
            bool found = FindSurface(ray, data.World, CurrentScene, out var hit);
            position = hit.point;
            return found;
        }

        void AddCenter()
        {
            if (!PreparePlacement()) return;
            bool hit = Surface(new Ray(Center + Vector3.up * 10000, Vector3.down), out var center);
            AddAt(hit ? center : Center);
            if (!hit) Status("В центре нет коллайдера. Добавлено на высоте 0 м, уточните координаты перед сохранением.");
        }

        void Snap(JObject row)
        {
            if (!CurrentScene.isLoaded && !OpenScene(false, row)) return;
            var position = PlacementData.Position(row);
            if (Surface(new Ray(position + Vector3.up * 2, Vector3.down), out var hit))
                Move(row, hit);
            else Status("Под точкой нет коллайдера выбранной сцены.");
        }

        void DuringScene(SceneView view)
        {
            DrawDropPosition(view);
            if (EditorApplication.isPlayingOrWillChangePlaymode || location == null || markers == null ||
                !placing && (!ShowNpcs || !markers.value) || !CurrentScene.isLoaded) return;
            if (placing)
            {
                HandlePlacement();
                return;
            }

            var active = Selected?.Value as JObject;
            foreach (var row in placements)
            {
                if (row == active) continue;
                var position = PlacementData.Position(row);
                if (view.camera.WorldToViewportPoint(position).z < 0) continue;
                float radius = HandleUtility.GetHandleSize(position) * .06f;
                var color = data.Hostiles.Contains((int)row["iNPCType"]) ? new Color(1f, .43f, .24f) : Color.cyan;
                using var scope = new Handles.DrawingScope(color);
                if (!Handles.Button(position, Quaternion.identity, radius, radius, Handles.SphereHandleCap)) continue;
                RefreshRows(row);
                return;
            }

            if (active == null) return;
            Vector3 origin = PlacementData.Position(active);
            float size = HandleUtility.GetHandleSize(origin);
            Quaternion heading = Quaternion.Euler(0, PlacementData.Heading(active), 0);
            using (new Handles.DrawingScope(Color.yellow))
            {
                Handles.Label(origin + Vector3.up * (size * .35f), Selected.Title);
                Handles.DrawLine(origin, origin + heading * Vector3.forward * (size * .8f), 3f);
                EditorGUI.BeginChangeCheck();
                var rotation = Handles.Disc(heading, origin, Vector3.up, size * .7f, false, 1);
                if (EditorGUI.EndChangeCheck()) Rotate(active, Mathf.Round(rotation.eulerAngles.y));
            }
            EditorGUI.BeginChangeCheck();
            var moved = Handles.PositionHandle(origin, Quaternion.identity);
            if (EditorGUI.EndChangeCheck()) Move(active, moved);
        }

        void HandlePlacement()
        {
            var evt = Event.current;
            if (evt.type == EventType.KeyDown && evt.keyCode == KeyCode.Escape)
            {
                TogglePlacement();
                evt.Use();
                return;
            }
            if (evt.alt) return;
            int id = GUIUtility.GetControlID(FocusType.Passive);
            if (evt.type == EventType.Layout) HandleUtility.AddDefaultControl(id);
            if (evt.type != EventType.MouseDown || evt.button != 0 || HandleUtility.nearestControl != id) return;
            if (Surface(HandleUtility.GUIPointToWorldRay(evt.mousePosition), out var hit))
                AddAt(hit);
            else Status("Выберите поверхность с коллайдером в открытом участке.");
            evt.Use();
        }
    }
}
