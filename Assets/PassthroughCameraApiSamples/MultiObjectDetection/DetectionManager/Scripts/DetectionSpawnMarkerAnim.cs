// Copyright (c) Meta Platforms, Inc. and affiliates.

using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Meta.XR.Samples;

namespace PassthroughCameraSamples.MultiObjectDetection
{
    [MetaCodeSample("PassthroughCameraApiSamples-MultiObjectDetection")]
    public class DetectionSpawnMarkerAnim : MonoBehaviour
    {
        [SerializeField] private Transform m_model;
        [SerializeField] private TMP_Text m_labelText;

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
        /// Raised when any marker is clicked. Listeners (e.g. the chat module) subscribe; the marker doesn't know who they are.
        /// </summary>
        public static event Action<DetectionSpawnMarkerAnim> Clicked;

        /// <summary>
        /// Raised when any marker is destroyed (e.g. on recenter) so listeners can release related resources.
        /// </summary>
        public static event Action<DetectionSpawnMarkerAnim> Destroyed;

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
            Destroyed?.Invoke(this);
        }
    }
}
