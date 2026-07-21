using System.Collections.Generic;
using UnityEngine;

public sealed class VoxelInteractionToolInventoryView : MonoBehaviour
{
    [SerializeField] private GameObject inventoryEntryPrefab;
    [SerializeField] private RectTransform container;
    [SerializeField] private RectTransform cursor;

    [SerializeField, Min(1)] private int rowPx = 50;
    [SerializeField, Min(1)] private int viewportSizePx = 450;

    private readonly List<GameObject> entries = new();

    public void Populate(IReadOnlyList<string> labels, IReadOnlyList<Color> colors)
    {
        ClearEntries();

        if (inventoryEntryPrefab == null || container == null)
        {
            Debug.LogError("The voxel interaction tool view is missing its entry prefab or container.", this);
            return;
        }

        for (int i = 0; i < labels.Count; i++)
        {
            GameObject entryObject = Instantiate(inventoryEntryPrefab, container);
            if (!entryObject.TryGetComponent(out HandBlockInventoryEntryView entryView))
            {
                Debug.LogError(
                    "The interaction tool entry prefab needs a HandBlockInventoryEntryView component.",
                    entryObject);
                Destroy(entryObject);
                continue;
            }

            Color color = i < colors.Count ? colors[i] : Color.white;
            entryView.Set(labels[i], color);
            entries.Add(entryObject);
        }
    }

    public void MoveTo(int location)
    {
        if (cursor == null || entries.Count == 0)
        {
            return;
        }

        location = Mathf.Clamp(location, 0, entries.Count - 1);
        int capacity = Mathf.Max(1, viewportSizePx / rowPx);

        if (entries.Count <= capacity)
        {
            int margin = (viewportSizePx - entries.Count * rowPx) / 2;
            container.anchoredPosition = Vector2.zero;
            cursor.anchoredPosition = new Vector2(
                cursor.anchoredPosition.x,
                -margin - location * rowPx);
            return;
        }

        int centeredRow = capacity / 2;
        int centeredMargin = (viewportSizePx - rowPx) / 2;
        container.anchoredPosition = new Vector2(
            container.anchoredPosition.x,
            (location - centeredRow) * rowPx);
        cursor.anchoredPosition = new Vector2(
            cursor.anchoredPosition.x,
            -centeredMargin);
    }

    private void ClearEntries()
    {
        foreach (GameObject entry in entries)
        {
            if (entry != null)
            {
                Destroy(entry);
            }
        }

        entries.Clear();
    }
}
