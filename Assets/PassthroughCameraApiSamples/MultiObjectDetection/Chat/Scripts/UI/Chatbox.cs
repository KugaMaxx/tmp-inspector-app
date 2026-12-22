using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using System.Collections;
using System.Collections.Generic;
using PassthroughCameraSamples.MultiObjectDetection;

public class Chatbox : MonoBehaviour
{
    [Header("Chat Content")]
    [SerializeField] private ScrollRect m_contentScrollRect;
    [SerializeField] private ChatboxBubble m_chatboxBubble;

    [Header("Chat Input Field (required)")]
    [SerializeField] private TMP_InputField m_inputField;
    [SerializeField] private Toggle m_inputSendButton;

    [Header("Chat Attachments")]
    [Tooltip("Horizontal scroll view that holds images waiting to be sent.")]
    [SerializeField] private ScrollRect m_attachmentScrollRect;
    [SerializeField] private ChatboxImage m_chatboxImage;

    [Header("Visibility")]
    [Tooltip("Required. Fades all UI under the canvas and blocks UI raycasts while hidden.")]
    [SerializeField] private CanvasGroup m_canvasGroup;
    [Tooltip("Objects deactivated once hidden (visuals, grab handles, canvas). " +
             "Leave empty to use all direct children of this object. Never add this object itself.")]
    [SerializeField] private GameObject[] m_hideTargets;
    [Tooltip("Optional button that hides the panel (e.g. the top-right X).")]
    [SerializeField] private Toggle m_closeButton;
    [SerializeField, Min(0f)] private float m_closeFadeDuration = 0.15f;

    [Header("Events")]
    public UnityEvent<string> OnTextFieldEndEdit;
    public UnityEvent<string> OnSendButtonClicked;
    public UnityEvent OnCloseRequested;

    private Coroutine m_canvasCoroutine;

    private TouchScreenKeyboard m_keyboard;

    // Live preview bubble that mirrors the input field while typing, before sending.
    private ChatboxBubble m_userDraftBubble;

    // Bubble the LLM response is currently streaming into (null when idle).
    private ChatboxBubble m_aiResponseBubble;

    // Images waiting to be sent, one per marker. The marker owns the texture.
    private readonly Dictionary<DetectionSpawnMarker, ChatboxImage> m_attachments = new();

    // Awake is called when the script instance is being loaded
    private void Awake()
    {
        // TMP won't open the keyboard automatically
        if (m_inputField != null)
        {
            m_inputField.readOnly = true;

            m_inputField.onValueChanged.AddListener((text) =>
            {
                var hasText = !string.IsNullOrWhiteSpace(text);
                m_inputSendButton.interactable = hasText;
                m_inputSendButton.isOn = hasText;

                UpdateUserDraftBubble(text);
            });
        }
    }

    private void OnEnable()
    {
        if (m_inputField != null)
        {
            m_inputField.onSelect.AddListener(HandleTextFieldSelected);
            m_inputField.onEndEdit.AddListener(HandleTextFieldEndEdit);
        }

        if (m_inputSendButton != null)
        {
            m_inputSendButton.onValueChanged.AddListener(HandleSendButtonChanged);
        }

        if (m_closeButton != null)
        {
            m_closeButton.onValueChanged.AddListener(HandleCloseButtonChanged);
        }

        DetectionSpawnMarker.Clicked += HandleMarkerClicked;
        DetectionSpawnMarker.Destroyed += HandleMarkerDestroyed;
    }

    private void OnDisable()
    {
        if (m_inputField != null)
        {
            m_inputField.onSelect.RemoveListener(HandleTextFieldSelected);
            m_inputField.onEndEdit.RemoveListener(HandleTextFieldEndEdit);
        }

        if (m_inputSendButton != null)
        {
            m_inputSendButton.onValueChanged.RemoveListener(HandleSendButtonChanged);
        }

        if (m_closeButton != null)
        {
            m_closeButton.onValueChanged.RemoveListener(HandleCloseButtonChanged);
        }

        DetectionSpawnMarker.Clicked -= HandleMarkerClicked;
        DetectionSpawnMarker.Destroyed -= HandleMarkerDestroyed;
    }

    private void Update()
    {
        PollKeyboard();
    }

    private void PollKeyboard()
    {
        if (m_keyboard == null)
        {
            return;
        }

        // Mirror the live keyboard buffer into the field while typing.
        if (m_keyboard.status == TouchScreenKeyboard.Status.Visible)
        {
            m_inputField.text = m_keyboard.text;
            return;
        }

        // Keep whatever was typed.
        if (m_keyboard.status == TouchScreenKeyboard.Status.Done)
        {
            m_inputField.text = m_keyboard.text;
        }

        m_keyboard = null;
        DeselectInputField();
    }

    // onSelect only fires when the selection changes, so release it once the keyboard is gone;
    // otherwise the next click on the still-selected field won't open the keyboard again.
    private void DeselectInputField()
    {
        var eventSystem = EventSystem.current;
        if (eventSystem != null && m_inputField != null &&
            eventSystem.currentSelectedGameObject == m_inputField.gameObject)
        {
            eventSystem.SetSelectedGameObject(null);
        }
    }

    #region Event Handlers
    private void HandleTextFieldSelected(string text)
    {
        // If the keyboard is already open, do not open a new one.
        if (m_keyboard != null && m_keyboard.active)
        {
            return;
        }

        m_keyboard = TouchScreenKeyboard.Open(
            m_inputField.text,
            TouchScreenKeyboardType.Default,
            autocorrection: false,
            multiline: m_inputField.lineType != TMP_InputField.LineType.SingleLine,
            secure: false,
            alert: false,
            textPlaceholder: "");
    }

    private void HandleTextFieldEndEdit(string text)
    {
        // OnTextFieldEndEdit?.Invoke(text);
        // ClearInputField();
    }

    private void HandleCloseButtonChanged(bool isOn)
    {
        // UISet buttons are Toggles; reset so the next press fires again.
        m_closeButton.SetIsOnWithoutNotify(false);

        // Hide right away, even when no manager is listening.
        ClearInputField();
        SetCanvasGroup(0f, false, false, m_closeFadeDuration);

        // Let a manager (e.g. MarkerChatManager) update its state.
        OnCloseRequested?.Invoke();
    }

    private void HandleSendButtonChanged(bool isOn)
    {
        if (!isOn && !string.IsNullOrWhiteSpace(m_inputField.text))
        {
            string message = m_inputField.text;

            // Submit the live preview bubble as the final user message.
            SubmitUserDraftBubble(message);

            // Notify any listeners that the user has sent a message.
            OnSendButtonClicked?.Invoke(message);

            // Clear the input field and close the keyboard.
            ClearInputField();
        }
    }
    #endregion

    #region User Draft Bubble
    // Keep a User bubble in sync with what's currently typed in the input field.
    private void UpdateUserDraftBubble(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            // Nothing typed (or field cleared): drop any existing draft.
            if (m_userDraftBubble != null)
            {
                Destroy(m_userDraftBubble.gameObject);
                m_userDraftBubble = null;
            }
            return;
        }

        if (m_userDraftBubble == null)
        {
            m_userDraftBubble = AddBubble(ChatboxBubble.BubbleType.User, text);
        }
        else
        {
            m_userDraftBubble.SetBubble(ChatboxBubble.BubbleType.User, text);
            ScrollToBottom();
        }
    }

    // Freeze the current draft as the sent message; the LLM call happens after this.
    private void SubmitUserDraftBubble(string finalText)
    {
        if (m_userDraftBubble != null)
        {
            m_userDraftBubble.SetBubble(ChatboxBubble.BubbleType.User, finalText);
        }
        else
        {
            m_userDraftBubble = AddBubble(ChatboxBubble.BubbleType.User, finalText);
        }

        // Images go above the text bubble: add them at the end, then move the text bubble after them.
        SubmitAttachments();
        if (m_userDraftBubble != null)
        {
            m_userDraftBubble.transform.SetAsLastSibling();
            ScrollToBottom();
        }

        // Release the reference so the next keystroke starts a fresh draft.
        m_userDraftBubble = null;
    }
    #endregion

    #region AI Response Bubble
    // Spawn an empty AI bubble and start streaming into it.
    public void BeginAiResponse()
    {
        m_aiResponseBubble = AddBubble(ChatboxBubble.BubbleType.AI, "");
    }

    // Append a streamed chunk to the current AI response bubble.
    public void AppendAiChunk(string chunk)
    {
        if (m_aiResponseBubble != null)
        {
            m_aiResponseBubble.AppendText(chunk);
        }
    }

    // Finish the current AI response; the next BeginAiResponse starts a fresh bubble.
    public void EndAiResponse()
    {
        m_aiResponseBubble = null;
    }
    #endregion

    #region Attachments
    private void HandleMarkerClicked(DetectionSpawnMarker marker)
    {
        if (marker == null || m_attachments.ContainsKey(marker))
        {
            return;
        }

        if (marker.Snapshot == null)
        {
            Debug.LogWarning($"[Chatbox] Marker '{marker.GetYoloClassName()}' has no snapshot, nothing to attach.");
            return;
        }

        if (m_attachmentScrollRect == null || m_chatboxImage == null)
        {
            Debug.LogWarning("[Chatbox] Cannot add attachment because Attachment Scroll Rect or Chatbox Image is not assigned.");
            return;
        }

        var image = Instantiate(m_chatboxImage, m_attachmentScrollRect.content);
        image.SetImage(marker.Snapshot, marker.GetYoloClassName());
        image.SetRemovable(true);
        image.Clicked += HandleAttachmentClicked;
        m_attachments.Add(marker, image);

        // Show the newest attachment (at the right end)
        LayoutRebuilder.ForceRebuildLayoutImmediate(m_attachmentScrollRect.content);
        m_attachmentScrollRect.horizontalNormalizedPosition = 1f;
    }

    // The attachment holds its own copy of the image, so it stays in the tray.
    // Only forget the marker, so a destroyed marker can't block or duplicate anything.
    private void HandleMarkerDestroyed(DetectionSpawnMarker marker)
    {
        if (marker != null)
        {
            _ = m_attachments.Remove(marker);
        }
    }

    // Pressing an attachment removes it from the tray; its marker can then be added again.
    private void HandleAttachmentClicked(ChatboxImage image)
    {
        RemoveAttachmentEntry(image);
        image.Clicked -= HandleAttachmentClicked;
        Destroy(image.gameObject);
    }

    private void RemoveAttachmentEntry(ChatboxImage image)
    {
        foreach (var pair in m_attachments)
        {
            if (pair.Value == image)
            {
                _ = m_attachments.Remove(pair.Key);
                return;
            }
        }
    }

    // Move every attachment from the tray into the chat history, in tray order, then empty the tray.
    private void SubmitAttachments()
    {
        if (m_attachmentScrollRect == null)
        {
            return;
        }

        var content = m_attachmentScrollRect.content;
        var images = new List<ChatboxImage>();
        for (var i = 0; i < content.childCount; i++)
        {
            if (content.GetChild(i).TryGetComponent<ChatboxImage>(out var image))
            {
                images.Add(image);
            }
        }

        foreach (var image in images)
        {
            if (image.Texture != null)
            {
                _ = AddImageBubble(ChatboxBubble.BubbleType.User, image.Texture, image.Label);
            }

            image.Clicked -= HandleAttachmentClicked;
            Destroy(image.gameObject);
        }

        m_attachments.Clear();
    }
    #endregion

    #region Chat Bubble Management
    private ChatboxBubble AddBubble(ChatboxBubble.BubbleType bubbleType, string text)
    {
        // Validate components
        if (m_contentScrollRect == null || m_chatboxBubble == null)
        {
            Debug.LogWarning("[Chatbox] Cannot add bubble because Scroll Rect or Chatbox Bubble is not assigned.");
            return null;
        }

        // Instantiate a new ChatboxBubble
        ChatboxBubble newChatboxBubble = Instantiate(m_chatboxBubble, m_contentScrollRect.content);

        // Set the bubble type and text
        newChatboxBubble.SetBubble(bubbleType, text);

        ScrollToBottom();

        return newChatboxBubble;
    }

    // Add one image to the chat history, aligned like a bubble of the same type.
    public ChatboxImage AddImageBubble(ChatboxBubble.BubbleType bubbleType, Texture2D texture, string label = null)
    {
        if (m_contentScrollRect == null || m_chatboxImage == null)
        {
            Debug.LogWarning("[Chatbox] Cannot add image bubble because Scroll Rect or Chatbox Image is not assigned.");
            return null;
        }

        var image = Instantiate(m_chatboxImage, m_contentScrollRect.content);
        image.SetImage(texture, label);
        image.SetBubble(bubbleType);

        ScrollToBottom();

        return image;
    }

    public void ScrollToBottom()
    {
        if (m_contentScrollRect != null)
        {
            LayoutRebuilder.ForceRebuildLayoutImmediate(m_contentScrollRect.content);
            Canvas.ForceUpdateCanvases();
            m_contentScrollRect.verticalNormalizedPosition = 0f;
        }
    }
    #endregion

    public void ClearInputField()
    {
        if (m_keyboard != null)
        {
            m_keyboard.active = false;
            m_keyboard = null;
        }

        m_inputField.text = "";
        DeselectInputField();
    }

    public void SetInputFieldInteractable(bool interactable)
    {
        m_inputField.interactable = interactable;
        m_inputSendButton.interactable = interactable;
    }

    public bool IsInputFieldInteractable()
    {
        return m_inputField.interactable;
    }

    public void SetCanvasGroup(float alpha, bool interactable, bool blocksRaycasts, float duration = 0f)
    {
        if (m_canvasCoroutine != null)
        {
            StopCoroutine(m_canvasCoroutine);
        }

        m_canvasCoroutine = StartCoroutine(FadeCanvasGroupCoroutine(alpha, interactable, blocksRaycasts, duration));
    }

    public IEnumerator FadeCanvasGroupCoroutine(float alpha, bool interactable, bool blocksRaycasts, float duration)
    {
        var hiding = !interactable;

        if (!hiding)
        {
            SetChatboxActive(true);
        }

        var startAlpha = m_canvasGroup.alpha;
        var elapsedTime = 0f;

        while (elapsedTime < duration)
        {
            elapsedTime += Time.deltaTime;
            m_canvasGroup.alpha = Mathf.Lerp(startAlpha, alpha, elapsedTime / duration);
            yield return null;
        }

        m_canvasGroup.alpha = alpha;
        SetChatboxActive(false);
    }

    // Deactivate children instead of this object, so this script and its coroutines keep running.
    private void SetChatboxActive(bool value)
    {
        foreach (Transform child in transform)
        {
            child.gameObject.SetActive(value);
        }
    }
}
