using UnityEngine;

namespace Unity.MP_FPS
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Animator))]
    [DefaultExecutionOrder(100)]
    public sealed class FirstPersonSleeveAim : MonoBehaviour
    {
        private sealed class Sleeve
        {
            private readonly Transform m_Elbow;
            private readonly Transform m_Wrist;
            private readonly Transform m_Bone;
            private readonly Quaternion m_RestRotation;
            private readonly Vector3 m_RestPositionPerArmLength;
            private Vector3 m_PreviousUp;

            public Sleeve(Transform elbow, Transform wrist, Transform bone, Vector3 restUp)
            {
                m_Elbow = elbow;
                m_Wrist = wrist;
                m_Bone = bone;
                m_PreviousUp = restUp;
                var forearm = wrist.position - elbow.position;
                var inverseFrame = Quaternion.Inverse(Quaternion.LookRotation(forearm, restUp));
                m_RestRotation = inverseFrame * bone.rotation;
                m_RestPositionPerArmLength = (inverseFrame * (bone.position - elbow.position)) / forearm.magnitude;
            }

            public void Apply(float deltaTime)
            {
                var direction = m_Wrist.position - m_Elbow.position;
                if (direction.sqrMagnitude < 1e-8f)
                    return;

                float armLength = direction.magnitude;
                direction /= armLength;
                var worldUp = Vector3.ProjectOnPlane(Vector3.up, direction);
                var previousUp = Vector3.ProjectOnPlane(m_PreviousUp, direction);
                // Gravity has no roll direction when the forearm points vertically.
                if (previousUp.sqrMagnitude < 1e-6f)
                    previousUp = worldUp.sqrMagnitude > 1e-6f
                        ? worldUp
                        : Vector3.ProjectOnPlane(Vector3.forward, direction);

                var up = previousUp.normalized;
                if (worldUp.sqrMagnitude > 0.0025f)
                {
                    // Limit the roll when passing through vertical to avoid flipping the cuff.
                    float roll = Vector3.SignedAngle(up, worldUp, direction);
                    float maxRoll = 720f * deltaTime;
                    up = Quaternion.AngleAxis(Mathf.Clamp(roll, -maxRoll, maxRoll), direction) * up;
                }

                var frame = Quaternion.LookRotation(direction, up);
                // Carry the cuff's rest offset with the forearm, including viewmodel scale changes.
                m_Bone.SetPositionAndRotation(
                    m_Elbow.position + frame * (m_RestPositionPerArmLength * armLength),
                    frame * m_RestRotation);
                m_PreviousUp = up;
            }
        }

        private Sleeve m_Left;
        private Sleeve m_Right;

        private void Awake()
        {
            var animator = GetComponent<Animator>();
            if (!animator.isHuman)
                return;

            var renderers = GetComponentsInChildren<SkinnedMeshRenderer>(true);
            m_Left = Bind(animator, renderers, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, "RobeArmMiddle.L");
            m_Right = Bind(animator, renderers, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, "RobeArmMiddle.R");
            if (m_Left == null || m_Right == null)
                Debug.LogWarning("Could not bind both first-person robe sleeves to the Humanoid arms.", this);
        }

        private Sleeve Bind(Animator animator, SkinnedMeshRenderer[] renderers, HumanBodyBones lowerArm,
            HumanBodyBones hand, string sleeveName)
        {
            var elbow = animator.GetBoneTransform(lowerArm);
            var wrist = animator.GetBoneTransform(hand);
            var sleeve = FindSkinBone(renderers, sleeveName);
            if (!elbow || !wrist || !sleeve || elbow.IsChildOf(sleeve) || wrist.IsChildOf(sleeve) ||
                (wrist.position - elbow.position).sqrMagnitude < 1e-8f)
                return null;

            // Preserve the imported sleeve angle and mirrored bone axes in the reference pose.
            return new Sleeve(elbow, wrist, sleeve, transform.up);
        }

        private static Transform FindSkinBone(SkinnedMeshRenderer[] renderers, string boneName)
        {
            // The exported sleeve mesh can have the same name as its deform bone.
            foreach (var renderer in renderers)
            {
                var bone = System.Array.Find(renderer.bones, candidate => candidate && candidate.name == boneName);
                if (bone)
                    return bone;
            }
            return null;
        }

        private void LateUpdate()
        {
            m_Left?.Apply(Time.deltaTime);
            m_Right?.Apply(Time.deltaTime);
        }
    }
}
