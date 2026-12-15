using UnityEngine;

namespace XRFixIt.Art
{
    [RequireComponent(typeof(Animator))]
    public sealed class ClientHandIK : MonoBehaviour
    {
        [SerializeField] private Transform knockTarget;
        [SerializeField] private Transform handoverTarget;
        private Animator animator;
        private Transform laptop;
        private Transform clientRoot;
        private float rightWeight;
        private float leftWeight;
        private float knockStarted;
        private bool knocking;
        private bool carrying;
        private bool lookAtPlayer;
        private float lookWeight;
        private Camera playerCamera;

        private void Awake() => animator = GetComponent<Animator>();
        public void SetTargets(Transform knock, Transform handover) { knockTarget = knock; handoverTarget = handover; }
        public void SetCarryObject(Transform item, Transform root) { laptop = item; clientRoot = root; }
        public void SetLookAtPlayer(bool value) { lookAtPlayer = value; }
        public void SetIdle() { knocking = false; carrying = false; }
        public void SetKnock() { knocking = true; carrying = laptop != null; knockStarted = Time.time; }
        public void SetCarry() { knocking = false; carrying = laptop != null; }
        public void SetHandover() => SetCarry();

        private void OnAnimatorIK(int layerIndex)
        {
            if (layerIndex != 0) return;
            if (lookAtPlayer && playerCamera == null) playerCamera = Camera.main;
            lookWeight = Mathf.MoveTowards(lookWeight, lookAtPlayer && playerCamera != null ? 1f : 0f, Time.deltaTime * 2f);
            animator.SetLookAtWeight(lookWeight, .15f, .65f, .2f, .6f);
            if (playerCamera != null) animator.SetLookAtPosition(playerCamera.transform.position);
            bool rightActive = (knocking && knockTarget != null) || (carrying && laptop != null);
            bool leftActive = carrying && laptop != null;
            rightWeight = Mathf.MoveTowards(rightWeight, rightActive ? 1f : 0f, Time.deltaTime * 2.5f);
            leftWeight = Mathf.MoveTowards(leftWeight, leftActive ? 1f : 0f, Time.deltaTime * 2.5f);
            animator.SetIKPositionWeight(AvatarIKGoal.RightHand, rightWeight);
            animator.SetIKPositionWeight(AvatarIKGoal.LeftHand, leftWeight);
            animator.SetIKRotationWeight(AvatarIKGoal.RightHand, 0f);
            animator.SetIKRotationWeight(AvatarIKGoal.LeftHand, 0f);
            if (knocking && knockTarget != null)
            {
                float cycle = Mathf.Repeat(Time.time - knockStarted, 2.4f);
                float taps = cycle < .75f ? Mathf.Pow(Mathf.Max(0f, Mathf.Sin(cycle * Mathf.PI * 8f)), 2f) : 0f;
                animator.SetIKPosition(AvatarIKGoal.RightHand, knockTarget.position + knockTarget.forward * (.015f + .025f * taps));
            }
            else if (carrying && laptop != null)
            {
                Vector3 side = clientRoot != null ? clientRoot.right : transform.right;
                animator.SetIKPosition(AvatarIKGoal.RightHand, laptop.position + side * .14f + Vector3.up * .015f);
            }
            if (leftActive)
            {
                Vector3 side = clientRoot != null ? clientRoot.right : transform.right;
                animator.SetIKPosition(AvatarIKGoal.LeftHand, laptop.position - side * .14f + Vector3.up * .015f);
            }
        }
    }
}
