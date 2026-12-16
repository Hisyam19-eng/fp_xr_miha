using System.Collections.Generic;
using UnityEngine;

namespace XRFixIt.XR
{
    /// <summary>
    /// Procedural metallic magnetic screw dish placed on the desk beside the laptop.
    /// Organizes unscrewed screws cleanly into interior slots and highlights its rim when
    /// a screw is ready to be dropped from the screwdriver tip.
    /// </summary>
    [DisallowMultipleComponent]
    public class ScrewTrayDish : MonoBehaviour
    {
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

        [Header("Tray Dimensions")]
        [SerializeField] private float width = 0.168f;
        [SerializeField] private float depth = 0.118f;
        [SerializeField] private float wallHeight = 0.014f;
        [SerializeField] private float wallThickness = 0.006f;
        [SerializeField] private float floorThickness = 0.004f;
        [SerializeField] private int columns = 6;
        [SerializeField] private int rows = 4;

        [Header("Visuals")]
        [SerializeField] private Color bodyColor = new Color(0.15f, 0.17f, 0.20f, 1f);
        [SerializeField] private Color matColor = new Color(0.09f, 0.11f, 0.13f, 1f);
        [SerializeField] private Color accentColor = new Color(0.22f, 0.78f, 0.86f, 1f);
        [SerializeField] private Color activeGlowEmission = new Color(0.14f, 0.55f, 0.65f, 1f);

        private readonly List<LaptopDisassemblyPart> slots = new List<LaptopDisassemblyPart>();
        private readonly List<Renderer> rimRenderers = new List<Renderer>();
        private MaterialPropertyBlock propertyBlock;
        private bool builtVisuals;
        private bool dropHighlighted;

        /// <summary>World-space Y height of the tray's interior resting floor.</summary>
        public float FloorWorldY => transform.position.y + floorThickness + 0.0015f;

        private void Awake()
        {
            propertyBlock = new MaterialPropertyBlock();
            BuildVisualsIfNeeded();
        }

        /// <summary>Ensures the tray geometry exists immediately when created at runtime.</summary>
        public void BuildVisualsIfNeeded()
        {
            if (builtVisuals) return;
            builtVisuals = true;

            Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            Material bodyMat = CreateMat(shader, bodyColor, 0.65f, 0.45f);
            Material matSurface = CreateMat(shader, matColor, 0.15f, 0.25f);
            Material accentMat = CreateMat(shader, accentColor, 0.35f, 0.65f);

            // Base plate flush with desk surface (y = 0 -> floorThickness)
            CreateBox("Tray_Base", new Vector3(0f, floorThickness * 0.5f, 0f),
                new Vector3(width, floorThickness, depth), bodyMat, addCollider: true);

            // Inner magnetic mat
            CreateBox("Tray_Mat", new Vector3(0f, floorThickness + 0.0005f, 0f),
                new Vector3(width - wallThickness * 2.2f, 0.001f, depth - wallThickness * 2.2f), matSurface, addCollider: false);

            // Raised rim walls around the dish
            float halfW = (width - wallThickness) * 0.5f;
            float halfD = (depth - wallThickness) * 0.5f;
            float wallCenterY = wallHeight * 0.5f;

            rimRenderers.Add(CreateBox("Rim_North", new Vector3(0f, wallCenterY, halfD),
                new Vector3(width, wallHeight, wallThickness), bodyMat, addCollider: true));
            rimRenderers.Add(CreateBox("Rim_South", new Vector3(0f, wallCenterY, -halfD),
                new Vector3(width, wallHeight, wallThickness), bodyMat, addCollider: true));
            rimRenderers.Add(CreateBox("Rim_East", new Vector3(halfW, wallCenterY, 0f),
                new Vector3(wallThickness, wallHeight, depth - wallThickness * 2f), bodyMat, addCollider: true));
            rimRenderers.Add(CreateBox("Rim_West", new Vector3(-halfW, wallCenterY, 0f),
                new Vector3(wallThickness, wallHeight, depth - wallThickness * 2f), bodyMat, addCollider: true));

            // Thin cyan magnetic accent strip along the top rim
            float stripY = wallHeight + 0.0006f;
            rimRenderers.Add(CreateBox("Accent_North", new Vector3(0f, stripY, halfD),
                new Vector3(width, 0.0012f, wallThickness * 0.55f), accentMat, addCollider: false));
            rimRenderers.Add(CreateBox("Accent_South", new Vector3(0f, stripY, -halfD),
                new Vector3(width, 0.0012f, wallThickness * 0.55f), accentMat, addCollider: false));
            rimRenderers.Add(CreateBox("Accent_East", new Vector3(halfW, stripY, 0f),
                new Vector3(wallThickness * 0.55f, 0.0012f, depth), accentMat, addCollider: false));
            rimRenderers.Add(CreateBox("Accent_West", new Vector3(-halfW, stripY, 0f),
                new Vector3(wallThickness * 0.55f, 0.0012f, depth), accentMat, addCollider: false));
        }

        /// <summary>True when <paramref name="worldPos"/> is hovering over or close to the screw tray.</summary>
        public bool IsPointOverTray(Vector3 worldPos, float horizontalPadding = 0.045f, float maxHeightAbove = 0.095f)
        {
            Vector3 local = transform.InverseTransformPoint(worldPos);
            bool inX = Mathf.Abs(local.x) <= width * 0.5f + horizontalPadding;
            bool inZ = Mathf.Abs(local.z) <= depth * 0.5f + horizontalPadding;
            bool inY = local.y >= -0.04f && local.y <= wallHeight + maxHeightAbove;
            return inX && inZ && inY;
        }

        /// <summary>Allocates a tidy slot inside the tray and returns its world-space center.</summary>
        public Vector3 AllocateSlotWorldPosition(LaptopDisassemblyPart screw)
        {
            int idx = slots.IndexOf(screw);
            if (idx < 0)
            {
                for (int i = 0; i < slots.Count; i++)
                {
                    if (slots[i] == null)
                    {
                        slots[i] = screw;
                        idx = i;
                        break;
                    }
                }
                if (idx < 0)
                {
                    idx = slots.Count;
                    slots.Add(screw);
                }
            }

            int cols = Mathf.Max(1, columns);
            int maxRows = Mathf.Max(1, rows);
            int col = idx % cols;
            int row = idx / cols;

            float innerW = width - wallThickness * 3.5f;
            float innerD = depth - wallThickness * 3.5f;
            float stepX = cols > 1 ? innerW / (cols - 1) : 0f;
            float stepZ = maxRows > 1 ? (innerD * 0.84f) / (maxRows - 1) : 0f;

            float localX = cols > 1 ? (-innerW * 0.5f + col * stepX) : 0f;
            float localZ = maxRows > 1
                ? Mathf.Clamp(innerD * 0.42f - row * stepZ, -innerD * 0.44f, innerD * 0.44f)
                : 0f;
            return transform.TransformPoint(new Vector3(localX, floorThickness + 0.002f, localZ));
        }

        /// <summary>Frees the slot previously held by <paramref name="screw"/>.</summary>
        public void ReleaseSlot(LaptopDisassemblyPart screw)
        {
            int idx = slots.IndexOf(screw);
            if (idx >= 0) slots[idx] = null;
        }

        /// <summary>Clears all occupied slots and highlight state between missions.</summary>
        public void ClearAllSlots()
        {
            slots.Clear();
            SetDropHighlight(false);
        }

        /// <summary>Toggles subtle rim glow when a screw is ready to be placed into the dish.</summary>
        public void SetDropHighlight(bool active)
        {
            if (dropHighlighted == active || propertyBlock == null) return;
            dropHighlighted = active;
            Color emission = active ? activeGlowEmission : Color.black;
            for (int i = 0; i < rimRenderers.Count; i++)
            {
                Renderer r = rimRenderers[i];
                if (r == null) continue;
                r.GetPropertyBlock(propertyBlock);
                propertyBlock.SetColor(EmissionColorId, emission);
                r.SetPropertyBlock(propertyBlock);
            }
        }

        private Renderer CreateBox(string partName, Vector3 localPos, Vector3 localScale, Material mat, bool addCollider)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = partName;
            go.transform.SetParent(transform, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = localScale;
            if (!addCollider)
            {
                Destroy(go.GetComponent<Collider>());
            }
            Renderer r = go.GetComponent<Renderer>();
            if (mat != null) r.sharedMaterial = mat;
            return r;
        }

        private static Material CreateMat(Shader shader, Color color, float metallic, float smoothness)
        {
            if (shader == null) return null;
            Material m = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            m.color = color;
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
            return m;
        }
    }
}
