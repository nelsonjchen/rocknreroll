using System.Collections.Generic;

namespace KatamariReroll.Host;

internal static class ResultRanking
{
    public static List<KeyValuePair<int, int>> CollectedCategories(Dictionary<int, int> counts)
    {
        var categories = new List<KeyValuePair<int, int>>(counts);
        Sort(categories);
        categories.RemoveAll(category => category.Value == 0);
        return categories;
    }

    /// Largest count first, equal counts in the order REROLL shows them. The
    /// result, the pause menu and the Eternal star all rank the same way.
    public static void Sort(List<KeyValuePair<int, int>> categories) => SortByRetailOrder(categories, 0, categories.Count - 1);

    // REROLL's Mono List.Sort swaps equal counts during quicksort. The
    // ordering selects the star's name and is stored in its comparison card.
    static void SortByRetailOrder(List<KeyValuePair<int, int>> categories, int first, int last)
    {
        if (first >= last) return;
        int left = first;
        int right = last;
        int pivot = categories[first + (last - first) / 2].Value;
        while (true)
        {
            while (left < last && categories[left].Value > pivot) left++;
            while (right > first && categories[right].Value < pivot) right--;
            if (left > right) break;
            (categories[left], categories[right]) = (categories[right], categories[left]);
            left++;
            right--;
        }
        SortByRetailOrder(categories, first, right);
        SortByRetailOrder(categories, left, last);
    }
}
