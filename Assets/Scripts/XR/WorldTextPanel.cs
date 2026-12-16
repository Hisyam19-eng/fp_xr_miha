using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace XRFixIt.XR
{
    internal sealed class WorldTextPanel
    {
        private const float SpeechPaddingX = 20f;
        private const float SpeechPaddingY = 10f;
        private const float SpeechFadeSeconds = 0.12f;

        private static Sprite roundedSprite;
        private static Material overlayUiMaterial;
        private readonly RectTransform root;
        private readonly Canvas canvas;
        private readonly TextMeshProUGUI label;
        private readonly CanvasGroup speechFade;
        private readonly float maxWidth;
        private readonly float maxHeight;
        private float speechStartedAt;
        private float typingSeconds;
        private int speechCharacters;
        private bool revealingSpeech;

        public WorldTextPanel(
            Transform owner,
            string name,
            float width,
            bool speechBubble,
            float maxHeight = 152f,
            bool renderOnTop = false,
            int sortingOrder = 0)
        {
            maxWidth = width;
            this.maxHeight = maxHeight;
            var panel = new GameObject(name, typeof(RectTransform), typeof(Canvas), typeof(Image));
            root = (RectTransform)panel.transform;
            root.SetParent(owner, false);
            canvas = panel.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            if (sortingOrder != 0)
            {
                canvas.sortingOrder = sortingOrder;
            }

            Color background = speechBubble ? new Color32(255, 246, 225, 255) : new Color32(24, 38, 45, 255);
            Image image = panel.GetComponent<Image>();
            image.sprite = RoundedSprite;
            image.type = Image.Type.Sliced;
            image.color = background;
            if (renderOnTop) image.material = GetOverlayUiMaterial();
            image.raycastTarget = false;

            if (speechBubble)
            {
                speechFade = panel.AddComponent<CanvasGroup>();
                var tail = new GameObject("Tail", typeof(RectTransform), typeof(Image));
                var tailRect = (RectTransform)tail.transform;
                tailRect.SetParent(root, false);
                tailRect.anchorMin = tailRect.anchorMax = new Vector2(0.5f, 0f);
                tailRect.sizeDelta = new Vector2(14f, 14f);
                tailRect.localRotation = Quaternion.Euler(0f, 0f, 45f);
                Image tailImage = tail.GetComponent<Image>();
                tailImage.color = background;
                if (renderOnTop) tailImage.material = GetOverlayUiMaterial();
                tailImage.raycastTarget = false;
            }

            label = new GameObject("Text", typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
            label.transform.SetParent(root, false);
            label.rectTransform.anchorMin = Vector2.zero;
            label.rectTransform.anchorMax = Vector2.one;
            Vector2 padding = speechBubble ? new Vector2(SpeechPaddingX, SpeechPaddingY) : new Vector2(25f, 14f);
            label.rectTransform.offsetMin = padding;
            label.rectTransform.offsetMax = -padding;
            label.fontSize = speechBubble ? 29f : 25f;
            label.color = speechBubble ? new Color32(30, 42, 46, 255) : Color.white;
            label.alignment = speechBubble ? TextAlignmentOptions.Center : TextAlignmentOptions.MidlineLeft;
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.richText = !speechBubble;
            label.raycastTarget = false;
            if (renderOnTop) ApplyOverlayFontMaterial(label);
        }

        public void Show(string text, bool immediate = false)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                root.gameObject.SetActive(false);
                revealingSpeech = false;
                return;
            }

            if (root.gameObject.activeSelf && label.text == text && (!immediate || !revealingSpeech)) return;
            root.gameObject.SetActive(true);
            label.text = text;

            if (speechFade == null)
            {
                float hudHeight = label.GetPreferredValues(text, maxWidth - 50f, 0f).y + 28f;
                root.sizeDelta = new Vector2(maxWidth, Mathf.Clamp(hudHeight, 63f, maxHeight));
                return;
            }

            float naturalWidth = label.GetPreferredValues(text, float.PositiveInfinity, 0f).x;
            float bubbleWidth = Mathf.Clamp(Mathf.Ceil(naturalWidth) + 2f * SpeechPaddingX, 130f, maxWidth);
            float bubbleHeight = label.GetPreferredValues(text, bubbleWidth - 2f * SpeechPaddingX, 0f).y
                + 2f * SpeechPaddingY;
            root.sizeDelta = new Vector2(bubbleWidth, Mathf.Clamp(bubbleHeight, 48f, maxHeight));

            // Lay out the full sentence once so line breaks stay put while letters appear.
            label.maxVisibleCharacters = int.MaxValue;
            label.ForceMeshUpdate();
            if (immediate)
            {
                speechFade.alpha = 1f;
                revealingSpeech = false;
                return;
            }

            speechCharacters = label.textInfo.characterCount;
            typingSeconds = Mathf.Clamp(speechCharacters / 45f, 0.18f, 1.4f);
            speechStartedAt = Time.unscaledTime;
            speechFade.alpha = 0f;
            label.maxVisibleCharacters = 0;
            revealingSpeech = true;
        }

        public void Place(Vector3 position, Camera camera, float scale, Vector3? upHint = null)
        {
            if (!root.gameObject.activeSelf) return;
            if (revealingSpeech)
            {
                float elapsed = Time.unscaledTime - speechStartedAt;
                speechFade.alpha = Mathf.Clamp01(elapsed / SpeechFadeSeconds);
                label.maxVisibleCharacters = Mathf.FloorToInt(speechCharacters * Mathf.Clamp01(elapsed / typingSeconds));
                if (elapsed >= typingSeconds)
                {
                    label.maxVisibleCharacters = int.MaxValue;
                    revealingSpeech = false;
                }
            }

            Vector3 away = camera != null ? position - camera.transform.position : Vector3.forward;
            if (away.sqrMagnitude < 0.001f) away = Vector3.forward;
            Vector3 up = upHint.HasValue && upHint.Value.sqrMagnitude > 0.001f ? upHint.Value.normalized : Vector3.up;
            root.SetPositionAndRotation(position, Quaternion.LookRotation(away, up));
            Vector3 parentScale = root.parent.lossyScale;
            root.localScale = new Vector3(
                scale / Mathf.Max(0.001f, Mathf.Abs(parentScale.x)),
                scale / Mathf.Max(0.001f, Mathf.Abs(parentScale.y)),
                scale / Mathf.Max(0.001f, Mathf.Abs(parentScale.z)));
        }

        public void SetRendering(bool render) => canvas.enabled = render;

        public Vector2 CurrentSizeDelta => root != null ? root.sizeDelta : Vector2.zero;

        private static Material GetOverlayUiMaterial()
        {
            if (overlayUiMaterial != null) return overlayUiMaterial;
            Shader uiShader = Shader.Find("UI/Default");
            if (uiShader == null) return null;
            overlayUiMaterial = new Material(uiShader) { hideFlags = HideFlags.HideAndDontSave };
            overlayUiMaterial.SetInt("unity_GUIZTestMode", (int)UnityEngine.Rendering.CompareFunction.Always);
            return overlayUiMaterial;
        }

        private static void ApplyOverlayFontMaterial(TextMeshProUGUI targetLabel)
        {
            if (targetLabel == null || targetLabel.fontSharedMaterial == null) return;
            Shader overlayShader = Shader.Find("TextMeshPro/Distance Field Overlay");
            if (overlayShader == null) return;
            Material mat = new Material(targetLabel.fontSharedMaterial) { hideFlags = HideFlags.HideAndDontSave };
            mat.shader = overlayShader;
            targetLabel.fontMaterial = mat;
        }

        internal static Sprite RoundedSprite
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
