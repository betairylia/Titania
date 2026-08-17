using Titania.Interaction;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

[DisallowMultipleComponent]
[RequireComponent(typeof(Canvas))]
public sealed class VoxelToolHud : MonoBehaviour
{
    [Header("Tool Icons")]
    [SerializeField] private Sprite breakPlaceIcon;
    [SerializeField] private Sprite freezeMoveIcon;
    [SerializeField] private Sprite sparkIcon;
    [SerializeField] private Sprite entityCopyIcon;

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
            case VoxelInteractionTool.EntityCopy:
                controlInputText.text = "TAB\nMMB\nRMB\nSHIFT + RMB\nU / I";
                controlActionText.text = "NEXT TOOL\nCOPY ENTITY\nPASTE\nPASTE (DETACHED)\nDROP / SHOOT";
                break;
            default:
                controlInputText.text = "TAB\nLMB\nRMB\nSHIFT + RMB\nMMB\nALT / CTRL + WHEEL";
                controlActionText.text = "NEXT TOOL\nBREAK\nPLACE\nPLACE (DETACHED)\nPICK\nSIZE / SHAPE";
                break;
        }
    }

    private Sprite IconFor(VoxelInteractionTool tool)
    {
        return tool switch
        {
            VoxelInteractionTool.FreezeMove => freezeMoveIcon,
            VoxelInteractionTool.Spark => sparkIcon,
            VoxelInteractionTool.EntityCopy => entityCopyIcon,
            _ => breakPlaceIcon,
        };
    }

    private static string DisplayName(VoxelInteractionTool tool)
    {
        return tool switch
        {
            VoxelInteractionTool.FreezeMove => "Freeze / Move",
            VoxelInteractionTool.Spark => "Spark",
            VoxelInteractionTool.EntityCopy => "Entity Copy",
            _ => "Break / Place",
        };
    }

}
