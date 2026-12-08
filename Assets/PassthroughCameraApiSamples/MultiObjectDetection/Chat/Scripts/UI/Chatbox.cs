using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Events;
using System.Collections;
using Oculus.Interaction;

public class Chatbox : MonoBehaviour
{
    [SerializeField] private TMP_Text label;

    [Header("Chat Content")]
    [SerializeField] private ScrollRect scrollRect;
    [SerializeField] private ChatboxBubble chatboxBubble;
    
    [Header("Chat Input Field")]
    [SerializeField] private TMP_InputField inputField;
    [SerializeField] private Toggle inputSendButton;

    [Header("Interaction")]
    [SerializeField] private CanvasGroup canvasGroup;
    [SerializeField] private RayInteractable rayInteractable;
    [SerializeField] private PokeInteractable pokeInteractable;

    [Header("Events")]
    public UnityEvent<string> OnTextFieldEndEdit;
    public UnityEvent<string> OnSendButtonClicked;

    private Coroutine canvasCoroutine;

    private TouchScreenKeyboard keyboard;

    // Live preview bubble that mirrors the input field while typing, before sending.
    private ChatboxBubble userDraftBubble;

    // Bubble the LLM response is currently streaming into (null when idle).
    private ChatboxBubble aiResponseBubble;

    // Awake is called when the script instance is being loaded
    private void Awake()
    {
        // TMP won't open the keyboard automatically
        inputField.readOnly = true;

        inputField.onValueChanged.AddListener((text) =>
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                inputSendButton.interactable = false;
                inputSendButton.isOn = false;
            }
            else
            {
                inputSendButton.interactable = true;
                inputSendButton.isOn = true;
            }

            UpdateUserDraftBubble(text);
        });
    }

    private void OnEnable()
    {
        inputField.onSelect.AddListener(HandleTextFieldSelected);
        inputField.onEndEdit.AddListener(HandleTextFieldEndEdit);
        inputSendButton.onValueChanged.AddListener(HandleSendButtonChanged);
    }

    private void OnDisable()
    {
        inputField.onSelect.RemoveListener(HandleTextFieldSelected);
        inputField.onEndEdit.RemoveListener(HandleTextFieldEndEdit);
        inputSendButton.onValueChanged.RemoveListener(HandleSendButtonChanged);
    }

    private void Update()
    {
        PollKeyboard();
    }
    
    private void PollKeyboard()
    {
        if (keyboard == null)
        {
            return;
        }

        // Mirror the live keyboard buffer into the field while typing.
        if (keyboard.status == TouchScreenKeyboard.Status.Visible)
        {
            inputField.text = keyboard.text;
            return;
        }

        // Keep whatever was typed.
        if (keyboard.status == TouchScreenKeyboard.Status.Done)
        {
            inputField.text = keyboard.text;
        }

        keyboard = null;
    }

    #region Event Handlers
    private void HandleTextFieldSelected(string text)
    {
        // If the keyboard is already open, do not open a new one.
        if (keyboard != null && keyboard.active)
        {
            return;
        }

        keyboard = TouchScreenKeyboard.Open(
            inputField.text,
            TouchScreenKeyboardType.Default,
            autocorrection: false,
            multiline: inputField.lineType != TMP_InputField.LineType.SingleLine,
            secure: false,
            alert: false,
            textPlaceholder: "");
    }

    private void HandleTextFieldEndEdit(string text)
    {
        // OnTextFieldEndEdit?.Invoke(text);
        // ClearInputField();
    }

    private void HandleSendButtonChanged(bool isOn)
    {
        if (!isOn && !string.IsNullOrWhiteSpace(inputField.text))
        {
            string message = inputField.text;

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
            if (userDraftBubble != null)
            {
                Destroy(userDraftBubble.gameObject);
                userDraftBubble = null;
            }
            return;
        }

        if (userDraftBubble == null)
        {
            userDraftBubble = AddBubble(ChatboxBubble.BubbleType.User, text);
        }
        else
        {
            userDraftBubble.SetBubble(ChatboxBubble.BubbleType.User, text);
            ScrollToBottom();
        }
    }

    // Freeze the current draft as the sent message; the LLM call happens after this.
    private void SubmitUserDraftBubble(string finalText)
    {
        if (userDraftBubble != null)
        {
            userDraftBubble.SetBubble(ChatboxBubble.BubbleType.User, finalText);
        }
        else
        {
            AddBubble(ChatboxBubble.BubbleType.User, finalText);
        }

        // Release the reference so the next keystroke starts a fresh draft.
        userDraftBubble = null;
    }
    #endregion

    #region AI Response Bubble
    // Spawn an empty AI bubble and start streaming into it.
    public void BeginAiResponse()
    {
        aiResponseBubble = AddBubble(ChatboxBubble.BubbleType.AI, "");
    }

    // Append a streamed chunk to the current AI response bubble.
    public void AppendAiChunk(string chunk)
    {
        if (aiResponseBubble != null)
        {
            aiResponseBubble.AppendText(chunk);
        }
    }

    // Finish the current AI response; the next BeginAiResponse starts a fresh bubble.
    public void EndAiResponse()
    {
        aiResponseBubble = null;
    }
    #endregion

    #region Chat Bubble Management
    private ChatboxBubble AddBubble(ChatboxBubble.BubbleType bubbleType, string text)
    {
        // Validate components
        if (scrollRect == null || chatboxBubble == null)
        {
            Debug.LogWarning("[Chatbox] Cannot add bubble because Scroll Rect or Chatbox Bubble is not assigned.");
            return null;
        }

        // Instantiate a new ChatboxBubble
        ChatboxBubble newChatboxBubble = Instantiate(chatboxBubble, scrollRect.content);

        // Set the bubble type and text
        newChatboxBubble.SetBubble(bubbleType, text);

        ScrollToBottom();

        return newChatboxBubble;
    }

    public void ScrollToBottom()
    {
        if (scrollRect != null)
        {
            LayoutRebuilder.ForceRebuildLayoutImmediate(scrollRect.content);
            Canvas.ForceUpdateCanvases();
            scrollRect.verticalNormalizedPosition = 0f;
        }
    }
    #endregion

    public void ClearInputField()
    {
        if (keyboard != null)
        {
            keyboard.active = false;
            keyboard = null;
        }

        inputField.text = "";
    }

    public void SetLabel(string text)
    {
        if (label != null)
        {
            label.text = text;
        }
    }

    public void SetInputFieldInteractable(bool interactable)
    {
        inputField.interactable = interactable;
        inputSendButton.interactable = interactable;
    }

    public bool IsInputFieldInteractable()
    {
        return inputField.interactable;
    }

    public void SetCanvasGroup(float alpha, bool interactable, bool blocksRaycasts, float duration = 0f)
    {
        if (canvasCoroutine != null)        
        {
            StopCoroutine(canvasCoroutine);
        }
        
        canvasCoroutine = StartCoroutine(FadeCanvasGroupCoroutine(alpha, interactable, blocksRaycasts, duration));
    }

    public IEnumerator FadeCanvasGroupCoroutine(float alpha, bool interactable, bool blocksRaycasts, float duration)
    {
        if (canvasGroup == null) yield break;

        float startAlpha = canvasGroup.alpha;
        float elapsedTime = 0f;

        while (elapsedTime < duration)
        {
            elapsedTime += Time.deltaTime;
            float newAlpha = Mathf.Lerp(startAlpha, alpha, elapsedTime / duration);
            canvasGroup.alpha = newAlpha;
            yield return null;
        }

        canvasGroup.alpha = alpha;
        canvasGroup.interactable = interactable;
        canvasGroup.blocksRaycasts = blocksRaycasts;

        if (rayInteractable != null)
        {
            rayInteractable.enabled = interactable;
        }

        if (pokeInteractable != null)
        {
            pokeInteractable.enabled = interactable;
        }
    }
}
