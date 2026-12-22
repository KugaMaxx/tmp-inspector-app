// Copyright (c) Meta Platforms, Inc. and affiliates.

using System.Collections.Generic;
using Meta.XR;
using Meta.XR.Samples;
using Unity.InferenceEngine;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Serialization;
using UnityEngine.UI;

namespace PassthroughCameraSamples.MultiObjectDetection
{
    [MetaCodeSample("PassthroughCameraApiSamples-MultiObjectDetection")]
    public class SentisInferenceUiManager : MonoBehaviour
    {
        [Header("Placement configureation")]
        [SerializeField] private EnvironmentRayCastSampleManager m_environmentRaycast;
        [SerializeField] private PassthroughCameraAccess m_cameraAccess;

        [Header("UI display references")]
        [SerializeField] private SentisObjectDetectedUiManager m_detectionCanvas;
        [SerializeField] private RawImage m_displayImage;

        [Header("Controls")]
        [Tooltip("Toggles the detection boxes (and labels) on/off.")]
        [SerializeField] private OVRInput.RawButton m_boxesVisibleButton = OVRInput.RawButton.Y;

        [Header("Box")]
        [Tooltip("Sprite for the box outline, drawn as a 9-slice with the center left empty.")]
        [SerializeField] private Sprite m_boxTexture;
        [SerializeField, Range(0, 1), FormerlySerializedAs("m_boxAlpha")] private float m_boxBorderAlpha = 0.6f;

        [Header("Label")]
        [SerializeField, FormerlySerializedAs("m_font")] private Font m_labelFont;
        [SerializeField, Min(1)] private int m_labelFontSize = 12;
        [Tooltip("Sprite for the rectangle behind the label. Empty = plain rectangle. A sprite with borders is drawn as a 9-slice (e.g. rounded corners). Use a white sprite so the class color shows correctly.")]
        [SerializeField] private Sprite m_labelTexture;
        [SerializeField, Range(0, 1)] private float m_labelBackgroundAlpha = 0.85f;
        [Tooltip("Brightness of the label background relative to the box color. Below 1 gives white text more contrast on yellow/cyan.")]
        [SerializeField, Range(0, 1)] private float m_labelBackgroundBrightness = 0.8f;

        private static readonly Vector2 s_labelPadding = new(8f, 4f);
        [Space(10)]
        public UnityEvent<int> OnObjectsDetected;

        /// <summary>
        /// Fired after each inference result has been processed and BoxDrawn is up to date (also when no boxes were found).
        /// </summary>
        public event System.Action OnBoxesUpdated;

        public List<BoundingBox> BoxDrawn = new();

        private string[] m_labels;
        private List<BoxVisual> m_boxPool = new();
        private Transform m_displayLocation;

        /// <summary>
        /// True while the detection boxes and labels are drawn.
        /// </summary>
        public bool AreBoxesVisible { get; private set; } = true;

        // References to the parts of one drawn box, kept so DrawBox does not have to search children.
        private class BoxVisual
        {
            public GameObject Root;
            public Image Border;
            public Image LabelBackground;
            public RectTransform LabelBackgroundRect;
            public Text Label;
        }

        //bounding box data
        public struct BoundingBox
        {
            public float CenterX;
            public float CenterY;
            public float Width;
            public float Height;
            public string Label;
            public Vector3? WorldPos;
            public string ClassName;
            public float Probability;
            /// <summary>Box in the source camera frame, normalized 0-1 with a top-left origin.</summary>
            public Rect NormalizedRect;
        }

        // For snapshot
        public Texture DetectionFrame => m_resultFrame;
        private RenderTexture m_pendingFrame;
        private RenderTexture m_resultFrame;

        #region Unity Functions
        private void Start()
        {
            m_displayLocation = m_displayImage.transform;
        }

        private void Update()
        {
            if (OVRInput.GetUp(m_boxesVisibleButton))
            {
                SetBoxesVisible(!AreBoxesVisible);
            }
        }

        private void OnDestroy()
        {
            ReleaseFrame(ref m_pendingFrame);
            ReleaseFrame(ref m_resultFrame);
        }
        #endregion

        #region Detection Functions
        public void OnObjectDetectionError()
        {
            // Clear current boxes
            ClearAnnotations();

            // Set obejct found to 0
            OnObjectsDetected?.Invoke(0);
        }
        #endregion

        #region BoundingBoxes functions
        public void SetLabels(TextAsset labelsAsset)
        {
            //Parse neural net m_labels
            m_labels = labelsAsset.text.Split('\n');
        }

        public void SetDetectionCapture(Texture image)
        {
            m_displayImage.texture = image;
            m_detectionCanvas.CapturePosition();
            CopyToPendingFrame(image);
        }

        private void CopyToPendingFrame(Texture image)
        {
            if (image == null)
            {
                return;
            }

            if (m_pendingFrame == null || m_pendingFrame.width != image.width || m_pendingFrame.height != image.height)
            {
                ReleaseFrame(ref m_pendingFrame);
                m_pendingFrame = new RenderTexture(image.width, image.height, 0, RenderTextureFormat.ARGB32)
                {
                    name = "DetectionFrame",
                };
                _ = m_pendingFrame.Create();
            }

            Graphics.Blit(image, m_pendingFrame);
        }

        private void PromotePendingFrame()
        {
            (m_resultFrame, m_pendingFrame) = (m_pendingFrame, m_resultFrame);
        }

        private static void ReleaseFrame(ref RenderTexture frame)
        {
            if (frame != null)
            {
                frame.Release();
                Destroy(frame);
                frame = null;
            }
        }

        public void DrawUIBoxes(Tensor<float> output, Tensor<int> labelIDs, float imageWidth, float imageHeight, Pose cameraPose, Tensor<float> scores = null)
        {
            // Updte canvas position
            m_detectionCanvas.UpdatePosition();

            // Clear current boxes
            ClearAnnotations();

            // BoxDrawn below belongs to the frame captured when this inference started
            PromotePendingFrame();

            var displayWidth = m_displayImage.rectTransform.rect.width;
            var displayHeight = m_displayImage.rectTransform.rect.height;

            var boxesFound = output.shape[0];
            if (boxesFound <= 0)
            {
                OnObjectsDetected?.Invoke(0);
                OnBoxesUpdated?.Invoke();
                return;
            }
            var maxBoxes = Mathf.Min(boxesFound, 200);

            OnObjectsDetected?.Invoke(maxBoxes);

            //Draw the bounding boxes
            for (var n = 0; n < maxBoxes; n++)
            {
                // Get bounding box center coordinates
                var normalizedCenterX = output[n, 0] / imageWidth;
                var normalizedCenterY = output[n, 1] / imageHeight;
                var centerX = displayWidth * (normalizedCenterX - 0.5f);
                var centerY = displayHeight * (normalizedCenterY - 0.5f);

                // Get object class name
                var classname = m_labels[labelIDs[n]].Trim();

                // Get detection confidence (only if the model outputs scores)
                var probability = scores != null && n < scores.shape[0] ? scores[n] : -1f;

                // Get the 3D marker world position using Depth Raycast
                var ray = m_cameraAccess.ViewportPointToRay(new Vector2(normalizedCenterX, 1.0f - normalizedCenterY), cameraPose);
                var worldPos = m_environmentRaycast.Raycast(ray);

                // Create a new bounding box
                var box = new BoundingBox
                {
                    CenterX = centerX,
                    CenterY = centerY,
                    ClassName = classname,
                    Width = output[n, 2] * (displayWidth / imageWidth),
                    Height = output[n, 3] * (displayHeight / imageHeight),
                    Label = probability >= 0f
                        ? $"Id: {n} | Class: {classname} | Prob: {probability:0.00}"
                        : $"Id: {n} | Class: {classname}",
                    WorldPos = worldPos,
                    Probability = probability,
                    NormalizedRect = new Rect(
                        normalizedCenterX - output[n, 2] / imageWidth * 0.5f,
                        normalizedCenterY - output[n, 3] / imageHeight * 0.5f,
                        output[n, 2] / imageWidth,
                        output[n, 3] / imageHeight),
                };

                // Add to the list of boxes
                BoxDrawn.Add(box);

                // Draw 2D box, colored by class
                DrawBox(box, n, GetClassColor(labelIDs[n]));
            }

            OnBoxesUpdated?.Invoke();
        }

        /// <summary>
        /// Show or hide the detection boxes and labels without stopping inference.
        /// Pool slot i belongs to BoxDrawn[i] of the last processed frame.
        /// </summary>
        public void SetBoxesVisible(bool visible)
        {
            AreBoxesVisible = visible;
            for (var i = 0; i < m_boxPool.Count; i++)
            {
                var box = m_boxPool[i];
                if (box?.Root != null)
                {
                    box.Root.SetActive(visible && i < BoxDrawn.Count);
                }
            }
        }

        private void ClearAnnotations()
        {
            foreach (var box in m_boxPool)
            {
                if (box.Root != null)
                {
                    box.Root.SetActive(false);
                }
            }
            BoxDrawn.Clear();
        }

        private Color GetClassColor(int classId)
        {
            var hue = classId * 0.618034f % 1f;
            return Color.HSVToRGB(hue, 0.85f, 1f);
        }

        private static Color WithAlpha(Color color, float alpha)
        {
            color.a = alpha;
            return color;
        }

        private void DrawBox(BoundingBox box, int id, Color color)
        {
            // Get the box from the pool, or create it
            while (m_boxPool.Count <= id)
            {
                m_boxPool.Add(null);
            }
            var visual = m_boxPool[id];
            if (visual == null || visual.Root == null)
            {
                visual = CreateNewBox();
                m_boxPool[id] = visual;
            }
            visual.Root.SetActive(AreBoxesVisible);

            // Set box position, rotation and size
            var root = visual.Root.transform;
            root.localPosition = new Vector3(box.CenterX, -box.CenterY, box.WorldPos.HasValue ? box.WorldPos.Value.z : 0.0f);
            root.rotation = Quaternion.LookRotation(root.position - m_detectionCanvas.GetCapturedCameraPosition());
            ((RectTransform)root).sizeDelta = new Vector2(box.Width, box.Height);

            // Set box colors. Set every time: pooled boxes are reused for different classes
            visual.Border.color = WithAlpha(color, m_boxBorderAlpha);

            // Set label text and font size (font size must be set before measuring the text)
            visual.Label.text = box.Label;
            visual.Label.fontSize = m_labelFontSize;

            // Set label background color, and fit its size to the text
            visual.LabelBackground.color = WithAlpha(color * m_labelBackgroundBrightness, m_labelBackgroundAlpha);
            visual.LabelBackgroundRect.sizeDelta = new Vector2(
                visual.Label.preferredWidth + 2 * s_labelPadding.x,
                visual.Label.preferredHeight + 2 * s_labelPadding.y);
        }

        private BoxVisual CreateNewBox()
        {
            // Create the box: its own Image is the outline (9-slice, center not drawn)
            var visual = new BoxVisual { Root = new GameObject("ObjectBox") };
            visual.Border = AddImage(visual.Root, m_boxTexture);
            visual.Border.type = Image.Type.Sliced;
            visual.Border.fillCenter = true;
            visual.Root.transform.SetParent(m_displayLocation, false);

            // Create the label background, anchored to the box's top-left corner
            var background = new GameObject("LabelBackground");
            background.transform.SetParent(visual.Root.transform, false);
            visual.LabelBackground = AddImage(background, m_labelTexture);
            visual.LabelBackgroundRect = background.GetComponent<RectTransform>();
            visual.LabelBackgroundRect.anchorMin = new Vector2(0, 1);
            visual.LabelBackgroundRect.anchorMax = new Vector2(0, 1);
            visual.LabelBackgroundRect.pivot = new Vector2(0, 0);
            visual.LabelBackgroundRect.anchoredPosition = Vector2.zero;

            // Create the label inside the background, with padding
            var text = new GameObject("ObjectLabel");
            _ = text.AddComponent<CanvasRenderer>();
            text.transform.SetParent(background.transform, false);
            visual.Label = text.AddComponent<Text>();
            visual.Label.font = m_labelFont;
            visual.Label.color = Color.white;
            visual.Label.alignment = TextAnchor.MiddleLeft;
            visual.Label.horizontalOverflow = HorizontalWrapMode.Overflow;
            visual.Label.verticalOverflow = VerticalWrapMode.Overflow;
            visual.Label.raycastTarget = false;
            var textRt = text.GetComponent<RectTransform>();
            textRt.anchorMin = Vector2.zero;
            textRt.anchorMax = Vector2.one;
            textRt.offsetMin = s_labelPadding;
            textRt.offsetMax = -s_labelPadding;

            return visual;
        }

        private static Image AddImage(GameObject go, Sprite sprite)
        {
            _ = go.AddComponent<CanvasRenderer>();
            var img = go.AddComponent<Image>();
            img.sprite = sprite;
            img.type = sprite != null && sprite.border != Vector4.zero ? Image.Type.Sliced : Image.Type.Simple;
            img.raycastTarget = false;
            return img;
        }
        #endregion
    }
}
