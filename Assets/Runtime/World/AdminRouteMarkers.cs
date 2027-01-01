using FFOne.Content;
using UnityEngine;
using UnityEngine.Rendering;

namespace FFOne.World
{
    internal sealed class AdminRouteMarkers : MonoBehaviour
    {
        LineRenderer line;
        Material white;
        Font font;

        void Awake()
        {
            white = new Material(ContentAssets.Load<Shader>("ffone/9313a38e461f5e448b11fa1f512b6a82"))
            {
                name = "Route markers"
            };
            white.SetVector("_Color", new Vector4(.25f, .25f, .25f, 1));
            white.SetVector("_Emission", new Vector4(.8f, .8f, .8f, 1));
            white.SetFloat("_Cull", (float)CullMode.Off);
            font = ContentAssets.Load<Font>("fonts/jeffe");
            line = gameObject.AddComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.sharedMaterial = white;
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.startWidth = line.endWidth = .065f;
            line.positionCount = 0;
        }

        internal void AddPoint(Vector3 position, Camera view)
        {
            var center = position + Vector3.up * .25f;
            int index = line.positionCount++;
            line.SetPosition(index, center);
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = "Route point " + (index + 1);
            cube.transform.SetParent(transform, false);
            cube.transform.position = center;
            cube.transform.localScale = Vector3.one * .46f;
            var collider = cube.GetComponent<Collider>();
            collider.enabled = false;
            Destroy(collider);
            var surface = cube.GetComponent<MeshRenderer>();
            surface.sharedMaterial = white;
            surface.shadowCastingMode = ShadowCastingMode.Off;
            surface.receiveShadows = false;

            var pivot = new GameObject("Label pivot").transform;
            pivot.SetParent(cube.transform, false);
            var number = new GameObject("Number").AddComponent<TextMesh>();
            number.transform.SetParent(pivot, false);
            // Keep the text just beyond the cube's half-diagonal at any viewing angle.
            number.transform.localPosition = Vector3.back * .88f;
            number.font = font;
            number.GetComponent<MeshRenderer>().sharedMaterial = font.material;
            number.fontSize = 48;
            number.characterSize = .1f;
            number.anchor = TextAnchor.MiddleCenter;
            number.color = Color.black;
            number.text = (index + 1).ToString();
            WorldBillboard.Attach(pivot, 0, view);
        }

        internal void SetCyclic(bool cyclic) => line.loop = cyclic;

        void OnDestroy()
        {
            if (white) Destroy(white);
        }
    }
}
