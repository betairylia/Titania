using System.Collections.Generic;
using UnityEngine;
using Voxelis;

public class HandBlockInventoryView : MonoBehaviour
{
    [SerializeField] private GameObject inventoryEntryPrefab;
    [SerializeField] private Transform container;
    [SerializeField] private Transform cursor;

    [SerializeField] private int rowPx = 50;
    [SerializeField] private int viewportSizePx = 450;

    [SerializeField] private List<HandBlockInventoryEntryView> availableItems = new();

    public int Size => availableItems.Count;
    public int Capacity => viewportSizePx / rowPx;
    
    // Start is called once before the first execution of Update after the MonoBehaviour is created
    void Start()
    {
        
    }

    // Update is called once per frame
    void Update()
    {
        
    }

    public void AddItem(HandInventory.HandItem data)
    {
        GameObject obj = Instantiate(inventoryEntryPrefab, container);
        var comp = obj.GetComponent<HandBlockInventoryEntryView>();
        comp.Set(data);
        
        availableItems.Add(comp);
    }
    
    public void MoveTo(int location)
    {
        int all = rowPx * Size;
        if (Size <= Capacity)
        {
            int margin = (viewportSizePx - Size * rowPx) / 2;
            cursor.GetComponent<RectTransform>().anchoredPosition = new Vector2(
                0, - margin - location * rowPx);
        }
        else
        {
            int margin = (viewportSizePx - rowPx) / 2;
            int middleId = (viewportSizePx / rowPx) / 2;
            container.GetComponent<RectTransform>().anchoredPosition = new Vector2(0, (location - (middleId)) * rowPx);
            cursor.GetComponent<RectTransform>().anchoredPosition = new Vector2(0, -margin);
        }
    }
}
