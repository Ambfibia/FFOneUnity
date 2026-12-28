using FFOne.Content;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    internal struct NanoCooldown
    {
        int nano, skill;
        float until, duration;

        internal void Start(int nanoId, int skillId, float seconds, float now)
        {
            nano = nanoId;
            skill = skillId;
            duration = seconds;
            until = now + seconds;
        }

        internal float Remaining(int nanoId, int skillId, float now)
        {
            if (nano != nanoId || skill != skillId || now >= until || duration <= 0)
            {
                this = default;
                return 0;
            }
            return Mathf.Clamp01((until - now) / duration);
        }
    }

    internal sealed class NanoCooldownOverlay
    {
        const string Art = "ui/en/gameplay/nano/skill/cooldown/";
        readonly VisualElement view;
        readonly Texture2D[] slices = new Texture2D[8];
        float fraction;

        internal static string Address(int index) => Art + (index == 7 ? "CoolTime_00" : "cooltime0" + (index + 1));

        internal NanoCooldownOverlay(VisualElement root, string role)
        {
            view = FFView.RequireClass<VisualElement>(root, "ff-nano-cooldown-" + role);
            view.generateVisualContent += Paint;
        }

        internal void Set(float value)
        {
            if (fraction == value) return;
            if (value > 0 && !slices[0])
                for (int i = 0; i < slices.Length; i++) slices[i] = ContentAssets.Load<Texture2D>(Address(i));
            fraction = value;
            view.MarkDirtyRepaint();
        }

        // cnNanoWheel draws two overlapping coarse slices, then five-degree rays near expiry.
        void Paint(MeshGenerationContext context)
        {
            if (fraction <= 0) return;
            int sector = Mathf.FloorToInt(fraction * 7) - 1;
            float degrees = fraction * 360 - sector * 45;
            if (fraction > .125f && sector >= 0)
            {
                Slice(context, slices[Mathf.Max(1, sector)], 0);
                Slice(context, slices[Mathf.Min(6, sector + 1)], degrees - 45);
            }
            else
            {
                int count = Mathf.Min(19, Mathf.FloorToInt(degrees / 5));
                for (int i = 0; i < count; i++) Slice(context, slices[7], i * 5);
            }
        }

        void Slice(MeshGenerationContext context, Texture2D texture, float angle)
        {
            if (!texture) return;
            var mesh = context.Allocate(4, 6, texture);
            var rect = view.contentRect;
            var rotation = Quaternion.AngleAxis(angle, Vector3.forward);
            void Corner(float x, float y)
            {
                Vector3 point = (Vector3)rect.center + rotation * new Vector3((x - .5f) * rect.width, (y - .5f) * rect.height, 0);
                point.z = Vertex.nearZ;
                mesh.SetNextVertex(new Vertex { position = point, tint = Color.white, uv = new Vector2(x, 1 - y) });
            }
            Corner(0, 0); Corner(1, 0); Corner(1, 1); Corner(0, 1);
            mesh.SetNextIndex(0); mesh.SetNextIndex(1); mesh.SetNextIndex(2);
            mesh.SetNextIndex(2); mesh.SetNextIndex(3); mesh.SetNextIndex(0);
        }
    }
}
