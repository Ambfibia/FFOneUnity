using UnityEngine;

namespace FFOne.Content
{
    // Apply the nod after animation and before avatar hair follows the head.
    [DefaultExecutionOrder(50), DisallowMultipleComponent]
    internal sealed class NpcDialogueLook : MonoBehaviour
    {
        Transform speaker;
        NativeAvatarPreview player;
        Quaternion? animatedPose;
        float pitch;

        internal static Transform FindHead(Transform[] bones) =>
            System.Array.Find(bones, bone => bone.name is "Bip01 Head" or "Bip01_Head" or "Head");

        internal void Track(Transform speaker, NativeAvatarPreview player)
        {
            this.speaker = speaker;
            this.player = player;
            enabled = true;
        }

        void Update() => RestorePose();

        void LateUpdate()
        {
            if (!speaker || !player || !player.isActiveAndEnabled)
            {
                enabled = false;
                return;
            }
            if (player.Head) Aim(player.Head.position, Time.deltaTime);
        }

        internal void Aim(Vector3 target, float delta)
        {
            var direction = target - transform.position;
            float distance = new Vector2(direction.x, direction.z).magnitude;
            float goal = -Mathf.Atan2(direction.y, distance) * Mathf.Rad2Deg;
            pitch = Mathf.MoveTowards(pitch, Mathf.Clamp(goal, -30, 30), 180 * delta);
            // Head axes vary across rigs. Pitch in the speaker's frame without changing its heading.
            animatedPose = transform.localRotation;
            transform.rotation = Quaternion.AngleAxis(pitch, speaker.right) * transform.rotation;
        }

        void RestorePose()
        {
            if (animatedPose is Quaternion pose) transform.localRotation = pose;
            animatedPose = null;
        }

        void OnDisable()
        {
            RestorePose();
            pitch = 0;
            speaker = null;
            player = null;
        }
    }
}
