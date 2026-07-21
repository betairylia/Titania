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
        Color color = Color.magenta;
        if (BlockDefinitions.TryGet(itemData.block, out var def))
        {
            color = def.Appearance.Albedo;
        }

        Set(itemData.label, color);
    }

    public void Set(string itemLabel, Color itemColor)
    {
        label.text = itemLabel;
        icon.color = itemColor;
    }
}
