// Copyright (c) Meta Platforms, Inc. and affiliates.

using System;
using TMPro;
using UnityEngine;
using Meta.XR.Samples;

namespace PassthroughCameraSamples.MultiObjectDetection
{
    [MetaCodeSample("PassthroughCameraApiSamples-MultiObjectDetection")]
    public class DetectionSpawnMarker : MonoBehaviour
    {
        [SerializeField] private Transform m_model;
        [SerializeField] private TMP_Text m_labelText;

        [Header("Snapshot")]
        [Tooltip("Longest side (px) of the stored crop. Keeps memory and later upload size bounded.")]
        [SerializeField, Min(16)] private int m_snapshotMaxSize = 512;
        [Tooltip("Extra margin around the detection box, as a fraction of the box size, so the crop keeps some context.")]
        [SerializeField, Range(0f, 1f)] private float m_snapshotPadding = 0.1f;

        [Header("Normal Animation")]
        [SerializeField] private Vector3 m_anglesSpeed = new(20.0f, 40.0f, 60.0f);

        [Header("Hover Animation")]
        [Tooltip("Rotation speed when hovered (degrees/sec per axis).")]
        [SerializeField] private Vector3 m_hoverAnglesSpeed = new(60.0f, 120.0f, 180.0f);
        [Tooltip("Scale multiplier when hovered.")]
        [SerializeField] private float m_hoverScale = 1.3f;
        [Tooltip("How fast the scale and speed transition (seconds).")]
        [SerializeField] private float m_hoverTransitionSpeed = 8f;

        private Vector3 m_angles;
        private OVRCameraRig m_camera;
        private bool m_isHovered;
        private float m_hoverT;         // 0 = idle, 1 = fully hovered
        private Vector3 m_baseScale;

        /// <summary>
        /// Crop of the camera frame where this marker's object was detected. Null if no snapshot was taken.
        /// Owned by the marker and released when it is destroyed.
        /// </summary>
        public Texture2D Snapshot { get; private set; }

        private void Start()
        {
            m_baseScale = m_model.localScale;
        }

        private void Update()
        {
            // Animate hover transition
            var target = m_isHovered ? 1f : 0f;
            m_hoverT = Mathf.MoveTowards(m_hoverT, target, m_hoverTransitionSpeed * Time.deltaTime);

            var speed = Vector3.Lerp(m_anglesSpeed, m_hoverAnglesSpeed, m_hoverT);
            m_angles.x = AddAngle(m_angles.x, speed.x * Time.deltaTime);
            m_angles.y = AddAngle(m_angles.y, speed.y * Time.deltaTime);
            m_angles.z = AddAngle(m_angles.z, speed.z * Time.deltaTime);

            m_model.rotation = Quaternion.Euler(m_angles);
            m_model.localScale = m_baseScale * Mathf.Lerp(1f, m_hoverScale, m_hoverT);

            if (!m_camera)
            {
                m_camera = FindFirstObjectByType<OVRCameraRig>();
            }
            else
            {
                m_labelText.gameObject.transform.LookAt(m_camera.centerEyeAnchor);
            }
        }

        private float AddAngle(float value, float toAdd)
        {
            value += toAdd;
            if (value > 360.0f)
            {
                value -= 360.0f;
            }

            if (value < 0.0f)
            {
                value = 360.0f - value;
            }

            return value;
        }

        public void SetYoloClassName(string name)
        {
            m_labelText.text = name;
        }

        public string GetYoloClassName()
        {
            return m_labelText.text;
        }

        /// <summary>
        /// Store the part of <paramref name="frame"/> inside <paramref name="normalizedRect"/> as this marker's snapshot.
        /// The rect is normalized (0-1) with a top-left origin, the same convention as the detection boxes.
        /// The result is a readable Texture2D, so it can later be encoded for sending.
        /// </summary>
        public void SetSnapshot(Texture frame, Rect normalizedRect)
        {
            if (frame == null || normalizedRect.width <= 0f || normalizedRect.height <= 0f)
            {
                return;
            }

            // Grow the box by the padding, then keep it inside the frame
            var padX = normalizedRect.width * m_snapshotPadding;
            var padY = normalizedRect.height * m_snapshotPadding;
            var xMin = Mathf.Clamp01(normalizedRect.xMin - padX);
            var yMin = Mathf.Clamp01(normalizedRect.yMin - padY);
            var xMax = Mathf.Clamp01(normalizedRect.xMax + padX);
            var yMax = Mathf.Clamp01(normalizedRect.yMax + padY);
            var w = xMax - xMin;
            var h = yMax - yMin;
            if (w <= 0f || h <= 0f)
            {
                return;
            }

            // Output size: crop size in source pixels, longest side capped at m_snapshotMaxSize
            var pixelW = w * frame.width;
            var pixelH = h * frame.height;
            var scale = Mathf.Min(1f, m_snapshotMaxSize / Mathf.Max(pixelW, pixelH));
            var outW = Mathf.Max(1, Mathf.RoundToInt(pixelW * scale));
            var outH = Mathf.Max(1, Mathf.RoundToInt(pixelH * scale));

            // Crop on the GPU into a temporary buffer, then read it back into a Texture2D.
            // A Texture2D (not a RenderTexture) is needed so UI Image can show it through a Sprite.
            var rt = RenderTexture.GetTemporary(outW, outH, 0, RenderTextureFormat.ARGB32);
            // Texture UVs start at the bottom-left, the box starts at the top-left: flip Y.
            Graphics.Blit(frame, rt, new Vector2(w, h), new Vector2(xMin, 1f - yMax));

            var previousActive = RenderTexture.active;
            RenderTexture.active = rt;
            var texture = new Texture2D(outW, outH, TextureFormat.RGBA32, false)
            {
                name = $"MarkerSnapshot_{GetYoloClassName()}",
            };
            texture.ReadPixels(new Rect(0, 0, outW, outH), 0, 0, false);
            texture.Apply(false, false);
            RenderTexture.active = previousActive;
            RenderTexture.ReleaseTemporary(rt);

            ReleaseSnapshot();
            Snapshot = texture;
        }

        private void ReleaseSnapshot()
        {
            if (Snapshot != null)
            {
                Destroy(Snapshot);
                Snapshot = null;
            }
        }

        /// <summary>
        /// Raised when any marker is clicked. Listeners (e.g. the chat module) subscribe; the marker doesn't know who they are.
        /// </summary>
        public static event Action<DetectionSpawnMarker> Clicked;

        /// <summary>
        /// Raised when any marker is destroyed (e.g. on recenter) so listeners can release related resources.
        /// </summary>
        public static event Action<DetectionSpawnMarker> Destroyed;

        /// <summary>
        /// Called by PointableUnityEventWrapper: When Hover.
        /// </summary>
        public void OnHoverEnter()
        {
            m_isHovered = true;
        }

        /// <summary>
        /// Called by PointableUnityEventWrapper: When Unhover.
        /// </summary>
        public void OnHoverExit()
        {
            m_isHovered = false;
        }

        /// <summary>
        /// Called by PointableUnityEventWrapper on the Mesh collider.
        /// Fires the Clicked event.
        /// </summary>
        public void OnMarkerClicked()
        {
            Clicked?.Invoke(this);
        }

        private void OnDestroy()
        {
            // Notify first so listeners can drop their references before the texture goes away
            Destroyed?.Invoke(this);
            ReleaseSnapshot();
        }
    }
}
