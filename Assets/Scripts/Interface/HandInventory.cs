using System;
using System.Collections.Generic;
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

    private void Update()
    {
        if (DevConsole.IsOpen)
        {
            return; // console is capturing input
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

        cursorPosition += dx;
        cursorPosition = ((cursorPosition % availableItems.Count) + availableItems.Count) % availableItems.Count;

        view.MoveTo(cursorPosition);
        rayCaster.handblock = availableItems[cursorPosition].block.data;
    }
}
