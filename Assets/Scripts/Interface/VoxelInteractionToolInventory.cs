using System.Collections.Generic;
using Titania.Interaction;
using UnityEngine;

/// <summary>
/// The tool-switch strip. It knows nothing about the individual tools: the labels and the colours
/// come from the tool assets on the raycaster, so adding a tool to that list adds a row here.
/// </summary>
[RequireComponent(typeof(VoxelInteractionToolInventoryView))]
public sealed class VoxelInteractionToolInventory : MonoBehaviour
{
    [SerializeField] private VoxelInteractionToolInventoryView view;
    [SerializeField] private TitaniaRayCast rayCaster;

    [Header("Selection Input")]
    [SerializeField] private KeyCode toggleKey = KeyCode.Tab;

    [Tooltip("Hotkey per tool slot, in the order of the raycaster's Tools list.")]
    [SerializeField] private KeyCode[] slotKeys =
    {
        KeyCode.Alpha1,
        KeyCode.Alpha2,
        KeyCode.Alpha3,
        KeyCode.Alpha4
    };

    /// <summary>Index of the selected tool in the raycaster's list, or -1 when there is none.</summary>
    public int SelectedIndex => rayCaster != null ? rayCaster.SelectedToolIndex : -1;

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
    }

    private void Start()
    {
        if (rayCaster == null)
        {
            Debug.LogError("The voxel interaction tool inventory could not find a TitaniaRayCast.", this);
            return;
        }

        IReadOnlyList<InteractionTool> tools = rayCaster.Tools;
        var labels = new List<string>(tools.Count);
        var colors = new List<Color>(tools.Count);

        foreach (InteractionTool tool in tools)
        {
            labels.Add(tool.InventoryLabel);
            colors.Add(tool.InventoryColor);
        }

        view.Populate(labels, colors);
        view.MoveTo(rayCaster.SelectedToolIndex);

        rayCaster.ToolSelected += OnToolSelected;
    }

    private void OnDestroy()
    {
        if (rayCaster != null)
        {
            rayCaster.ToolSelected -= OnToolSelected;
        }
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

        for (int i = 0; i < slotKeys.Length; i++)
        {
            if (slotKeys[i] != KeyCode.None && Input.GetKeyDown(slotKeys[i]))
            {
                Select(i);
            }
        }
    }

    /// <summary>Steps the selection through the tool list, wrapping at both ends.</summary>
    public void Navigate(int offset)
    {
        if (rayCaster == null)
        {
            return;
        }

        int count = rayCaster.Tools.Count;
        if (count == 0)
        {
            return;
        }

        int next = ((rayCaster.SelectedToolIndex + offset) % count + count) % count;
        Select(next);
    }

    /// <summary>Selects a tool slot. Out-of-range indices are ignored.</summary>
    public void Select(int index)
    {
        if (rayCaster != null)
        {
            rayCaster.SelectTool(index);
        }
    }

    private void OnToolSelected(InteractionTool tool)
    {
        view.MoveTo(rayCaster.SelectedToolIndex);
    }
}
