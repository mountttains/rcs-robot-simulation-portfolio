using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace RobotSim.Core.Map;

/// <summary>生成与障碍插入顺序无关的稳定地图指纹。</summary>
public static class GridMapFingerprint
{
    public const string Algorithm = "SHA-256";

    public static string Compute(GridMap map)
    {
        ArgumentNullException.ThrowIfNull(map);

        var canonical = new StringBuilder();
        canonical.Append(map.Rows)
            .Append('|')
            .Append(map.Columns)
            .Append('|')
            .Append(map.CellSizeMeters.ToString(
                "R",
                CultureInfo.InvariantCulture))
            .Append('|');
        foreach (GridPosition obstacle in map.Obstacles
                     .OrderBy(cell => cell.Row)
                     .ThenBy(cell => cell.Column))
        {
            canonical.Append(obstacle.Row)
                .Append(',')
                .Append(obstacle.Column)
                .Append(';');
        }

        byte[] hash = SHA256.HashData(
            Encoding.UTF8.GetBytes(canonical.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
