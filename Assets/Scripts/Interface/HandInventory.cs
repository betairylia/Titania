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
        AddItem(new HandItem()
        {
            block = IDBlocks.STONE,
            label = "Stone"
        });
        
        AddItem(new HandItem()
        {
            block = IDBlocks.WATER,
            label = "Water"
        });
    }

    private void Update()
    {
        // Debug.Log(Input.mouseScrollDelta);
        Navigate(Mathf.FloorToInt(Input.mouseScrollDelta.y / 1.0f));
    }

    public void AddItem(HandItem data)
    {
        availableItems.Add(data);
        view.AddItem(data);
    }

    public void Navigate(int dx)
    {
        cursorPosition += dx;
        cursorPosition = ((cursorPosition % availableItems.Count) + availableItems.Count) % availableItems.Count;
        
        view.MoveTo(cursorPosition);
        rayCaster.handblock = availableItems[cursorPosition].block.data;
    }
}
