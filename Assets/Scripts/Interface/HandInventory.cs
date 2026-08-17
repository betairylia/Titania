using System;
using System.Collections.Generic;
using Titania.Interaction;
using Titania;
using UnityEngine;
using Voxelis;

public class HandInventory : MonoBehaviour
{
    [Serializable]
    public struct HandItem
    {
        public Block block;
        public string label;
    }

    [SerializeField] private List<HandItem> availableItems = new();
    [SerializeField] private HandBlockInventoryView view;
    [SerializeField] private VoxelRayCast rayCaster;
    private int cursorPosition;

    // The interaction tool that raises BlockPicked (MMB pick). Resolved from rayCaster, which the
    // scene wires to the TitaniaRayCast component that owns handblock. Kept only to unsubscribe.
    private TitaniaRayCast pickSource;

    private void OnEnable()
    {
        // Let the middle-click pick tool drive the cursor: picking a block that exists in the
        // palette selects it here (which is what actually sets handblock — Navigate re-asserts it
        // every frame, so the tool writing handblock directly would be clobbered). No match = ignore.
        pickSource = rayCaster as TitaniaRayCast;
        if (pickSource != null)
        {
            pickSource.BlockPicked += OnBlockPicked;
        }
    }

    private void OnDisable()
    {
        if (pickSource != null)
        {
            pickSource.BlockPicked -= OnBlockPicked;
            pickSource = null;
        }
    }

    private void Start()
    {
        availableItems.Clear();

        foreach (BlockDefinition definition in BlockDefinitions.All)
        {
            AddItem(new HandItem
            {
                block = definition.Block,
                label = definition.DisplayName
            });
        }

        if (availableItems.Count > 0)
        {
            Navigate(0);
        }
    }

    private void OnBlockPicked(Block block)
    {
        TrySelectBlock(block.data);
    }

    private void Update()
    {
        if (DevConsole.IsOpen)
        {
            return; // console is capturing input
        }

        // Alt + wheel and Ctrl + wheel belong to the cursor shape (see CursorShape); one notch must
        // never both resize the stamp and change the held block.
        if (Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt) ||
            Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))
        {
            return;
        }

        // Debug.Log(Input.mouseScrollDelta);
        Navigate(Mathf.FloorToInt(-Input.mouseScrollDelta.y / 1.0f));
    }

    public void AddItem(HandItem data)
    {
        availableItems.Add(data);
        view.AddItem(data);
    }

    public void Navigate(int dx)
    {
        if (availableItems.Count == 0)
        {
            return;
        }

        SetCursor(cursorPosition + dx);
    }

    // Selects the first palette entry whose block id matches (id only — meta is irrelevant, GetBlock
    // returns just the block value). Returns false and changes nothing when the block isn't stocked.
    public bool TrySelectBlock(ushort blockId)
    {
        for (int i = 0; i < availableItems.Count; i++)
        {
            if (availableItems[i].block.data == blockId)
            {
                SetCursor(i);
                return true;
            }
        }

        return false;
    }

    // Single owner of the cursor + handblock: wraps the index, scrolls the view, and pushes the
    // selected block to the ray caster. Everything that changes the selection routes through here.
    private void SetCursor(int index)
    {
        if (availableItems.Count == 0)
        {
            return;
        }

        cursorPosition = ((index % availableItems.Count) + availableItems.Count) % availableItems.Count;

        view.MoveTo(cursorPosition);
        rayCaster.handblock = availableItems[cursorPosition].block.data;
    }
}
