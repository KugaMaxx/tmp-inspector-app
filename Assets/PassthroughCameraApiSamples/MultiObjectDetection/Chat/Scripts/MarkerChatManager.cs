using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace PassthroughCameraSamples.MultiObjectDetection
{
    public class MarkerChatManager : MonoBehaviour
    {
        [Header("Chat")]
        [SerializeField] private Chatbox m_chatbox;

        [Header("API")]
        [Tooltip("OpenAI Responses-compatible endpoint.")]
        [SerializeField] private string m_apiUrl = "https://aihubmix.com/v1/responses";

        [Tooltip("Stored in plain text in the scene and in the build.")]
        [SerializeField] private string m_apiKey = "";

        [SerializeField] private string m_model = "gemini-3.1-pro-preview";

        [Tooltip("JPEG quality (1-100) for images sent to the model. Lower = smaller request.")]
        [SerializeField, Range(1, 100)] private int m_jpegQuality = 80;

        [Tooltip("System prompt sent at the start of the conversation.")]
        [TextArea(3, 8)]
        [SerializeField] private string m_systemPrompt =
            "You are a professional fire safety training assistant. The user is wearing an MR headset on site. " +
            "Answer the user's questions in English, concisely and professionally.";

        private class Session
        {
            public Chatbox Chatbox;
            public ChatRequestBuilder Request;
            public bool Busy;
        }

        private Session m_session;

        #region Unity Functions
        private void OnEnable()
        {
            if (m_chatbox == null)
            {
                Debug.LogError("[MarkerChat] Chatbox is not assigned.");
                return;
            }

            m_session ??= new Session { Chatbox = m_chatbox };
            m_chatbox.OnMessageSubmitted += HandleUserMessage;
        }

        private void OnDisable()
        {
            if (m_chatbox != null)
            {
                m_chatbox.OnMessageSubmitted -= HandleUserMessage;
            }
        }
        #endregion

        #region LLM
        private void HandleUserMessage(string text, IReadOnlyList<Texture2D> images)
        {
            if (m_session == null || m_session.Busy || string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            // Encode now, while the textures are guaranteed to be alive (the history keeps them,
            // but the user could clear it later). Encoding is synchronous but the crops are small.
            var imageUrls = new List<string>();
            if (images != null)
            {
                foreach (var image in images)
                {
                    var url = ToDataUrl(image);
                    if (url != null)
                    {
                        imageUrls.Add(url);
                    }
                }
            }

            _ = StartCoroutine(SendCoroutine(m_session, text, imageUrls));
        }

        // Encodes a texture as a JPEG base64 data URL, the format the API accepts in place of an http URL.
        private string ToDataUrl(Texture2D texture)
        {
            if (texture == null)
            {
                return null;
            }

            if (!texture.isReadable)
            {
                Debug.LogWarning($"[MarkerChat] Image '{texture.name}' has no CPU data and can't be encoded, skipped.");
                return null;
            }

            var jpg = texture.EncodeToJPG(m_jpegQuality);
            if (jpg == null || jpg.Length == 0)
            {
                Debug.LogWarning($"[MarkerChat] Failed to encode image '{texture.name}', skipped.");
                return null;
            }

            return "data:image/jpeg;base64," + Convert.ToBase64String(jpg);
        }

        private IEnumerator SendCoroutine(Session session, string userMessage, IReadOnlyList<string> imageUrls)
        {
            session.Busy = true;
            var chatbox = session.Chatbox;
            chatbox.SetInputFieldInteractable(false);
            chatbox.BeginAiResponse();

            if (string.IsNullOrWhiteSpace(m_apiKey) || string.IsNullOrWhiteSpace(m_apiUrl))
            {
                chatbox.AppendAiChunk("[Error] API URL or API Key is not configured.");
                Finish(session);
                yield break;
            }

            if (session.Request == null)
            {
                session.Request = new ChatRequestBuilder(m_model);
                _ = session.Request.AddMessage("system", m_systemPrompt);
            }
            _ = session.Request.AddMessage("user", userMessage, imageUrls);

            var reply = new StringBuilder();
            string error = null;
            var client = new ChatClient(m_apiUrl, m_apiKey);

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

            // The chatbox may have been destroyed while waiting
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
                _ = session.Request.AddMessage("assistant", reply.ToString());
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
