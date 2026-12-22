using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class ChatboxImage : MonoBehaviour
{
    [SerializeField] private Image m_image;
    [SerializeField] private TMP_Text m_label;
    [SerializeField] private Toggle m_deleteToggle;
    [SerializeField] private HorizontalLayoutGroup m_imageLayoutGroup;

    /// <summary>Raised when the image is pressed while removable.</summary>
    public event Action<ChatboxImage> Clicked;

    // Created here because Image needs a Sprite; destroyed when replaced or when this object is destroyed.
    private Sprite m_sprite;
    // Cropped copy of Texture used by the sprite. Owned by this component.
    private Texture2D m_croppedTexture;
    private Vector2 m_spriteRectSize;

    /// <summary>This component's own copy of the image. Released when the component is destroyed.</summary>
    public Texture2D Texture { get; private set; }
    public string Label { get; private set; }

    private void OnEnable()
    {
        if (m_deleteToggle != null)
        {
            m_deleteToggle.onValueChanged.AddListener(HandleToggleChanged);
        }
    }

    private void OnDisable()
    {
        if (m_deleteToggle != null)
        {
            m_deleteToggle.onValueChanged.RemoveListener(HandleToggleChanged);
        }
    }

    public void SetImage(Texture2D texture, string label = null)
    {
        ReleaseSprite();
        ReleaseTexture();
        Texture = texture != null ? Duplicate(texture) : null;
        Label = label;
        m_spriteRectSize = Vector2.zero;
        UpdateSprite();

        if (m_label != null)
        {
            m_label.text = label ?? string.Empty;
            m_label.gameObject.SetActive(!string.IsNullOrEmpty(label));
        }
    }

    /// <summary>
    /// Tray mode: the Toggle is interactable, so pressing raises Clicked and its Animator shows the remove icon.
    /// A non-interactable Toggle neither fires nor shows the icon.
    /// </summary>
    public void SetRemovable(bool removable)
    {
        if (m_deleteToggle != null)
        {
            m_deleteToggle.interactable = removable;
        }
    }

    /// <summary>
    /// History mode: the history layout stretches this object to the full row width, and the root
    /// HorizontalLayoutGroup keeps Content at its preferred size on the right (User) or left (AI),
    /// like ChatboxBubble does with its padding. Not removable.
    /// </summary>
    public void SetBubble(ChatboxBubble.BubbleType bubbleType)
    {
        SetRemovable(false);

        if (m_imageLayoutGroup == null)
        {
            Debug.LogWarning("[ChatboxImage] Layout Group is not assigned, cannot align the image in the history.");
            return;
        }

        m_imageLayoutGroup.childAlignment = bubbleType == ChatboxBubble.BubbleType.User
            ? TextAnchor.MiddleRight
            : TextAnchor.MiddleLeft;
    }

    private void HandleToggleChanged(bool isOn)
    {
        // UISet buttons are Toggles; reset so the next press fires again.
        m_deleteToggle.SetIsOnWithoutNotify(false);

        // A non-interactable Toggle doesn't fire, so this only runs in the tray
        Clicked?.Invoke(this);
    }

    private void LateUpdate()
    {
        // The rect may not have its final size right after Instantiate/Layout; once it does, re-crop.
        if (Texture != null && m_image != null && m_image.rectTransform.rect.size != m_spriteRectSize)
        {
            UpdateSprite();
        }
    }

    private void UpdateSprite()
    {
        if (m_image == null)
        {
            return;
        }

        if (Texture == null)
        {
            ReleaseSprite();
            m_image.enabled = false;
            return;
        }

        var target = m_image.rectTransform.rect;
        if (target.width <= 0f || target.height <= 0f)
        {
            return;
        }

        if (m_sprite != null && m_spriteRectSize == target.size)
        {
            return;
        }

        ReleaseSprite();

        // RoundedBoxUI computes the corners from the sprite UVs and expects them to span 0..1 over the rect.
        // A sprite made from a sub-rect of the texture breaks that, so copy the crop into its own texture
        // and build the sprite from the whole of it.
        var crop = GetCoverRect(Texture, target.width / target.height);
        m_croppedTexture = CopyRegion(Texture, crop);
        var full = new Rect(0f, 0f, m_croppedTexture.width, m_croppedTexture.height);
        m_sprite = Sprite.Create(m_croppedTexture, full, new Vector2(0.5f, 0.5f));
        m_image.sprite = m_sprite;
        m_image.preserveAspect = false;
        m_image.enabled = true;
        m_spriteRectSize = target.size;
    }

    private void OnDestroy()
    {
        ReleaseSprite();
        ReleaseTexture();
    }

    private void ReleaseTexture()
    {
        if (Texture != null)
        {
            Destroy(Texture);
            Texture = null;
        }
    }

    // Full copy of the source. Keeps the CPU data when the source is readable, so it can be encoded later.
    private static Texture2D Duplicate(Texture2D source)
    {
        var copy = new Texture2D(source.width, source.height, source.format, false)
        {
            name = $"{source.name}_Copy",
            wrapMode = TextureWrapMode.Clamp,
        };

        if (source.isReadable)
        {
            copy.LoadRawTextureData(source.GetRawTextureData<byte>());
            copy.Apply(false, false);
        }
        else
        {
            // GPU-only copy: displays fine, but has no CPU data
            Graphics.CopyTexture(source, 0, 0, copy, 0, 0);
        }

        return copy;
    }

    private void ReleaseSprite()
    {
        if (m_sprite != null)
        {
            if (m_image != null)
            {
                m_image.sprite = null;
            }
            Destroy(m_sprite);
            m_sprite = null;
        }

        // Only the cropped copy is ours; the source Texture belongs to the caller.
        if (m_croppedTexture != null)
        {
            Destroy(m_croppedTexture);
            m_croppedTexture = null;
        }
    }

    private static Texture2D CopyRegion(Texture2D source, Rect region)
    {
        var x = Mathf.Clamp(Mathf.RoundToInt(region.x), 0, source.width - 1);
        var y = Mathf.Clamp(Mathf.RoundToInt(region.y), 0, source.height - 1);
        var w = Mathf.Clamp(Mathf.RoundToInt(region.width), 1, source.width - x);
        var h = Mathf.Clamp(Mathf.RoundToInt(region.height), 1, source.height - y);

        var result = new Texture2D(w, h, source.format, false)
        {
            name = $"{source.name}_Cropped",
            wrapMode = TextureWrapMode.Clamp,
        };

        if (SystemInfo.copyTextureSupport != UnityEngine.Rendering.CopyTextureSupport.None)
        {
            // GPU-side copy; display only, so the CPU copy of the result is not needed.
            Graphics.CopyTexture(source, 0, 0, x, y, w, h, result, 0, 0, 0, 0);
        }
        else
        {
            // Fallback: the marker snapshot is readable, so copy on the CPU.
            result.SetPixels(source.GetPixels(x, y, w, h));
            result.Apply(false, false);
        }

        return result;
    }

    // Center-crop rect (in texture pixels) with the target aspect, so the sprite covers the target rect.
    private static Rect GetCoverRect(Texture2D texture, float targetAspect)
    {
        var width = (float)texture.width;
        var height = (float)texture.height;
        var textureAspect = width / height;

        if (textureAspect > targetAspect)
        {
            // Texture is wider: crop left and right
            var cropWidth = height * targetAspect;
            return new Rect((width - cropWidth) * 0.5f, 0f, cropWidth, height);
        }

        // Texture is taller: crop top and bottom
        var cropHeight = width / targetAspect;
        return new Rect(0f, (height - cropHeight) * 0.5f, width, cropHeight);
    }
}
