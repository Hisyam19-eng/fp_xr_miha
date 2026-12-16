using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Filtering;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace XRFixIt.XR
{
    /// <summary>
    /// XRIT hover + select filter that restricts physical interaction/grabbing to a realistic arm-reach
    /// distance from the player's actual hand/controller transform, preventing cross-room telekinetic grabs.
    /// Already-selected interactables remain held smoothly without accidental drop.
    /// </summary>
    public sealed class MaxInteractionDistanceFilter : IXRHoverFilter, IXRSelectFilter
    {
        private readonly float maxDistance;
        private readonly Collider primaryCollider;

        public MaxInteractionDistanceFilter(float maxDistance, Collider primaryCollider = null)
        {
            this.maxDistance = Mathf.Max(0.15f, maxDistance);
            this.primaryCollider = primaryCollider;
        }

        public bool canProcess => true;

        /// <summary>Maximum allowed world-space distance (in meters) between hand/controller and object.</summary>
        public float MaxDistance => maxDistance;

        /// <summary>Attaches a new distance filter to both hover and select filter lists of <paramref name="interactable"/>.</summary>
        public static MaxInteractionDistanceFilter AttachTo(
            XRBaseInteractable interactable,
            float maxDistance,
            Collider primaryCollider = null)
        {
            if (interactable == null) return null;
            var filter = new MaxInteractionDistanceFilter(maxDistance, primaryCollider);
            interactable.hoverFilters.Add(filter);
            interactable.selectFilters.Add(filter);
            return filter;
        }

        /// <summary>Removes <paramref name="filter"/> cleanly from <paramref name="interactable"/>.</summary>
        public static void DetachFrom(XRBaseInteractable interactable, MaxInteractionDistanceFilter filter)
        {
            if (interactable == null || filter == null) return;
            interactable.hoverFilters.Remove(filter);
            interactable.selectFilters.Remove(filter);
        }

        /// <summary>Returns true when <paramref name="handWorldPos"/> is within <see cref="MaxDistance"/> of the target.</summary>
        public bool IsWithinRange(Vector3 handWorldPos, Transform targetTransform)
        {
            if (targetTransform == null) return false;
            Vector3 targetPoint = ResolveClosestTargetPoint(handWorldPos, targetTransform);
            return (targetPoint - handWorldPos).sqrMagnitude <= maxDistance * maxDistance;
        }

        public bool Process(IXRHoverInteractor interactor, IXRHoverInteractable interactable)
        {
            if (interactor == null || interactable == null) return false;
            if (interactor is IXRSelectInteractor selectInteractor &&
                interactable is IXRSelectInteractable selectInteractable &&
                IsCurrentlySelectedBy(selectInteractor, selectInteractable))
            {
                return true;
            }

            return IsWithinRange(interactor.transform.position, interactable.transform);
        }

        public bool Process(IXRSelectInteractor interactor, IXRSelectInteractable interactable)
        {
            if (interactor == null || interactable == null) return false;

            // Never drop an object the player is already holding.
            if (IsCurrentlySelectedBy(interactor, interactable))
            {
                return true;
            }

            return IsWithinRange(interactor.transform.position, interactable.transform);
        }

        private static bool IsCurrentlySelectedBy(IXRSelectInteractor interactor, IXRSelectInteractable interactable)
        {
            var selecting = interactable.interactorsSelecting;
            if (selecting == null) return false;
            for (int i = 0; i < selecting.Count; i++)
            {
                if (ReferenceEquals(selecting[i], interactor)) return true;
            }
            return false;
        }

        private Vector3 ResolveClosestTargetPoint(Vector3 handPos, Transform targetTransform)
        {
            if (primaryCollider != null && primaryCollider.enabled)
            {
                if (primaryCollider is BoxCollider || primaryCollider is SphereCollider ||
                    primaryCollider is CapsuleCollider || (primaryCollider is MeshCollider mc && mc.convex))
                {
                    return primaryCollider.ClosestPoint(handPos);
                }
                return primaryCollider.bounds.ClosestPoint(handPos);
            }

            return targetTransform.position;
        }
    }
}
