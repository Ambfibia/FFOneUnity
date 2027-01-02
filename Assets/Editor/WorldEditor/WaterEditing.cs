using FFOne.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Kind = FFOne.World.WaterShape.Kind;

namespace FFOne.Editor
{
    static class WaterEditing
    {
        internal static bool Liquid(Kind kind) => kind is Kind.Surface or Kind.River or Kind.Polygon or Kind.Brush;

        static Material MaterialFor(Kind kind, bool infected)
        {
            string guid = kind switch
            {
                Kind.Waterfall => "0f10819174bc91743a99231da4734dac",
                Kind.Foam => "62710f40aeaaf38439caea33bcae8063",
                Kind.Splash => "718ec8cd7a1fd0a4fbdefc722826b6d3",
                _ => infected ? "21d1f572ade4ce54c9dadce87aefe135" : "eb89d2f2b2186f5459db72c3f3f18a7f"
            };
            string path = AssetDatabase.GUIDToAssetPath(guid);
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (!material) throw new System.InvalidOperationException("Missing water material " + guid);
            return material;
        }

        internal static Scene EditingScene(GameObject parent)
        {
            if (parent) return parent.scene;
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            return stage ? stage.scene : SceneManager.GetActiveScene();
        }

        static WaterShape NewShape(Kind kind, GameObject parent, Scene scene, bool infected = false)
        {
            var material = MaterialFor(kind, infected);
            var go = ObjectFactory.CreateGameObject(scene, HideFlags.None, ObjectNames.NicifyVariableName(kind.ToString()));
            GameObjectUtility.SetParentAndAlign(go, parent);
            if (!parent && SceneView.lastActiveSceneView)
                go.transform.position = SceneView.lastActiveSceneView.pivot;
            if (Liquid(kind))
            {
                go.layer = infected ? SurfaceInfection.FusionMatterLayer : SurfaceInfection.WaterLayer;
                go.AddComponent<MeshCollider>();
            }
            go.AddComponent<MeshFilter>();
            var renderer = go.AddComponent<MeshRenderer>();
            var shape = go.AddComponent<WaterShape>();
            shape.Shape = kind;
            shape.FollowRiver = kind == Kind.River;
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return shape;
        }

        internal static WaterShape Create(Kind kind, GameObject parent, bool infected = false, Scene? scene = null)
        {
            var shape = NewShape(kind, parent, scene ?? EditingScene(parent), infected);
            switch (kind)
            {
                case Kind.Polygon:
                    shape.Points = new[] { new Vector3(-4, 0, -4), new Vector3(-4, 0, 4),
                        new Vector3(4, 0, 4), new Vector3(4, 0, -4) };
                    break;
                case Kind.Waterfall:
                    shape.Points = new[] { Vector3.zero, new Vector3(0, -8, 6) };
                    shape.RepeatLength = 10;
                    AddEffects(shape, false);
                    break;
                case Kind.Foam:
                    shape.Width = 1.5f;
                    break;
                case Kind.Splash:
                    shape.Length = shape.Width;
                    break;
            }
            shape.Rebuild();
            Undo.RegisterCreatedObjectUndo(shape.gameObject, "Create " + kind);
            Selection.activeGameObject = shape.gameObject;
            return shape;
        }

        internal static void SetLiquid(WaterShape shape, bool infected)
        {
            const string action = "Change water type";
            var go = shape.gameObject;
            var material = MaterialFor(shape.Shape, infected);
            var renderer = shape.GetComponent<MeshRenderer>();
            if (!go.TryGetComponent<MeshCollider>(out _)) Undo.AddComponent<MeshCollider>(go);
            Undo.RecordObjects(new Object[] { go, renderer }, action);
            go.layer = infected ? SurfaceInfection.FusionMatterLayer : SurfaceInfection.WaterLayer;
            renderer.sharedMaterial = material;
            Record(go);
            Record(renderer);
            shape.Rebuild();
        }

        internal static void Record(Object item)
        {
            if (PrefabUtility.IsPartOfPrefabInstance(item)) PrefabUtility.RecordPrefabInstancePropertyModifications(item);
            EditorUtility.SetDirty(item);
        }

        internal static void Changed(WaterShape shape)
        {
            shape.Rebuild();
            Record(shape);
            if (shape.Shape == Kind.Waterfall) SyncEffects(shape, true);
            SceneView.RepaintAll();
        }

        internal static void AddEffects(WaterShape shape, bool undo = true)
        {
            const string action = "Attach waterfall effects";
            if (undo) Undo.RegisterCompleteObjectUndo(shape, action);
            if (!shape.LinkedSplash)
            {
                shape.LinkedSplash = Create(Kind.Splash);
            }
            if (!shape.LinkedFoam)
            {
                shape.LinkedFoam = Create(Kind.Foam);
            }
            SyncEffects(shape, undo);
            if (undo) Record(shape);

            WaterShape Create(Kind kind)
            {
                var effect = NewShape(kind, shape.gameObject, shape.gameObject.scene);
                if (undo) Undo.RegisterCreatedObjectUndo(effect.gameObject, action);
                return effect;
            }
        }

        static void SyncEffects(WaterShape shape, bool undo)
        {
            if (shape.Points == null || shape.Points.Length < 2) return;
            int last = shape.Points.Length - 1;
            var banks = shape.GetBanks(last);
            var right = shape.GetRight(last);
            float width = banks.x + banks.y;
            var foot = shape.Points[last] + right * ((banks.y - banks.x) * .5f) + Vector3.up * .03f;
            var rotation = Quaternion.LookRotation(Vector3.Cross(right, Vector3.up));
            Update(shape.LinkedSplash, Kind.Splash);
            Update(shape.LinkedFoam, Kind.Foam);

            void Update(WaterShape effect, Kind kind)
            {
                if (!effect || effect.Shape != kind || effect.transform.parent != shape.transform) return;
                if (undo) Undo.RecordObjects(new Object[] { effect, effect.transform }, "Adjust waterfall effects");
                effect.transform.localPosition = foot;
                effect.transform.localRotation = rotation;
                if (kind == Kind.Splash)
                {
                    effect.Width = width * 1.15f;
                    effect.Length = width * .8f;
                }
                else
                {
                    effect.Width = Mathf.Max(.1f, width * .23f);
                    effect.Points = new[] { Vector3.left * (width * .58f), Vector3.right * (width * .58f) };
                }
                effect.Rebuild();
                if (!undo) return;
                Record(effect);
                Record(effect.transform);
            }
        }

        internal static WaterShape Branch(WaterShape source, int index, Vector3 end)
        {
            var transform = source.transform;
            var branch = NewShape(Kind.River, transform.parent ? transform.parent.gameObject : null,
                source.gameObject.scene, source.gameObject.layer == SurfaceInfection.FusionMatterLayer);
            branch.transform.SetLocalPositionAndRotation(transform.localPosition, transform.localRotation);
            branch.transform.localScale = transform.localScale;
            branch.GetComponent<MeshRenderer>().sharedMaterial = source.GetComponent<MeshRenderer>().sharedMaterial;
            branch.Subdivisions = source.Subdivisions;
            branch.Width = source.Width;
            branch.FollowRiver = source.FollowRiver;
            branch.FlowSpeed = source.FlowSpeed;
            branch.RepeatLength = source.RepeatLength;
            branch.Points = new[] { source.Points[index], end };
            branch.Banks = new[] { source.GetBanks(index), source.GetBanks(index) };
            branch.Rebuild();
            Undo.RegisterCreatedObjectUndo(branch.gameObject, "Branch river");
            Selection.activeGameObject = branch.gameObject;
            return branch;
        }

        internal static void SetBanks(WaterShape shape, int index, Vector2 banks)
        {
            Undo.RecordObject(shape, "Adjust water banks");
            System.Array.Resize(ref shape.Banks, shape.Points.Length);
            shape.Banks[index] = Vector2.Max(banks, Vector2.one * .01f);
            Changed(shape);
        }

        internal static void Insert(WaterShape shape, int index, Vector3 point)
        {
            Undo.RecordObject(shape, "Insert water point");
            if (shape.Banks is { Length: > 0 })
            {
                int last = shape.Points.Length - 1;
                System.Array.Resize(ref shape.Banks, last + 1);
                var banks = (shape.GetBanks(Mathf.Max(0, index - 1)) + shape.GetBanks(Mathf.Min(index, last))) * .5f;
                ArrayUtility.Insert(ref shape.Banks, index, banks);
            }
            ArrayUtility.Insert(ref shape.Points, index, point);
            Changed(shape);
        }

        internal static void Remove(WaterShape shape, int index)
        {
            Undo.RecordObject(shape, "Remove water point");
            if (index < (shape.Banks?.Length ?? 0)) ArrayUtility.RemoveAt(ref shape.Banks, index);
            ArrayUtility.RemoveAt(ref shape.Points, index);
            Changed(shape);
        }

        internal static void SetLevel(WaterShape shape, float y)
        {
            var transform = shape.transform;
            Undo.RecordObject(transform, "Move water level");
            var position = transform.position;
            position.y = y;
            transform.position = position;
            Record(transform);
            SceneView.RepaintAll();
        }
    }
}
