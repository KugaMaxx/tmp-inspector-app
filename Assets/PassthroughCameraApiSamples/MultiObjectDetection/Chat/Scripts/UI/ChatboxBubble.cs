using System;
using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class ChatboxBubble : MonoBehaviour
{
    public enum BubbleType
    {
        User,
        AI
    }

    [Header("Chatbox Bubble Settings")]
    [SerializeField] private TMP_Text bubbleText;
    [SerializeField] private Animator bubbleAnimator;
    [SerializeField] private VerticalLayoutGroup bubbleLayoutGroup;
    [SerializeField] private float typingInterval = 0.03f;
    [SerializeField] private float loadingDotInterval = 0.4f;

    private Coroutine typingCoroutine;
    private Coroutine loadingCoroutine;
    private string targetText = "";
    private string convertedText = "";
    private int visibleCount = 0;
    private Chatbox parentChatbox;

    private void Awake()
    {
        parentChatbox = GetComponentInParent<Chatbox>();
    }

    // Start is called once before the first execution of Update after the MonoBehaviour is created
    void Start()
    {
        
    }

    // Update is called once per frame
    void Update()
    {
        
    }

    public void SetBubble(BubbleType bubbleType, string text)
    {
        // Set bubble appearance based on the type
        if (bubbleType == BubbleType.User)
        {
            bubbleAnimator.SetLayerWeight(0, 1f);
            bubbleAnimator.SetLayerWeight(1, 0f);
            bubbleLayoutGroup.padding = new RectOffset(50, 0, 0, 0);
            bubbleText.text = MarkdownToTMP.Convert(text);
            bubbleText.maxVisibleCharacters = 99999;
        }
        else
        {
            bubbleAnimator.SetLayerWeight(0, 0f);
            bubbleAnimator.SetLayerWeight(1, 1f);
            bubbleLayoutGroup.padding = new RectOffset(0, 50, 0, 0);
            targetText = text;
            convertedText = MarkdownToTMP.Convert(targetText);
            visibleCount = 0;
            bubbleText.maxVisibleCharacters = 99999;
            bubbleText.text = "";

            // Start the typewriter effect
            StopTypewriter();
            if (!string.IsNullOrEmpty(targetText))
            {
                StopLoadingAnimation();
                typingCoroutine = StartCoroutine(TypewriterCoroutine());
            }
            else
            {
                StartLoadingAnimation();
            }
        }
    }

    public void AppendText(string newText)
    {
        targetText += newText;
        // Re-convert the whole buffer so tags spanning chunk boundaries resolve.
        convertedText = MarkdownToTMP.Convert(targetText);

        if (!string.IsNullOrEmpty(targetText))
        {
            StopLoadingAnimation();
        }

        if (typingCoroutine == null)
        {
            typingCoroutine = StartCoroutine(TypewriterCoroutine());
        }
    }

    private void StopTypewriter()
    {
        if (typingCoroutine != null)
        {
            StopCoroutine(typingCoroutine);
            typingCoroutine = null;
        }
    }

    private void StartLoadingAnimation()
    {
        if (loadingCoroutine != null) StopCoroutine(loadingCoroutine);
        loadingCoroutine = StartCoroutine(LoadingCoroutine());
    }

    private void StopLoadingAnimation()
    {
        if (loadingCoroutine != null)
        {
            StopCoroutine(loadingCoroutine);
            loadingCoroutine = null;
        }
    }

    private IEnumerator LoadingCoroutine()
    {
        int dotCount = 0;
        while (true)
        {
            dotCount = dotCount % 5 + 1;
            bubbleText.text = new string('.', dotCount);

            if (parentChatbox != null)
            {
                parentChatbox.ScrollToBottom();
            }

            yield return new WaitForSeconds(loadingDotInterval);
        }
    }

    private IEnumerator TypewriterCoroutine()
    {
        while (true)
        {
            int total = MarkdownToTMP.CountVisible(convertedText);

            if (visibleCount >= total)
            {
                // Caught up to what's streamed so far; wait one frame and re-check.
                yield return null;
                if (visibleCount >= MarkdownToTMP.CountVisible(convertedText)) break;
                continue;
            }

            visibleCount++;
            bubbleText.text = MarkdownToTMP.BuildVisiblePrefix(convertedText, visibleCount);

            if (parentChatbox != null)
            {
                parentChatbox.ScrollToBottom();
            }

            yield return new WaitForSeconds(typingInterval);
        }
        typingCoroutine = null;
    }
}
