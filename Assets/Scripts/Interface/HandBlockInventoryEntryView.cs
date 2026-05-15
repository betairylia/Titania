using Titania;
using UnityEngine;
using UnityEngine.UI;
using Voxelis;

public class HandBlockInventoryEntryView : MonoBehaviour
{
    [SerializeField] private TMPro.TextMeshProUGUI label;
    [SerializeField] private Image icon;
    
    public void Set(HandInventory.HandItem itemData)
    {
        label.text = itemData.label;
        icon.color = Color.magenta;
        if (BlockDefinitions.TryGet(itemData.block, out var def))
        {
            icon.color = def.Appearance.Albedo;
        }
    }
}
