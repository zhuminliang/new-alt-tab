using System;
using System.Collections.Generic;

namespace NewAltTab.Switching;

internal static class PreviewNavigation
{
    internal static int? Find(IReadOnlyList<(int Row, double Center)> positions, int index, bool up)
    {
        var (row, center) = positions[index];
        var targetRow = row + (up ? -1 : 1);
        var nearestDistance = double.PositiveInfinity;
        int? nearest = null;
        for (var i = 0; i < positions.Count; i++)
        {
            var (candidateRow, candidateCenter) = positions[i];
            var distance = Math.Abs(candidateCenter - center);
            if (candidateRow != targetRow || distance >= nearestDistance)
                continue;

            nearest = i;
            nearestDistance = distance;
        }
        return nearest;
    }
}
