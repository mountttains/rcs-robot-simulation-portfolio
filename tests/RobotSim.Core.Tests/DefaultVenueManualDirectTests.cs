using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public class DefaultVenueManualDirectTests
{
    [Fact]
    public void DefaultDemoStart_HasReachableStraightManualTarget()
    {
        ShowcaseVenue venue = ShowcaseVenue.All[0];
        var fleet = new FleetSimulation(
            venue.Map,
            new IntersectionMap(venue.Map),
            RobotDefaults.SimulationStepSeconds);
        for (int i = 0; i < Math.Min(4, venue.StandbyCells.Count); i++)
        {
            WorldPosition center = venue.Map.GetCellCenter(venue.StandbyCells[i]);
            fleet.AddRobot(new AgvRobot(
                $"R{i + 1:00}",
                new Pose2D(center.XMeters, center.YMeters, 0.0),
                RobotDefaults.MaxSpeedMps,
                2.0,
                90.0));
        }

        string? selected = null;
        string? selectedReason = null;
        for (int row = 0; row < venue.Map.Rows; row++)
        {
            for (int column = 0; column < venue.Map.Columns; column++)
            {
                var cell = new GridPosition(row, column);
                if (!venue.Map.IsWalkable(cell) || fleet.IsCellOccupied(cell))
                {
                    continue;
                }

                if (fleet.StartManualDirectMove("R01", cell, out string? reason))
                {
                    selected = $"{cell.Row},{cell.Column}";
                    break;
                }

                selectedReason ??= reason;
            }

            if (selected is not null)
            {
                break;
            }
        }

        Assert.NotNull(selected);
        Console.WriteLine($"[MANUAL-DIRECT] target={selected}");
        _ = selectedReason;
    }
}
