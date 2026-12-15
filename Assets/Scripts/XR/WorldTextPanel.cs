using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace XRFixIt.XR
{
    internal sealed class WorldTextPanel
    {
        private static Sprite roundedSprite;
        private readonly RectTransform root;
        private readonly TextMeshProUGUI label;
        private readonly float maxWidth;
        private readonly float maxHeight;
        public WorldTextPanel(Transform owner, string name, float width, bool speechBubble, float maxHeight = 152f)
        {
            maxWidth = width;
            this.maxHeight = maxHeight;
            var panel = new GameObject(name, typeof(RectTransform), typeof(Canvas), typeof(Image));
            root = (RectTransform)panel.transform;
            root.SetParent(owner, false);
            panel.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;

            Color background = speechBubble ? new Color32(255, 246, 225, 255) : new Color32(24, 38, 45, 255);
            Image image = panel.GetComponent<Image>();
            image.sprite = RoundedSprite;
            image.type = Image.Type.Sliced;
            image.color = background;
            image.raycastTarget = false;

            if (speechBubble)
            {
                var tail = new GameObject("Tail", typeof(RectTransform), typeof(Image));
                var tailRect = (RectTransform)tail.transform;
                tailRect.SetParent(root, false);
                tailRect.anchorMin = tailRect.anchorMax = new Vector2(0.5f, 0f);
                tailRect.sizeDelta = new Vector2(19f, 19f);
                tailRect.localRotation = Quaternion.Euler(0f, 0f, 45f);
                Image tailImage = tail.GetComponent<Image>();
                tailImage.color = background;
                tailImage.raycastTarget = false;
            }

            label = new GameObject("Text", typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
            label.transform.SetParent(root, false);
            label.rectTransform.anchorMin = Vector2.zero;
            label.rectTransform.anchorMax = Vector2.one;
            Vector2 padding = new Vector2(25f, 14f);
            label.rectTransform.offsetMin = padding;
            label.rectTransform.offsetMax = -padding;
            label.fontSize = speechBubble ? 29f : 25f;
            label.color = speechBubble ? new Color32(30, 42, 46, 255) : Color.white;
            label.alignment = speechBubble ? TextAlignmentOptions.Center : TextAlignmentOptions.MidlineLeft;
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.richText = !speechBubble;
            label.raycastTarget = false;
        }

        public void Show(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                root.gameObject.SetActive(false);
                return;
            }

            if (root.gameObject.activeSelf && label.text == text) return;
            root.gameObject.SetActive(true);
            label.text = text;

            float height = label.GetPreferredValues(text, maxWidth - 50f, 0f).y + 28f;
            root.sizeDelta = new Vector2(maxWidth, Mathf.Clamp(height, 63f, maxHeight));
        }

        public void Place(Vector3 position, Camera camera, float scale)
        {
            if (!root.gameObject.activeSelf) return;
            Vector3 away = camera != null ? position - camera.transform.position : Vector3.forward;
            if (away.sqrMagnitude < 0.001f) away = Vector3.forward;
            root.SetPositionAndRotation(position, Quaternion.LookRotation(away, Vector3.up));
            Vector3 parentScale = root.parent.lossyScale;
            root.localScale = new Vector3(
                scale / Mathf.Max(0.001f, Mathf.Abs(parentScale.x)),
                scale / Mathf.Max(0.001f, Mathf.Abs(parentScale.y)),
                scale / Mathf.Max(0.001f, Mathf.Abs(parentScale.z)));
        }

        private static Sprite RoundedSprite
        {
            get
            {
                if (roundedSprite != null) return roundedSprite;
                const int size = 48;
                const float radius = 18f;
                var pixels = new Color32[size * size];
                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        float dx = Mathf.Max(0f, Mathf.Abs(x + 0.5f - size * 0.5f) - (size * 0.5f - radius));
                        float dy = Mathf.Max(0f, Mathf.Abs(y + 0.5f - size * 0.5f) - (size * 0.5f - radius));
                        byte alpha = (byte)Mathf.RoundToInt(255f * Mathf.Clamp01(radius + 0.5f - Mathf.Sqrt(dx * dx + dy * dy)));
                        pixels[y * size + x] = new Color32(255, 255, 255, alpha);
                    }
                }
                var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
                texture.SetPixels32(pixels);
                texture.Apply(false, true);
                roundedSprite = Sprite.Create(texture, new Rect(0f, 0f, size, size),
                    new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, new Vector4(19f, 19f, 19f, 19f));
                return roundedSprite;
            }
        }
    }
}
