using Titania.Interaction;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

[DisallowMultipleComponent]
[RequireComponent(typeof(Canvas))]
public sealed class VoxelToolHud : MonoBehaviour
{
    [Header("UI References")]
    [SerializeField] private Image toolIcon;
    [SerializeField] private RectTransform messagePanel;
    [SerializeField] private TextMeshProUGUI messageText;
    [SerializeField] private CanvasGroup messageGroup;
    [SerializeField] private TextMeshProUGUI controlInputText;
    [SerializeField] private TextMeshProUGUI controlActionText;

    [Header("Timing")]
    [SerializeField, Min(0.0f)] private float messageHoldSeconds = 0.5f;
    [SerializeField, Min(0.01f)] private float messageFadeSeconds = 0.3f;

    [SerializeField] private TitaniaRayCast rayCaster;

    private float messageFadeStart = float.NegativeInfinity;
    private bool subscribed;
    private InteractionTool shownTool;

    private void Awake()
    {
        DisableFixedCrosshair();

        if (!HasRequiredUiReferences())
        {
            Debug.LogError(
                "VoxelToolHud is missing authored UI references. Check the Canvas-HUD prefab.",
                this);
            enabled = false;
            return;
        }

        messageGroup.alpha = 0.0f;
    }

    private bool HasRequiredUiReferences()
    {
        return toolIcon != null
            && messagePanel != null
            && messageText != null
            && messageGroup != null
            && controlInputText != null
            && controlActionText != null;
    }

    private void Start()
    {
        BindRayCaster();
        ShowTool(rayCaster != null ? rayCaster.SelectedTool : null, announce: false);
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

    /// <summary>Shows a tool's icon and its control hints. A null tool clears both.</summary>
    public void ShowTool(InteractionTool tool, bool announce)
    {
        if (toolIcon == null)
        {
            return;
        }

        toolIcon.sprite = tool != null ? tool.Icon : null;
        toolIcon.enabled = toolIcon.sprite != null;
        controlInputText.text = tool != null ? tool.InputHints : string.Empty;
        controlActionText.text = tool != null ? tool.ActionHints : string.Empty;

        if (announce && tool != null)
        {
            ShowMessage(tool.DisplayName);
        }

        shownTool = tool;
    }

    private void OnToolSelected(InteractionTool tool)
    {
        // The first selection happens while the scene starts up, whichever component's Start
        // triggers it. Only a change away from a tool already on screen is worth a message.
        ShowTool(tool, announce: shownTool != null && shownTool != tool);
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
            rayCaster.ToolSelected += OnToolSelected;
            subscribed = true;
        }
    }

    private void UnbindRayCaster()
    {
        if (subscribed && rayCaster != null)
        {
            rayCaster.OperationPerformed -= ShowMessage;
            rayCaster.ToolSelected -= OnToolSelected;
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

}
