using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace PassthroughCameraSamples.MultiObjectDetection
{
    /// <summary>
    /// Opens a chat window next to a detection marker and talks to an LLM about the marker's class.
    /// Each marker gets its own Chatbox instance (and conversation history); only one is visible at a time.
    /// </summary>
    public class MarkerChatManager : MonoBehaviour
    {
        [Header("UI")]
        [SerializeField] private Chatbox m_chatboxPrefab;

        [Header("LLM")]
        [SerializeField] private LlmSettings m_llm = new();

        [Header("Panel placement")]
        [SerializeField] private PanelSettings m_panel = new();

        [Serializable]
        private class LlmSettings
        {
            [Tooltip("OpenAI Responses-compatible endpoint.")]
            public string ApiUrl = "https://aihubmix.com/v1/responses";

            [Tooltip("Stored in plain text in the scene and in the build.")]
            public string ApiKey = "";

            public string Model = "gemini-3.1-pro-preview";

            [Tooltip("System prompt. {class} is replaced with the marker's class name.")]
            [TextArea(3, 8)]
            public string SystemPrompt =
                "You are a professional fire safety training assistant. The user is looking at a \"{class}\" on site through an MR headset. " +
                "Answer the user's questions about this equipment in English, concisely and professionally.";

            [Tooltip("Sent automatically (not shown as a user bubble) the first time a marker's chat is opened. Leave empty to wait for the user.")]
            [TextArea(2, 5)]
            public string FirstMessage = "Please introduce this equipment: what it is used for, what to check during routine inspections, and how to use it in an emergency.";
        }

        [Serializable]
        private class PanelSettings
        {
            [Tooltip("Distance (m) from the head toward the marker where the panel is placed.")]
            [Min(0.2f)] public float Distance = 0.7f;

            [Tooltip("Sideways offset (m) relative to the user's view. Positive = right, negative = left.")]
            public float SideOffset = 0.35f;

            [Tooltip("Vertical offset (m) applied to the panel position.")]
            public float VerticalOffset = -0.05f;

            [Min(0f)] public float FadeDuration = 0.15f;
        }

        private class Session
        {
            public Chatbox Chatbox;
            public ChatRequestBuilder Request;
            public bool Busy;
        }

        private readonly Dictionary<DetectionSpawnMarkerAnim, Session> m_sessions = new();
        private DetectionSpawnMarkerAnim m_openMarker;
        private Transform m_head;

        #region Unity Functions
        private void OnEnable()
        {
            DetectionSpawnMarkerAnim.Clicked += Toggle;
            DetectionSpawnMarkerAnim.Destroyed += Remove;
        }

        private void OnDisable()
        {
            DetectionSpawnMarkerAnim.Clicked -= Toggle;
            DetectionSpawnMarkerAnim.Destroyed -= Remove;
        }
        #endregion

        #region Public Functions
        /// <summary>
        /// Open the chat for this marker, or close it if it is already open.
        /// </summary>
        public void Toggle(DetectionSpawnMarkerAnim marker)
        {
            if (marker == null)
            {
                return;
            }

            if (m_openMarker == marker)
            {
                Close();
            }
            else
            {
                Open(marker);
            }
        }

        public void Close()
        {
            if (m_openMarker != null && m_sessions.TryGetValue(m_openMarker, out var s) && s.Chatbox != null)
            {
                s.Chatbox.ClearInputField();
                s.Chatbox.SetCanvasGroup(0f, false, false, m_panel.FadeDuration);
            }
            m_openMarker = null;
        }

        /// <summary>
        /// Called by a marker when it is destroyed (e.g. on recenter) to release its chat window.
        /// </summary>
        public void Remove(DetectionSpawnMarkerAnim marker)
        {
            if (m_openMarker == marker)
            {
                m_openMarker = null;
            }

            if (m_sessions.TryGetValue(marker, out var s))
            {
                if (s.Chatbox != null)
                {
                    Destroy(s.Chatbox.gameObject);
                }
                _ = m_sessions.Remove(marker);
            }
        }
        #endregion

        #region Panel
        private void Open(DetectionSpawnMarkerAnim marker)
        {
            Close();

            if (m_chatboxPrefab == null)
            {
                Debug.LogError("[MarkerChat] Chatbox prefab is not assigned.");
                return;
            }

            var isNew = !m_sessions.TryGetValue(marker, out var session) || session.Chatbox == null;
            if (isNew)
            {
                session = CreateSession(marker);
                m_sessions[marker] = session;
            }

            PlacePanel(session.Chatbox.transform, marker.transform.position);
            session.Chatbox.SetCanvasGroup(1f, true, true, m_panel.FadeDuration);
            m_openMarker = marker;

            if (isNew && !string.IsNullOrWhiteSpace(m_llm.FirstMessage))
            {
                _ = StartCoroutine(SendCoroutine(marker, session, m_llm.FirstMessage));
            }
        }

        private Session CreateSession(DetectionSpawnMarkerAnim marker)
        {
            var chatbox = Instantiate(m_chatboxPrefab);
            chatbox.name = $"Chatbox ({GetClassName(marker)})";
            chatbox.SetCanvasGroup(0f, false, false, 0f);

            var session = new Session { Chatbox = chatbox };
            chatbox.OnCloseRequested.AddListener(() =>
            {
                if (m_openMarker == marker)
                {
                    Close();
                }
            });
            chatbox.OnSendButtonClicked.AddListener(text =>
            {
                if (!session.Busy && !string.IsNullOrWhiteSpace(text))
                {
                    _ = StartCoroutine(SendCoroutine(marker, session, text));
                }
            });
            return session;
        }

        /// <summary>
        /// Place the panel between the head and the marker, at eye height, facing the user.
        /// </summary>
        private void PlacePanel(Transform panel, Vector3 markerPos)
        {
            if (m_head == null)
            {
                var cam = Camera.main;
                m_head = cam != null ? cam.transform : null;
            }
            if (m_head == null)
            {
                panel.position = markerPos;
                return;
            }

            var dir = markerPos - m_head.position;
            dir.y = 0f;
            if (dir.sqrMagnitude < 1e-4f)
            {
                dir = Vector3.ProjectOnPlane(m_head.forward, Vector3.up);
            }
            dir.Normalize();

            var right = Vector3.Cross(Vector3.up, dir);
            var pos = m_head.position
                      + dir * m_panel.Distance
                      + right * m_panel.SideOffset
                      + Vector3.up * m_panel.VerticalOffset;

            // Face the head (yaw only) so the panel stays square to the user even with a large side offset.
            // World-space canvases are readable when their forward points away from the viewer.
            var facing = Vector3.ProjectOnPlane(pos - m_head.position, Vector3.up);
            if (facing.sqrMagnitude < 1e-4f)
            {
                facing = dir;
            }
            panel.SetPositionAndRotation(pos, Quaternion.LookRotation(facing.normalized, Vector3.up));
        }

        private static string GetClassName(DetectionSpawnMarkerAnim marker)
        {
            return marker.GetYoloClassName().Replace("_", " ").Trim();
        }
        #endregion

        #region LLM
        private IEnumerator SendCoroutine(DetectionSpawnMarkerAnim marker, Session session, string userMessage)
        {
            session.Busy = true;
            var chatbox = session.Chatbox;
            chatbox.SetInputFieldInteractable(false);
            chatbox.BeginAiResponse();

            if (string.IsNullOrWhiteSpace(m_llm.ApiKey) || string.IsNullOrWhiteSpace(m_llm.ApiUrl))
            {
                chatbox.AppendAiChunk("[Error] API URL or API Key is not configured.");
                Finish(session);
                yield break;
            }

            if (session.Request == null)
            {
                session.Request = new ChatRequestBuilder(m_llm.Model);
                _ = session.Request.AddText("system", m_llm.SystemPrompt.Replace("{class}", GetClassName(marker)));
            }
            _ = session.Request.AddText("user", userMessage);

            var reply = new StringBuilder();
            string error = null;
            var client = new ChatClient(m_llm.ApiUrl, m_llm.ApiKey);

            yield return client.SendStreamRequestCoroutine(
                session.Request.GetRequest(),
                chunk =>
                {
                    _ = reply.Append(chunk);
                    if (chatbox != null)
                    {
                        chatbox.AppendAiChunk(chunk);
                    }
                },
                _ => { },
                err => error = err);

            // The marker (and its chatbox) may have been destroyed while waiting
            if (chatbox == null)
            {
                yield break;
            }

            if (!string.IsNullOrEmpty(error))
            {
                Debug.LogError($"[MarkerChat] {error}");
                chatbox.AppendAiChunk("\n[Error] Request failed. Please try again later.");
            }
            else if (reply.Length == 0)
            {
                chatbox.AppendAiChunk("[Error] No response received.");
            }
            else
            {
                _ = session.Request.AddText("assistant", reply.ToString());
            }

            Finish(session);
        }

        private static void Finish(Session session)
        {
            session.Busy = false;
            if (session.Chatbox != null)
            {
                session.Chatbox.EndAiResponse();
                session.Chatbox.SetInputFieldInteractable(true);
            }
        }
        #endregion
    }
}
