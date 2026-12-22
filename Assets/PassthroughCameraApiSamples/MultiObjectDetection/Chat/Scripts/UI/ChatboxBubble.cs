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
    [SerializeField] private TMP_Text m_bubbleText;
    [SerializeField] private Animator m_bubbleAnimator;
    [SerializeField] private VerticalLayoutGroup m_bubbleLayoutGroup;
    [SerializeField] private float m_typingInterval = 0.03f;
    [SerializeField] private float m_loadingDotInterval = 0.4f;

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
            m_bubbleAnimator.SetLayerWeight(0, 1f);
            m_bubbleAnimator.SetLayerWeight(1, 0f);
            m_bubbleLayoutGroup.padding = new RectOffset(50, 0, 0, 0);
            m_bubbleText.text = MarkdownToTMP.Convert(text);
            m_bubbleText.maxVisibleCharacters = 99999;
        }
        else
        {
            m_bubbleAnimator.SetLayerWeight(0, 0f);
            m_bubbleAnimator.SetLayerWeight(1, 1f);
            m_bubbleLayoutGroup.padding = new RectOffset(0, 50, 0, 0);
            targetText = text;
            convertedText = MarkdownToTMP.Convert(targetText);
            visibleCount = 0;
            m_bubbleText.maxVisibleCharacters = 99999;
            m_bubbleText.text = "";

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
            m_bubbleText.text = new string('.', dotCount);

            if (parentChatbox != null)
            {
                parentChatbox.ScrollToBottom();
            }

            yield return new WaitForSeconds(m_loadingDotInterval);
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
            m_bubbleText.text = MarkdownToTMP.BuildVisiblePrefix(convertedText, visibleCount);

            if (parentChatbox != null)
            {
                parentChatbox.ScrollToBottom();
            }

            yield return new WaitForSeconds(m_typingInterval);
        }
        typingCoroutine = null;
    }
}
