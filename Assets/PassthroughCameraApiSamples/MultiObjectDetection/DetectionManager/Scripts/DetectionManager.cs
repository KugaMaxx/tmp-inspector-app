// Copyright (c) Meta Platforms, Inc. and affiliates.

using System;
using System.Collections;
using System.Collections.Generic;
using Meta.XR;
using Meta.XR.Samples;
using UnityEngine;
using UnityEngine.Events;

namespace PassthroughCameraSamples.MultiObjectDetection
{
    [MetaCodeSample("PassthroughCameraApiSamples-MultiObjectDetection")]
    public class DetectionManager : MonoBehaviour
    {
        [SerializeField] private PassthroughCameraAccess m_cameraAccess;

        [Header("Controls configuration")]
        [Tooltip("Spawn 3d markers for the objects currently detected.")]
        [SerializeField] private OVRInput.RawButton m_actionButton = OVRInput.RawButton.A;
        [Tooltip("Remove every 3d marker in the scene.")]
        [SerializeField] private OVRInput.RawButton m_clearMarkersButton = OVRInput.RawButton.B;
        [Tooltip("Toggle automatic marker placement on/off.")]
        [SerializeField] private OVRInput.RawButton m_toggleAutoPlacementButton = OVRInput.RawButton.X;

        [Header("Ui references")]
        [SerializeField] private DetectionUiMenuManager m_uiMenuManager;

        [Header("Placement configureation")]
        [SerializeField] private GameObject m_spwanMarker;
        [SerializeField] private EnvironmentRayCastSampleManager m_environmentRaycast;
        [SerializeField] private float m_spawnDistance = 0.25f;
        [SerializeField] private AudioSource m_placeSound;

        [Header("Sentis inference ref")]
        [SerializeField] private SentisInferenceRunManager m_runInference;
        [SerializeField] private SentisInferenceUiManager m_uiInference;

        [Header("Auto placement")]
        [SerializeField] private AutoSpawnSettings m_autoSpawn = new();
        [Space(10)]
        public UnityEvent<int> OnObjectsIdentified;

        [Serializable]
        private class AutoSpawnSettings
        {
            [Tooltip("Place a marker automatically when the same object has been detected for HoldTime seconds. " +
                     "Toggled at runtime with the auto placement button (X by default). Starts off.")]
            public bool Enabled = false;

            [Tooltip("Seconds an object must be continuously tracked before a marker is placed (n).")]
            [Min(0f)] public float HoldTime = 1.5f;

            [Tooltip("Max world distance (m) between a new detection and an existing track of the same class to be treated as the same object.")]
            [Min(0.01f)] public float MatchDistance = 0.3f;

            [Tooltip("A track is dropped if it is not seen for longer than this (s). Must be larger than the interval between two inference results.")]
            [Min(0f)] public float MissTolerance = 0.5f;

            [Tooltip("Weight of a new detection when smoothing the tracked world position (0 = never move, 1 = no smoothing).")]
            [Range(0.01f, 1f)] public float PositionSmoothing = 0.3f;

            [Tooltip("Log track progress to the console.")]
            public bool DebugLog = false;
        }

        private class Track
        {
            public string ClassName;
            public Vector3 Position;
            // Box of the latest matched detection, in the current DetectionFrame
            public Rect LastRect;
            public float FirstSeenTime;
            public float LastSeenTime;
            public bool Placed;
            public bool MatchedThisRound;
        }

        private readonly List<Track> m_tracks = new();

        private bool m_isPaused = true;
        private List<GameObject> m_spwanedEntities = new();
        private bool m_isStarted = false;
        private bool m_isSentisReady = false;
        private float m_delayPauseBackTime = 0;

        #region Unity Functions
        private void Awake()
        {
            OVRManager.display.RecenteredPose += CleanMarkersCallBack;

            // Auto placement (place a marker after N seconds of continuous detection)
            if (m_uiInference != null)
            {
                m_uiInference.OnBoxesUpdated += OnBoxesUpdated;
            }
            else
            {
                Debug.LogError("DetectionManager: m_uiInference is not assigned, auto placement disabled.");
            }
        }

        private void OnDestroy()
        {
            OVRManager.display.RecenteredPose -= CleanMarkersCallBack;

            if (m_uiInference != null)
            {
                m_uiInference.OnBoxesUpdated -= OnBoxesUpdated;
            }
        }

        private IEnumerator Start()
        {
            // Wait until Sentis model is loaded
            var sentisInference = FindAnyObjectByType<SentisInferenceRunManager>();
            while (!sentisInference.IsModelLoaded)
            {
                yield return null;
            }
            m_isSentisReady = true;
        }

        private void Update()
        {
            if (!m_isStarted)
            {
                // Manage the Initial Ui Menu
                if (m_cameraAccess.IsPlaying && m_isSentisReady)
                {
                    m_isStarted = true;
                }
            }
            else
            {
                if (m_delayPauseBackTime <= 0)
                {
                    // Press A button to spawn 3d markers
                    if (OVRInput.GetUp(m_actionButton))
                    {
                        SpwanCurrentDetectedObjects();
                    }
                    // Press B button to remove all 3d markers
                    if (OVRInput.GetUp(m_clearMarkersButton))
                    {
                        ClearMarkers();
                    }
                    // Press X button to toggle automatic marker placement
                    if (OVRInput.GetUp(m_toggleAutoPlacementButton))
                    {
                        ToggleAutoPlacement();
                    }
                }
                // Cooldown for the buttons after return from the pause menu
                m_delayPauseBackTime -= Time.deltaTime;
                if (m_delayPauseBackTime <= 0)
                {
                    m_delayPauseBackTime = 0;
                }
            }

            // Don't start Sentis inference if the app is paused or we don't have a camera image yet.
            // Also skip while a system overlay (e.g. the virtual keyboard) holds input focus:
            // camera pose and depth are not reliable then and boxes land far away.
            if (!OVRManager.hasInputFocus)
            {
                return;
            }
            if (m_isPaused || !m_cameraAccess.IsPlaying)
            {
                if (m_isPaused)
                {
                    // Set the delay time for the A button to return from the pause menu
                    m_delayPauseBackTime = 0.1f;
                }
                return;
            }

            // Run a new inference when the current inference finishes
            if (!m_runInference.IsRunning())
            {
                m_runInference.RunInference(m_cameraAccess);
            }
        }
        #endregion

        #region Marker Functions
        /// <summary>
        /// Clean 3d markers when the tracking space is re-centered.
        /// </summary>
        private void CleanMarkersCallBack()
        {
            ClearMarkers();
        }

        /// <summary>
        /// Remove all 3d markers in the scene (shared by the clear button and re-centering).
        /// </summary>
        private void ClearMarkers()
        {
            foreach (var e in m_spwanedEntities)
            {
                Destroy(e, 0.1f);
            }
            m_spwanedEntities.Clear();
            m_tracks.Clear();
            OnObjectsIdentified?.Invoke(-1);
        }
        /// <summary>
        /// Spwan 3d markers for the detected objects
        /// </summary>
        private void SpwanCurrentDetectedObjects()
        {
            var count = 0;
            foreach (var box in m_uiInference.BoxDrawn)
            {
                if (box.WorldPos.HasValue && PlaceMarker(box.WorldPos.Value, box.ClassName, box.NormalizedRect))
                {
                    count++;
                }
            }
            if (count > 0)
            {
                // Play sound if a new marker is placed.
                m_placeSound.Play();
            }
            OnObjectsIdentified?.Invoke(count);
        }

        /// <summary>
        /// Place a marker at a world position (shared by the A button and auto placement).
        /// Returns false if a marker of the same class already exists within m_spawnDistance.
        /// </summary>
        private bool PlaceMarker(Vector3 position, string className, Rect normalizedRect)
        {
            // Check if you spanwed the same object before
            var existMarker = false;
            foreach (var e in m_spwanedEntities)
            {
                var markerClass = e.GetComponent<DetectionSpawnMarker>();
                if (markerClass)
                {
                    var dist = Vector3.Distance(e.transform.position, position);
                    if (dist < m_spawnDistance && markerClass.GetYoloClassName() == className)
                    {
                        existMarker = true;
                        break;
                    }
                }
            }

            if (!existMarker)
            {
                // spawn a visual marker
                var eMarker = Instantiate(m_spwanMarker);
                m_spwanedEntities.Add(eMarker);

                // Update marker transform with the real world transform
                eMarker.transform.SetPositionAndRotation(position, Quaternion.identity);

                var marker = eMarker.GetComponent<DetectionSpawnMarker>();

                // Set the class name to the marker
                marker.SetYoloClassName(className);

                // Store the crop of the frame this detection came from
                marker.SetSnapshot(m_uiInference.DetectionFrame, normalizedRect);
            }

            return !existMarker;
        }
        #endregion

        #region Runtime Toggles
        /// <summary>
        /// Turn automatic marker placement on or off. Pending tracks are dropped so the next enable starts fresh.
        /// </summary>
        private void ToggleAutoPlacement()
        {
            m_autoSpawn.Enabled = !m_autoSpawn.Enabled;
            m_tracks.Clear();
            Debug.Log($"[DetectionManager] Auto placement {(m_autoSpawn.Enabled ? "enabled" : "disabled")}.");
        }
        #endregion

        #region Auto Placement
        /// <summary>
        /// Called after every inference result. Matches detections to tracks by class + world distance
        /// and places a marker once a track has been seen for HoldTime seconds.
        /// </summary>
        private void OnBoxesUpdated()
        {
            if (!m_autoSpawn.Enabled || m_isPaused || !m_isStarted)
            {
                return;
            }

            var now = Time.time;

            // Drop tracks that have been lost for too long
            _ = m_tracks.RemoveAll(t => now - t.LastSeenTime > m_autoSpawn.MissTolerance);

            foreach (var t in m_tracks)
            {
                t.MatchedThisRound = false;
            }

            var placed = 0;
            foreach (var box in m_uiInference.BoxDrawn)
            {
                // Boxes whose depth raycast missed have no world position and can't be tracked
                if (!box.WorldPos.HasValue)
                {
                    continue;
                }
                var pos = box.WorldPos.Value;

                var track = FindNearestTrack(box.ClassName, pos);
                if (track == null)
                {
                    m_tracks.Add(new Track
                    {
                        ClassName = box.ClassName,
                        Position = pos,
                        LastRect = box.NormalizedRect,
                        FirstSeenTime = now,
                        LastSeenTime = now,
                        MatchedThisRound = true,
                    });
                    continue;
                }

                track.MatchedThisRound = true;
                track.LastSeenTime = now;
                track.LastRect = box.NormalizedRect;
                track.Position = Vector3.Lerp(track.Position, pos, m_autoSpawn.PositionSmoothing);

                var held = track.LastSeenTime - track.FirstSeenTime;
                if (m_autoSpawn.DebugLog)
                {
                    Debug.Log($"[AutoSpawn] {track.ClassName} held {held:0.00}s / {m_autoSpawn.HoldTime:0.00}s placed={track.Placed}");
                }

                if (!track.Placed && held >= m_autoSpawn.HoldTime)
                {
                    track.Placed = true;
                    if (PlaceMarker(track.Position, track.ClassName, track.LastRect))
                    {
                        placed++;
                    }
                }
            }

            if (placed > 0)
            {
                m_placeSound.Play();
                OnObjectsIdentified?.Invoke(placed);
            }
        }

        private Track FindNearestTrack(string className, Vector3 position)
        {
            Track best = null;
            var bestDist = m_autoSpawn.MatchDistance;
            foreach (var t in m_tracks)
            {
                if (t.MatchedThisRound || t.ClassName != className)
                {
                    continue;
                }
                var d = Vector3.Distance(t.Position, position);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = t;
                }
            }
            return best;
        }
        #endregion

        #region Public Functions
        /// <summary>
        /// Pause the detection logic when the pause menu is active
        /// </summary>
        public void OnPause(bool pause)
        {
            m_isPaused = pause;
        }
        #endregion
    }
}
