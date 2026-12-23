using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using System.Collections;
using System.Collections.Generic;
using Oculus.Interaction;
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

    [Header("Controls")]
    [Tooltip("Toggles the panel: hides it when shown, shows it just above the left hand / controller when hidden.")]
    [SerializeField] private OVRInput.RawButton m_toggleButton = OVRInput.RawButton.Start;
    [Tooltip("Offset from the left hand / controller, in the hand / controller's local space, where the panel appears. " +
             "Local space keeps the distance to the panel constant when the hand rotates.")]
    [SerializeField] private Vector3 m_showOffset = new(0f, 0.15f, 0f);

    [Header("Events")]
    public UnityEvent<string> OnTextFieldEndEdit;
    public UnityEvent<string> OnSendButtonClicked;
    public UnityEvent OnCloseRequested;

    /// <summary>
    /// Raised when the user sends a message, with the image textures that were submitted alongside it
    /// (the copies now shown in the chat history). Empty when no attachments were sent.
    /// </summary>
    public event Action<string, IReadOnlyList<Texture2D>> OnMessageSubmitted;

    private Coroutine m_canvasCoroutine;

    /// <summary>
    /// Controls whether the panel is shown or hidden.
    /// </summary>
    // Panel Visibility
    public bool IsVisible { get; private set; } = false;
    // Authored world rotation of the panel in the scene; reused when the panel is shown again.
    private Quaternion m_initialWorldRotation = Quaternion.identity;
    // Camera rig used to find the left hand / controller pose when showing the panel.
    private OVRCameraRig m_cameraRig;
    // While true the panel tracks the left hand / controller; cleared by Hide(), ShowAt() or when it is grabbed.
    private bool m_followLeftHand;
    // Grabbables on this object (panel move / scale / rotate handles); any of them selecting means "grabbed".
    private Grabbable[] m_grabbables;

    private TouchScreenKeyboard m_keyboard;

    // Live preview bubble that mirrors the input field while typing, before sending.
    private ChatboxBubble m_userDraftBubble;

    // Bubble the LLM response is currently streaming into (null when idle).
    private ChatboxBubble m_aiResponseBubble;

    // Textures submitted with the current message (history copies). Filled by SubmitAttachments,
    // published via OnMessageSubmitted, then cleared.
    private readonly List<Texture2D> m_attachmentImages = new();

    // Awake is called when the script instance is being loaded
    private void Awake()
    {
        if (!IsVisible)
        {
            Hide();
        }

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
    }

    private void Update()
    {
        PollKeyboard();

        if (OVRInput.GetUp(m_toggleButton))
        {
            ToggleVisibility();
        }
    }

    private void LateUpdate()
    {
        if (!IsVisible || !m_followLeftHand)
        {
            return;
        }

        // The system keyboard takes input focus and the hand pose becomes invalid; don't drag the panel with it.
        if (!OVRManager.hasInputFocus)
        {
            return;
        }

        // Grabbing the panel (move, scale or rotate handle) stops the follow: it stays where the user puts it.
        if (IsGrabbed())
        {
            m_followLeftHand = false;
            return;
        }

        // Follow the hand / controller in world space; run in LateUpdate so the hand anchors are up to date.
        if (TryGetLeftHandPose(out var position, out var rotation))
        {
            transform.SetPositionAndRotation(position, rotation);
        }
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
        Debug.Log($"[Chatbox] Input field selected. keyboard={(m_keyboard != null)} " +
                  $"status={(m_keyboard != null ? m_keyboard.status.ToString() : "-")} " +
                  $"active={(m_keyboard != null && m_keyboard.active)} " +
                  $"hasInputFocus={OVRManager.hasInputFocus}");

        // Pin the panel where it is while typing, so it doesn't jump when the keyboard takes input focus.
        m_followLeftHand = false;

        if (m_keyboardRoutine != null)
        {
            StopCoroutine(m_keyboardRoutine);
        }
        m_keyboardRoutine = StartCoroutine(OpenKeyboardRoutine());
    }

    // On Quest, Unity can still consider the previous keyboard open after the system keyboard was dismissed,
    // and Open() then returns that stale instance without showing anything. Close it explicitly, wait a frame,
    // then open a fresh one. Opening outside the select callback also lets us release the selection safely.
    private Coroutine m_keyboardRoutine;

    private IEnumerator OpenKeyboardRoutine()
    {
        if (m_keyboard != null)
        {
            m_keyboard.active = false;
            m_keyboard = null;
            yield return null;
        }

        m_keyboard = TouchScreenKeyboard.Open(
            m_inputField.text,
            TouchScreenKeyboardType.Default,
            autocorrection: false,
            multiline: m_inputField.lineType != TMP_InputField.LineType.SingleLine,
            secure: false,
            alert: false,
            textPlaceholder: "");

        Debug.Log($"[Chatbox] Keyboard opened. status={m_keyboard?.status} active={m_keyboard?.active}");

        // The field is read-only and PollKeyboard mirrors the text, so selection isn't needed.
        // Releasing it makes every later click fire onSelect again.
        yield return null;
        DeselectInputField();
        m_keyboardRoutine = null;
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
        Hide();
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
            OnMessageSubmitted?.Invoke(message, m_attachmentImages);
            m_attachmentImages.Clear();

            // Clear the input field and close the keyboard.
            ClearInputField();
        }
    }
    #endregion

    #region Visibility Toggle
    /// <summary>
    /// Toggle button handler: hides the panel when it is shown, or shows it above the left hand when it is hidden.
    /// </summary>
    private void ToggleVisibility()
    {
        if (IsVisible)
        {
            Hide();
        }
        else
        {
            Show();
        }
    }

    /// <summary>
    /// Show the panel above the current pose of the left hand / controller.
    /// It keeps following the hand until it is grabbed (or hidden).
    /// </summary>
    public void Show()
    {
        if (TryGetLeftHandPose(out var position, out var rotation))
        {
            ShowAt(position, rotation);
        }
        else
        {
            ShowAt(transform.position, transform.rotation);
        }

        m_followLeftHand = true;
    }

    /// <summary>Show the panel at a world position and rotation (static, it does not follow the hand).</summary>
    public void ShowAt(Vector3 worldPosition, Quaternion worldRotation)
    {
        m_followLeftHand = false;
        IsVisible = true;
        transform.SetPositionAndRotation(worldPosition, worldRotation);
        SetCanvasGroup(1f, true, true, m_closeFadeDuration);
    }

    /// <summary>Hide the panel (fade out, clear the input and release UI raycasts).</summary>
    public void Hide()
    {
        IsVisible = false;
        m_followLeftHand = false;
        ClearInputField();
        SetCanvasGroup(0f, false, false, m_closeFadeDuration);

        // Let a manager (e.g. MarkerChatManager) update its state.
        OnCloseRequested?.Invoke();
    }

    // Current pose of the left hand (or controller when hand tracking is not active), a bit above it.
    // The rotation follows the hand / controller orientation, keeping the panel's authored reading tilt.
    private bool TryGetLeftHandPose(out Vector3 position, out Quaternion rotation)
    {
        position = transform.position;
        rotation = m_initialWorldRotation;

        if (m_cameraRig == null)
        {
            m_cameraRig = FindFirstObjectByType<OVRCameraRig>();
        }
        if (m_cameraRig == null || m_cameraRig.leftHandAnchor == null)
        {
            return false;
        }

        // leftHandAnchor follows the left hand when hand tracking is active and falls back to the left controller.
        // The offset is applied in the hand / controller's local space so the panel keeps a constant distance
        // to the hand whatever way the hand is rotated.
        var leftHand = m_cameraRig.leftHandAnchor;
        position = leftHand.position + leftHand.rotation * m_showOffset;
        rotation = leftHand.rotation * m_initialWorldRotation;

        return true;
    }

    // True while any of the panel's Grabbables (move / scale / rotate) is being held.
    private bool IsGrabbed()
    {
        if (m_grabbables == null)
        {
            m_grabbables = GetComponents<Grabbable>();
        }

        foreach (var grabbable in m_grabbables)
        {
            if (grabbable != null && grabbable.SelectingPointsCount > 0)
            {
                return true;
            }
        }

        return false;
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
        if (marker == null)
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

        // Show the newest attachment (at the right end)
        LayoutRebuilder.ForceRebuildLayoutImmediate(m_attachmentScrollRect.content);
        m_attachmentScrollRect.horizontalNormalizedPosition = 1f;
    }

    // Pressing an attachment removes it from the tray.
    private void HandleAttachmentClicked(ChatboxImage image)
    {
        image.Clicked -= HandleAttachmentClicked;
        Destroy(image.gameObject);
    }

    // Move every attachment from the tray into the chat history, in tray order, then empty the tray.
    // Records the history copies' textures in m_attachmentImages (valid after the tray images are destroyed).
    private void SubmitAttachments()
    {
        m_attachmentImages.Clear();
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
                var bubble = AddImageBubble(ChatboxBubble.BubbleType.User, image.Texture, image.Label);
                if (bubble != null && bubble.Texture != null)
                {
                    m_attachmentImages.Add(bubble.Texture);
                }
            }

            image.Clicked -= HandleAttachmentClicked;
            Destroy(image.gameObject);
        }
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

        if (m_inputField != null)
        {
            m_inputField.text = "";
        }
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
        m_canvasGroup.interactable = interactable;
        m_canvasGroup.blocksRaycasts = blocksRaycasts;
        // Deactivate the children only once the fade-out has finished, so a shown panel stays visible.
        SetChatboxActive(!hiding);
    }

    // Deactivate children instead of this object, so this script and its coroutines keep running.
    private void SetChatboxActive(bool value)
    {
        if (m_hideTargets != null && m_hideTargets.Length > 0)
        {
            foreach (var target in m_hideTargets)
            {
                if (target != null && target != gameObject)
                {
                    target.SetActive(value);
                }
            }
            return;
        }

        foreach (Transform child in transform)
        {
            child.gameObject.SetActive(value);
        }
    }
}
