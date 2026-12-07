using UnityEngine;

namespace Unity.MP_FPS
{
    public sealed class WizardCastLayerBlend : StateMachineBehaviour
    {
        private static readonly int Ready = Animator.StringToHash("Ready");

        public override void OnStateEnter(Animator animator, AnimatorStateInfo stateInfo, int layerIndex)
        {
            ApplyWeight(animator, layerIndex);
        }

        public override void OnStateUpdate(Animator animator, AnimatorStateInfo stateInfo, int layerIndex)
        {
            ApplyWeight(animator, layerIndex);
        }

        private static void ApplyWeight(Animator animator, int layerIndex)
        {
            float currentWeight = animator.GetCurrentAnimatorStateInfo(layerIndex).shortNameHash == Ready ? 0f : 1f;
            if (animator.IsInTransition(layerIndex))
            {
                float nextWeight = animator.GetNextAnimatorStateInfo(layerIndex).shortNameHash == Ready ? 0f : 1f;
                float progress = Mathf.Clamp01(animator.GetAnimatorTransitionInfo(layerIndex).normalizedTime);
                currentWeight = Mathf.Lerp(currentWeight, nextWeight, progress);
            }

            animator.SetLayerWeight(layerIndex, currentWeight);
        }
    }
}
