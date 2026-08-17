using Titania.Interaction;
using UnityEngine;

[RequireComponent(typeof(VoxelInteractionToolInventoryView))]
public sealed class VoxelInteractionToolInventory : MonoBehaviour
{
    private static readonly string[] Labels =
    {
        "Break-Place",
        "Freeze-Move",
        "Spark",
        "Entity-Copy"
    };

    [SerializeField] private VoxelInteractionToolInventoryView view;
    [SerializeField] private TitaniaRayCast rayCaster;
    [SerializeField] private VoxelToolHud hud;
    [SerializeField] private VoxelInteractionTool initialTool = VoxelInteractionTool.BreakPlace;

    [Header("Selection Input")]
    [SerializeField] private KeyCode toggleKey = KeyCode.Tab;
    [SerializeField] private KeyCode breakPlaceKey = KeyCode.Alpha1;
    [SerializeField] private KeyCode freezeMoveKey = KeyCode.Alpha2;
    [SerializeField] private KeyCode sparkKey = KeyCode.Alpha3;
    [SerializeField] private KeyCode entityCopyKey = KeyCode.Alpha4;

    [Header("Entry Colors")]
    [SerializeField] private Color breakPlaceColor = new(0.25f, 0.72f, 0.82f, 1.0f);
    [SerializeField] private Color freezeMoveColor = new(0.55f, 0.45f, 0.85f, 1.0f);
    [SerializeField] private Color sparkColor = new(1.0f, 0.82f, 0.25f, 1.0f);
    [SerializeField] private Color entityCopyColor = new(0.35f, 0.85f, 0.60f, 1.0f);

    private int cursorPosition;
    private bool selectionInitialized;

    public VoxelInteractionTool SelectedTool => (VoxelInteractionTool)cursorPosition;

    private void Awake()
    {
        if (view == null)
        {
            view = GetComponent<VoxelInteractionToolInventoryView>();
        }

        if (rayCaster == null)
        {
            rayCaster = FindFirstObjectByType<TitaniaRayCast>();
        }

        if (hud == null)
        {
            hud = GetComponentInParent<VoxelToolHud>();
        }
    }

    private void Start()
    {
        view.Populate(Labels, new[] { breakPlaceColor, freezeMoveColor, sparkColor, entityCopyColor });
        ApplySelection(initialTool, false);
        selectionInitialized = true;
    }

    private void Update()
    {
        if (DevConsole.IsOpen)
        {
            return; // console is capturing keyboard input
        }

        if (toggleKey != KeyCode.None && Input.GetKeyDown(toggleKey))
        {
            Navigate(1);
        }

        if (breakPlaceKey != KeyCode.None && Input.GetKeyDown(breakPlaceKey))
        {
            Select(VoxelInteractionTool.BreakPlace);
        }

        if (freezeMoveKey != KeyCode.None && Input.GetKeyDown(freezeMoveKey))
        {
            Select(VoxelInteractionTool.FreezeMove);
        }

        if (sparkKey != KeyCode.None && Input.GetKeyDown(sparkKey))
        {
            Select(VoxelInteractionTool.Spark);
        }

        if (entityCopyKey != KeyCode.None && Input.GetKeyDown(entityCopyKey))
        {
            Select(VoxelInteractionTool.EntityCopy);
        }
    }

    public void Navigate(int offset)
    {
        int count = Labels.Length;
        int next = ((cursorPosition + offset) % count + count) % count;
        Select((VoxelInteractionTool)next);
    }

    public void SelectBreakPlace()
    {
        Select(VoxelInteractionTool.BreakPlace);
    }

    public void SelectFreezeMove()
    {
        Select(VoxelInteractionTool.FreezeMove);
    }

    public void SelectSpark()
    {
        Select(VoxelInteractionTool.Spark);
    }

    public void SelectEntityCopy()
    {
        Select(VoxelInteractionTool.EntityCopy);
    }

    public void Select(VoxelInteractionTool tool)
    {
        if (selectionInitialized && cursorPosition == (int)tool)
        {
            return;
        }

        ApplySelection(tool, selectionInitialized);
        selectionInitialized = true;
    }

    private void ApplySelection(VoxelInteractionTool tool, bool announce)
    {
        cursorPosition = (int)tool;
        view.MoveTo(cursorPosition);

        if (hud != null)
        {
            hud.SetTool(tool, announce);
        }

        if (rayCaster == null)
        {
            Debug.LogError("The voxel interaction tool inventory could not find a TitaniaRayCast.", this);
            return;
        }

        rayCaster.SelectInteractionTool(tool);
    }
}
