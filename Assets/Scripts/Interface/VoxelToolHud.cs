using DefaultNamespace;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

[DisallowMultipleComponent]
[RequireComponent(typeof(Canvas))]
public sealed class VoxelToolHud : MonoBehaviour
{
    [Header("Assets")]
    [SerializeField] private TMP_FontAsset font;
    [SerializeField] private Material invertIconMaterial;
    [SerializeField] private Sprite breakPlaceIcon;
    [SerializeField] private Sprite freezeMoveIcon;
    [SerializeField] private Sprite sparkIcon;

    [Header("Timing")]
    [SerializeField, Min(0.0f)] private float messageHoldSeconds = 0.5f;
    [SerializeField, Min(0.01f)] private float messageFadeSeconds = 0.3f;

    [SerializeField] private TitaniaRayCast rayCaster;

    private Image toolIcon;
    private RectTransform messagePanel;
    private TextMeshProUGUI messageText;
    private CanvasGroup messageGroup;
    private TextMeshProUGUI controlInputText;
    private TextMeshProUGUI controlActionText;
    private CanvasGroup controlsGroup;
    private float messageFadeStart = float.NegativeInfinity;
    private bool subscribed;

    private void Awake()
    {
        DisableFixedCrosshair();
        BuildUi();
    }

    private void Start()
    {
        BindRayCaster();
        VoxelInteractionTool tool = rayCaster != null
            ? rayCaster.InteractionTool
            : VoxelInteractionTool.BreakPlace;
        SetTool(tool, false);
    }

    private void OnEnable()
    {
        if (messageText != null)
        {
            BindRayCaster();
        }
    }

    private void OnDisable()
    {
        UnbindRayCaster();
    }

    private void Update()
    {
        float now = Time.unscaledTime;
        messageGroup.alpha = FadeAlpha(now, messageFadeStart, messageFadeSeconds);
    }

    public void SetTool(VoxelInteractionTool tool, bool announce)
    {
        if (toolIcon == null)
        {
            return;
        }

        toolIcon.sprite = IconFor(tool);
        toolIcon.enabled = toolIcon.sprite != null;
        SetControlHints(tool);

        if (announce)
        {
            ShowMessage(DisplayName(tool));
        }
    }

    private void BindRayCaster()
    {
        if (subscribed)
        {
            return;
        }

        if (rayCaster == null)
        {
            rayCaster = FindFirstObjectByType<TitaniaRayCast>();
        }

        if (rayCaster != null)
        {
            rayCaster.OperationPerformed += ShowMessage;
            subscribed = true;
        }
    }

    private void UnbindRayCaster()
    {
        if (subscribed && rayCaster != null)
        {
            rayCaster.OperationPerformed -= ShowMessage;
        }

        subscribed = false;
    }

    private void ShowMessage(string message)
    {
        if (messageText == null)
        {
            return;
        }

        messageText.text = message;
        float preferredWidth = messageText.GetPreferredValues(message).x + 24.0f;
        messagePanel.SetSizeWithCurrentAnchors(
            RectTransform.Axis.Horizontal,
            Mathf.Clamp(preferredWidth, 96.0f, 360.0f));
        messageGroup.alpha = 1.0f;
        messageFadeStart = Time.unscaledTime + messageHoldSeconds;
    }

    private static float FadeAlpha(float now, float fadeStart, float duration)
    {
        if (now <= fadeStart)
        {
            return 1.0f;
        }

        return 1.0f - Mathf.Clamp01((now - fadeStart) / duration);
    }

    private void DisableFixedCrosshair()
    {
        Transform fixedCrosshair = transform.Find("Cross");
        if (fixedCrosshair != null)
        {
            fixedCrosshair.gameObject.SetActive(false);
        }
    }

    private void BuildUi()
    {
        var iconObject = new GameObject("Active Tool Icon", typeof(RectTransform), typeof(Image));
        iconObject.transform.SetParent(transform, false);
        RectTransform iconRect = (RectTransform)iconObject.transform;
        SetAnchoredRect(iconRect, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(30.0f, 30.0f));
        toolIcon = iconObject.GetComponent<Image>();
        toolIcon.material = invertIconMaterial;
        toolIcon.preserveAspect = true;
        toolIcon.raycastTarget = false;

        var messageObject = new GameObject("Tool Message", typeof(RectTransform), typeof(CanvasGroup));
        messageObject.transform.SetParent(transform, false);
        messagePanel = (RectTransform)messageObject.transform;
        SetAnchoredRect(messagePanel, new Vector2(0.5f, 0.5f), new Vector2(0.0f, -43.0f), new Vector2(96.0f, 30.0f));
        messageGroup = messageObject.GetComponent<CanvasGroup>();
        messageGroup.alpha = 0.0f;
        messageGroup.interactable = false;
        messageGroup.blocksRaycasts = false;

        Image messageBackground = messageObject.AddComponent<Image>();
        messageBackground.color = new Color(0.0f, 0.0f, 0.0f, 0.70f);
        messageBackground.raycastTarget = false;

        messageText = CreateText("Text", messagePanel, TextAlignmentOptions.Center, 16.0f);
        Stretch(messageText.rectTransform, new Vector2(8.0f, 2.0f), new Vector2(-8.0f, -2.0f));

        var controlsObject = new GameObject("Tool Controls", typeof(RectTransform), typeof(CanvasGroup), typeof(Image));
        controlsObject.transform.SetParent(transform, false);
        RectTransform controlsRect = (RectTransform)controlsObject.transform;
        controlsRect.sizeDelta = new Vector2(340.0f, 142.0f);
        controlsRect.anchorMin = Vector2.right;
        controlsRect.anchorMax = Vector2.right;
        controlsRect.pivot = Vector2.right;
        controlsRect.anchoredPosition = new Vector2(-18.0f, 18.0f);

        controlsGroup = controlsObject.GetComponent<CanvasGroup>();
        controlsGroup.interactable = false;
        controlsGroup.blocksRaycasts = false;
        Image controlsBackground = controlsObject.GetComponent<Image>();
        controlsBackground.color = new Color(0.0f, 0.0f, 0.0f, 0.32f);
        controlsBackground.raycastTarget = false;

        controlInputText = CreateText("Inputs", controlsRect, TextAlignmentOptions.TopRight, 14.0f);
        RectTransform inputRect = controlInputText.rectTransform;
        inputRect.anchorMin = new Vector2(0.0f, 0.0f);
        inputRect.anchorMax = new Vector2(0.38f, 1.0f);
        inputRect.offsetMin = new Vector2(10.0f, 8.0f);
        inputRect.offsetMax = new Vector2(-8.0f, -8.0f);

        controlActionText = CreateText("Actions", controlsRect, TextAlignmentOptions.TopLeft, 14.0f);
        RectTransform actionRect = controlActionText.rectTransform;
        actionRect.anchorMin = new Vector2(0.38f, 0.0f);
        actionRect.anchorMax = Vector2.one;
        actionRect.offsetMin = new Vector2(8.0f, 8.0f);
        actionRect.offsetMax = new Vector2(-10.0f, -8.0f);
    }

    private TextMeshProUGUI CreateText(
        string objectName,
        RectTransform parent,
        TextAlignmentOptions alignment,
        float fontSize)
    {
        var textObject = new GameObject(objectName, typeof(RectTransform), typeof(TextMeshProUGUI));
        textObject.transform.SetParent(parent, false);
        var text = textObject.GetComponent<TextMeshProUGUI>();
        text.font = font;
        text.fontSize = fontSize;
        text.alignment = alignment;
        text.color = Color.white;
        text.raycastTarget = false;
        text.enableWordWrapping = false;
        text.overflowMode = TextOverflowModes.Overflow;
        text.lineSpacing = 7.0f;
        text.outlineColor = new Color32(0, 0, 0, 220);
        text.outlineWidth = 0.18f;
        return text;
    }

    private void SetControlHints(VoxelInteractionTool tool)
    {
        switch (tool)
        {
            case VoxelInteractionTool.FreezeMove:
                controlInputText.text = "TAB\nLMB\nRMB (HOLD)\nMMB";
                controlActionText.text = "NEXT TOOL\nFREEZE / UNFREEZE\nMOVE\nPICK";
                break;
            case VoxelInteractionTool.Spark:
                controlInputText.text = "TAB\nLMB\nRMB\nMMB";
                controlActionText.text = "NEXT TOOL\nSPARK\nSPARK\nPICK";
                break;
            default:
                controlInputText.text = "TAB\nLMB\nRMB\nSHIFT + RMB\nMMB";
                controlActionText.text = "NEXT TOOL\nBREAK\nPLACE\nPLACE (DETACHED)\nPICK";
                break;
        }
    }

    private Sprite IconFor(VoxelInteractionTool tool)
    {
        return tool switch
        {
            VoxelInteractionTool.FreezeMove => freezeMoveIcon,
            VoxelInteractionTool.Spark => sparkIcon,
            _ => breakPlaceIcon,
        };
    }

    private static string DisplayName(VoxelInteractionTool tool)
    {
        return tool switch
        {
            VoxelInteractionTool.FreezeMove => "Freeze / Move",
            VoxelInteractionTool.Spark => "Spark",
            _ => "Break / Place",
        };
    }

    private static void SetAnchoredRect(
        RectTransform rect,
        Vector2 anchor,
        Vector2 position,
        Vector2 size)
    {
        rect.anchorMin = anchor;
        rect.anchorMax = anchor;
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
    }

    private static void Stretch(RectTransform rect, Vector2 offsetMin, Vector2 offsetMax)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = offsetMin;
        rect.offsetMax = offsetMax;
    }
}
