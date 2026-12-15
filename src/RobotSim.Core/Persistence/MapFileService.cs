using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using RobotSim.Core.Map;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Persistence;

/// <summary>
/// 地图文件的 DTO 形态。与运行期类型分开定义。
/// </summary>
/// <remarks>
/// <para>
/// 不直接序列化 <see cref="GridMap"/> / <see cref="StationMap"/> 的理由：
/// 运行期类型有私有字段、HashSet 与校验逻辑，序列化会连带把实现细节焊进文件格式；
/// 一旦内部结构变化，旧文件立刻读不了。DTO 是**契约**，可以长期稳定。
/// </para>
/// <para>
/// 字段用可空类型：这样才能区分「字段缺失」与「字段为零」，
/// 前者应当报格式错误，后者是合法数据。
/// </para>
/// </remarks>
public sealed class MapFileDto
{
    /// <summary>文件格式版本。加载时必检，不匹配直接拒绝。</summary>
    [JsonPropertyName("schemaVersion")]
    public int? SchemaVersion { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("rows")]
    public int? Rows { get; set; }

    [JsonPropertyName("columns")]
    public int? Columns { get; set; }

    [JsonPropertyName("cellSizeMeters")]
    public double? CellSizeMeters { get; set; }

    [JsonPropertyName("obstacles")]
    public List<CellDto>? Obstacles { get; set; }

    [JsonPropertyName("stations")]
    public List<StationDto>? Stations { get; set; }

    /// <summary>区域列表。仅 schemaVersion ≥ 2 有效。</summary>
    [JsonPropertyName("zones")]
    public List<ZoneDto>? Zones { get; set; }

    /// <summary>固定车道与交叉资源。仅 schemaVersion ≥ 2 有效。</summary>
    [JsonPropertyName("trafficLayout")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TrafficLayoutDto? TrafficLayout { get; set; }
}

/// <summary>
/// 区域的 DTO。
/// </summary>
/// <remarks>
/// <para>
/// 区域语义尚未定义，因此这里只保留**几何形状**与**类型标签**两项，不含任何规则字段。
/// 将来若确认语义（限速、禁入等），应新增**可选**字段并继续向后兼容，
/// 而不是改动已有字段的含义。
/// </para>
/// <para>
/// 形状支持两种写法，二选一：<see cref="Cells"/> 显式枚举格子（适合不规则区域），
/// 或 <see cref="Range"/> 矩形范围（适合手写大地图）。两者都给会造成「以哪个为准」的歧义，
/// 因此视为格式错误而不是择一优先。
/// </para>
/// </remarks>
public sealed class ZoneDto
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>预留类型标签。加载器不解释取值，只原样保存。</summary>
    [JsonPropertyName("kind")]
    public string? Kind { get; set; }

    /// <summary>显式格子列表。</summary>
    [JsonPropertyName("cells")]
    public List<CellDto>? Cells { get; set; }

    /// <summary>矩形范围。</summary>
    [JsonPropertyName("range")]
    public ZoneRangeDto? Range { get; set; }
}

/// <summary>区域矩形的 DTO。以左上角格加行列跨度为定义，两端均含。</summary>
public sealed class ZoneRangeDto
{
    [JsonPropertyName("row")]
    public int? Row { get; set; }

    [JsonPropertyName("column")]
    public int? Column { get; set; }

    [JsonPropertyName("rowCount")]
    public int? RowCount { get; set; }

    [JsonPropertyName("columnCount")]
    public int? ColumnCount { get; set; }
}

/// <summary>网格坐标的 DTO。</summary>
public sealed class CellDto
{
    [JsonPropertyName("row")]
    public int Row { get; set; }

    [JsonPropertyName("column")]
    public int Column { get; set; }

    public GridPosition ToGridPosition() => new(Row, Column);

    public static CellDto From(GridPosition cell) => new() { Row = cell.Row, Column = cell.Column };
}

/// <summary>站点的 DTO。</summary>
public sealed class StationDto
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    /// <summary>类型名，取值见 <see cref="StationKind"/>。</summary>
    [JsonPropertyName("kind")]
    public string? Kind { get; set; }

    [JsonPropertyName("row")]
    public int? Row { get; set; }

    [JsonPropertyName("column")]
    public int? Column { get; set; }

    [JsonPropertyName("dwellSeconds")]
    public double? DwellSeconds { get; set; }

    /// <summary>同时在站服务或前往该站的机器人上限；缺省为 1。</summary>
    [JsonPropertyName("serviceCapacity")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ServiceCapacity { get; set; }

    /// <summary>站外排队格，顺序为从服务格近端到远端。</summary>
    [JsonPropertyName("queueCells")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<StationQueueCellDto>? QueueCells { get; set; }
}

/// <summary>站外队列格 DTO；可空字段用于区分缺失与合法零格。</summary>
public sealed class StationQueueCellDto
{
    [JsonPropertyName("row")]
    public int? Row { get; set; }

    [JsonPropertyName("column")]
    public int? Column { get; set; }

    public static StationQueueCellDto From(GridPosition cell) =>
        new() { Row = cell.Row, Column = cell.Column };
}

/// <summary>地图文件中的固定交通布局。</summary>
public sealed class TrafficLayoutDto
{
    [JsonPropertyName("lanes")]
    public List<TrafficLaneDto>? Lanes { get; set; }

    [JsonPropertyName("crossings")]
    public List<TrafficCrossingResourceDto>? Crossings { get; set; }
}

public sealed class TrafficLaneDto
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("axis")]
    public string? Axis { get; set; }

    [JsonPropertyName("coordinate")]
    public int? Coordinate { get; set; }

    [JsonPropertyName("minimum")]
    public int? Minimum { get; set; }

    [JsonPropertyName("maximum")]
    public int? Maximum { get; set; }

    [JsonPropertyName("direction")]
    public int? Direction { get; set; }

    [JsonPropertyName("maxVehicles")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxVehicles { get; set; }

    [JsonPropertyName("clearAheadCells")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ClearAheadCells { get; set; }
}

public sealed class TrafficCrossingResourceDto
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("capacity")]
    public int? Capacity { get; set; }

    [JsonPropertyName("cells")]
    public List<TrafficLayoutCellDto>? Cells { get; set; }
}

public sealed class TrafficLayoutCellDto
{
    [JsonPropertyName("row")]
    public int? Row { get; set; }

    [JsonPropertyName("column")]
    public int? Column { get; set; }
}

/// <summary>
/// 地图加载结果。失败时携带全部问题描述，成功时携带可用的地图、站点与区域。
/// </summary>
/// <remarks>
/// <para>
/// 用结果对象而不是抛异常表达业务失败：加载坏文件是**预期内的输入**，
/// 上层需要给它一个提示文案，而不是让异常穿透到 UI 线程。
/// 真正的编程错误（null 参数等）仍然抛异常。
/// </para>
/// <para>
/// <see cref="SchemaVersion"/> 记录**文件里写的**版本，而不是当前支持的最大版本。
/// 这样调用方不必自己解析 JSON 就能判断「这次加载的是旧格式文件」，
/// 进而在界面上提示「该文件为 v1 格式，保存后将升级为 v2」。
/// </para>
/// </remarks>
public sealed record MapLoadResult(
    bool Success,
    GridMap? Map,
    StationMap? Stations,
    ZoneMap? Zones,
    string? Name,
    int SchemaVersion,
    IReadOnlyList<string> Problems,
    MapTrafficLayout? TrafficLayout = null)
{
    /// <summary>
    /// 是否为旧版本文件（低于 <see cref="MapFileService.CurrentSchemaVersion"/> 且已成功加载）。
    /// </summary>
    /// <remarks>
    /// 旧版本能读但**不代表功能等价**：v1 文件没有区域字段，加载后
    /// <see cref="Zones"/> 必为空表。调用方若需要区分「文件里确实没有区域」
    /// 与「文件太旧根本没这个概念」，看这个属性。
    /// </remarks>
    public bool IsLegacyVersion => Success && SchemaVersion < MapFileService.CurrentSchemaVersion;

    public static MapLoadResult Ok(
        GridMap map,
        StationMap stations,
        ZoneMap zones,
        string? name,
        int schemaVersion,
        MapTrafficLayout? trafficLayout = null) =>
        new(
            true,
            map,
            stations,
            zones,
            name,
            schemaVersion,
            Array.Empty<string>(),
            trafficLayout);

    public static MapLoadResult Fail(IReadOnlyList<string> problems)
    {
        ArgumentNullException.ThrowIfNull(problems);
        if (problems.Count == 0)
        {
            return new MapLoadResult(
                false,
                null,
                null,
                null,
                null,
                0,
                Array.AsReadOnly(new[] { "地图加载失败。" }));
        }

        var normalized = new string[problems.Count];
        for (int index = 0; index < problems.Count; index++)
        {
            string source = string.IsNullOrWhiteSpace(problems[index])
                ? "地图加载失败。"
                : problems[index];
            const int maxLength = 512;
            var builder = new StringBuilder(
                Math.Min(source.Length, maxLength));
            foreach (char character in source)
            {
                if (builder.Length == maxLength - 1)
                {
                    builder.Append('…');
                    break;
                }

                builder.Append(char.IsControl(character) ? ' ' : character);
            }

            string message = builder.ToString().Trim();
            normalized[index] = message.Length == 0
                ? "地图加载失败。"
                : message;
        }

        return new MapLoadResult(
            false,
            null,
            null,
            null,
            null,
            0,
            Array.AsReadOnly(normalized));
    }
}

/// <summary>
/// 地图文件的读写与校验。
/// </summary>
/// <remarks>
/// <para>
/// **核心约束：坏文件不得破坏当前地图。** 因此加载流程是先完整解析并校验，
/// 全部通过才返回新地图；任何一步失败都返回 <see cref="MapLoadResult.Fail"/>，
/// 调用方保持原地图不变。绝不允许「边读边替换」——半加载的地图比读失败更难排查。
/// </para>
/// <para>
/// 保存走「写临时文件 → 原子替换」，避免写到一半崩溃留下截断的文件。
/// </para>
/// </remarks>
public static class MapFileService
{
    /// <summary>保存时写出、以及能解析的最高文件格式版本。</summary>
    public const int CurrentSchemaVersion = 2;

    /// <summary>仍可加载的最低版本。低于此版本的格式视为不可解析。</summary>
    public const int MinSupportedSchemaVersion = 1;

    /// <summary>地图文件最大允许字节数。</summary>
    public const int MaxFileBytes = 8 * 1024 * 1024;

    /// <summary>
    /// 文件可声明的最大总格数。文件体积不能限制矩形区域展开后的规模，
    /// 该暂定上限用于阻止极小文件声明超大地图后耗尽内存。
    /// </summary>
    public const long MaxCells = 1_000_000;

    public const int MaxStations = 10_000;
    public const int MaxZones = 10_000;
    public const int MaxTrafficLanes = 10_000;
    public const int MaxCrossingResources = 10_000;

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        // 允许读取注释与尾随逗号：手写地图文件时这两项极常见，
        // 拒绝它们只会让使用者困惑，而不会提高正确性。
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        AllowDuplicateProperties = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>把地图、站点与区域序列化为 JSON 文本。始终写出 <see cref="CurrentSchemaVersion"/>。</summary>
    /// <param name="zones">区域表。为 null 视为无区域。</param>
    /// <param name="name">场地名。</param>
    /// <param name="trafficLayout">可选固定交通布局；null 表示文件不声明该能力。</param>
    public static string Serialize(
        GridMap map,
        StationMap stations,
        string? name = null,
        ZoneMap? zones = null,
        MapTrafficLayout? trafficLayout = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(stations);

        // 内置地图允许把站点标记放在深色边界格；普通地图文件则要求站点格
        // 本身可通行。导出时移除站点格的障碍标记，使保存文件能够按普通地图
        // 重新导入；站点坐标、队列格和其他结构障碍保持不变。
        HashSet<GridPosition> stationCells = stations.Stations
            .Select(station => station.Cell)
            .ToHashSet();
        var dto = new MapFileDto
        {
            SchemaVersion = CurrentSchemaVersion,
            Name = name,
            Rows = map.Rows,
            Columns = map.Columns,
            CellSizeMeters = map.CellSizeMeters,
            Obstacles = map.Obstacles
                .Where(obstacle => !stationCells.Contains(obstacle))
                .OrderBy(o => o.Row)
                .ThenBy(o => o.Column)
                .Select(CellDto.From)
                .ToList(),
            Stations = stations.Stations
                .OrderBy(s => s.Id, StringComparer.Ordinal)
                .Select(s => new StationDto
                {
                    Id = s.Id,
                    Kind = s.Kind.ToString(),
                    Row = s.Cell.Row,
                    Column = s.Cell.Column,
                    DwellSeconds = s.DwellSeconds,
                    ServiceCapacity = s.ServiceCapacity == Station.DefaultServiceCapacity
                        ? null
                        : s.ServiceCapacity,
                    QueueCells = stations.GetQueueCells(s.Id) is { Count: > 0 } queueCells
                        ? queueCells
                            .Select(StationQueueCellDto.From)
                            .ToList()
                        : null,
                })
                .ToList(),
            Zones = (zones?.Zones ?? Enumerable.Empty<Zone>())
                .OrderBy(z => z.Id, StringComparer.Ordinal)
                .Select(ToZoneDto)
                .ToList(),
            TrafficLayout = trafficLayout is null
                ? null
                : ToTrafficLayoutDto(trafficLayout),
        };

        return JsonSerializer.Serialize(dto, SerializerOptions);
    }

    private static TrafficLayoutDto ToTrafficLayoutDto(
        MapTrafficLayout layout) =>
        new()
        {
            Lanes = layout.Lanes
                .OrderBy(
                    lane => lane.LaneId,
                    StringComparer.Ordinal)
                .Select(lane => new TrafficLaneDto
                {
                    Id = lane.LaneId,
                    Axis = lane.Axis.ToString(),
                    Coordinate = lane.Coordinate,
                    Minimum = lane.Minimum,
                    Maximum = lane.Maximum,
                    Direction = lane.Direction,
                    MaxVehicles = lane.MaxVehicles ==
                            int.MaxValue
                        ? null
                        : lane.MaxVehicles,
                    ClearAheadCells =
                        lane.ClearAheadCells == 1
                            ? null
                            : lane.ClearAheadCells,
                })
                .ToList(),
            Crossings = layout.Crossings
                .OrderBy(
                    crossing => crossing.CrossingId,
                    StringComparer.Ordinal)
                .Select(crossing =>
                    new TrafficCrossingResourceDto
                    {
                        Id = crossing.CrossingId,
                        Capacity = crossing.Capacity,
                        Cells = crossing.Cells
                            .Select(cell =>
                                new TrafficLayoutCellDto
                                {
                                    Row = cell.Row,
                                    Column = cell.Column,
                                })
                            .ToList(),
                    })
                .ToList(),
        };

    private static MapTrafficLayout ParseTrafficLayout(
        TrafficLayoutDto dto,
        GridMap map)
    {
        var lanes = new List<FixedTrafficLane>();
        foreach (
            (TrafficLaneDto? lane, int index) in
            (dto.Lanes ??
                new List<TrafficLaneDto>())
            .Select((lane, index) => (lane, index)))
        {
            if (lane is null
                || lane.Axis is null
                || lane.Coordinate is not { } coordinate
                || lane.Minimum is not { } minimum
                || lane.Maximum is not { } maximum
                || lane.Direction is not { } direction
                || !Enum.TryParse(
                    lane.Axis,
                    ignoreCase: false,
                    out FixedTrafficLaneAxis axis)
                || !Enum.IsDefined(axis))
            {
                throw new ArgumentException(
                    $"第 {index + 1} 条固定车道缺少必需字段，或 axis 不是 Row/Column。");
            }
            lanes.Add(new FixedTrafficLane(
                lane.Id ?? string.Empty,
                axis,
                coordinate,
                minimum,
                maximum,
                direction,
                lane.MaxVehicles,
                lane.ClearAheadCells ??
                    1));
        }

        var crossings =
            new List<TrafficCrossingResource>();
        foreach (
            (TrafficCrossingResourceDto? crossing, int index) in
            (dto.Crossings ??
                new List<TrafficCrossingResourceDto>())
            .Select((crossing, index) => (crossing, index)))
        {
            if (crossing is null
                || crossing.Capacity is not { } capacity
                || crossing.Cells is null
                || crossing.Cells.Count == 0)
            {
                throw new ArgumentException(
                    $"第 {index + 1} 个交叉资源缺少 capacity、cells，或列表为空。");
            }
            var cells = new List<GridPosition>(
                crossing.Cells.Count);
            foreach (TrafficLayoutCellDto? cell in
                     crossing.Cells)
            {
                if (cell?.Row is not { } row
                    || cell.Column is not { } column)
                {
                    throw new ArgumentException(
                        $"交叉资源 {crossing.Id ?? index.ToString(CultureInfo.InvariantCulture)} 包含缺失 row/column 的格。");
                }
                cells.Add(new GridPosition(row, column));
            }
            crossings.Add(
                new TrafficCrossingResource(
                    crossing.Id ?? string.Empty,
                    cells,
                    capacity));
        }

        return new MapTrafficLayout(
            map,
            lanes,
            crossings);
    }

    /// <summary>
    /// 转成 DTO。矩形区域写 <c>range</c>，不规则区域写 <c>cells</c>——
    /// 前者让手写文件短得多，后者是通用形式，两者加载器都支持。
    /// </summary>
    private static ZoneDto ToZoneDto(Zone zone)
    {
        var dto = new ZoneDto { Id = zone.Id, Name = zone.Name, Kind = zone.Kind };

        if (TryGetRectangle(zone, out ZoneRangeDto? range))
        {
            dto.Range = range;
            return dto;
        }

        dto.Cells = zone.Cells.Select(CellDto.From).ToList();
        return dto;
    }

    /// <summary>判断区域格子是否恰好铺满一个矩形；是则给出该矩形。</summary>
    private static bool TryGetRectangle(Zone zone, [NotNullWhen(true)] out ZoneRangeDto? range)
    {
        range = null;

        int minRow = zone.Cells.Min(c => c.Row);
        int maxRow = zone.Cells.Max(c => c.Row);
        int minColumn = zone.Cells.Min(c => c.Column);
        int maxColumn = zone.Cells.Max(c => c.Column);

        int rowCount = maxRow - minRow + 1;
        int columnCount = maxColumn - minColumn + 1;

        // 格数不匹配就不可能是满矩形，无需逐格核对。
        if (rowCount * columnCount != zone.CellCount)
        {
            return false;
        }

        for (int row = minRow; row <= maxRow; row++)
        {
            for (int column = minColumn; column <= maxColumn; column++)
            {
                if (!zone.Contains(new GridPosition(row, column)))
                {
                    return false;
                }
            }
        }

        range = new ZoneRangeDto
        {
            Row = minRow,
            Column = minColumn,
            RowCount = rowCount,
            ColumnCount = columnCount,
        };
        return true;
    }

    /// <summary>
    /// 从 JSON 文本解析地图。任何格式或语义问题都返回失败结果，不抛异常。
    /// </summary>
    public static MapLoadResult Parse(string json) =>
        Parse(json, allowStationCellOnObstacle: false);

    internal static MapLoadResult ParseForMapVariant(string json) =>
        Parse(json, allowStationCellOnObstacle: true);

    private static MapLoadResult Parse(
        string json,
        bool allowStationCellOnObstacle)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return MapLoadResult.Fail(new[] { "文件内容为空。" });
        }

        if (Encoding.UTF8.GetByteCount(json) > MaxFileBytes)
        {
            return MapLoadResult.Fail(new[]
            {
                $"地图文件超过 {MaxFileBytes} 字节上限。",
            });
        }

        MapFileDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<MapFileDto>(json, SerializerOptions);
        }
        catch (JsonException ex)
        {
            string? schemaProblem =
                DescribeSchemaVersionTypeProblem(json);
            return MapLoadResult.Fail(new[]
            {
                schemaProblem
                ?? $"JSON 格式错误（第 {ex.LineNumber + 1} 行）：{ex.Message}",
            });
        }

        if (dto is null)
        {
            return MapLoadResult.Fail(new[] { "文件内容为 null，不是有效的地图对象。" });
        }

        var problems = new List<string>();

        // 版本策略必须显式区分三种情况，而不是「不等就报错」：
        //   · 低于最低支持版本 → 结构已经无法理解（例如更早的实验格式），拒绝；
        //   · 旧版本但仍在支持区间 → 兼容加载，并把「这是旧版本」反映到结果里；
        //   · 高于当前版本 → 文件里有本程序不认识的字段语义，猜它等于读错它，拒绝。
        int version = dto.SchemaVersion ?? 0;
        if (dto.SchemaVersion is not { } declaredVersion)
        {
            problems.Add("缺少 schemaVersion 字段。");
        }
        else if (declaredVersion < MinSupportedSchemaVersion)
        {
            problems.Add(
                $"schemaVersion={declaredVersion} 低于最低支持版本 {MinSupportedSchemaVersion}，无法解析。");
        }
        else if (declaredVersion > CurrentSchemaVersion)
        {
            problems.Add(
                $"schemaVersion={declaredVersion} 高于当前支持版本 {CurrentSchemaVersion}：" +
                "该文件由更新版本的程序写出，本版本不认识其中的新字段，拒绝加载以免误读。");
        }

        int rows = dto.Rows ?? 0;
        if (rows <= 0)
        {
            problems.Add("rows 缺失或不是正整数。");
        }

        int columns = dto.Columns ?? 0;
        if (columns <= 0)
        {
            problems.Add("columns 缺失或不是正整数。");
        }

        long totalCells = (long)rows * columns;
        if (rows > 0 && columns > 0 && totalCells > MaxCells)
        {
            problems.Add(
                $"地图总格数 {totalCells} 超过 {MaxCells} 上限。");
        }

        double cellSize = dto.CellSizeMeters ?? 0.0;
        if (cellSize <= 0.0 || !double.IsFinite(cellSize))
        {
            problems.Add("cellSizeMeters 缺失或不是有限正数。");
        }

        // v1 文件里不该出现 zones：那个版本的格式声明里没有区域概念。
        // 静默忽略会让「改错了版本号的文件」看起来像正常加载，所以宁可报错。
        if (version == 1 && dto.Zones is { Count: > 0 })
        {
            problems.Add("schemaVersion=1 的文件不得包含 zones 字段：该版本没有区域概念，请把 schemaVersion 改成 2。");
        }
        if (version == 1 && dto.TrafficLayout is not null)
        {
            problems.Add(
                "schemaVersion=1 的文件不得包含 trafficLayout 字段：该版本没有固定交通布局概念，请把 schemaVersion 改成 2。");
        }

        if ((dto.Obstacles?.Count ?? 0) > totalCells)
        {
            problems.Add("障碍格数量超过地图总格数。");
        }

        if (dto.Obstacles?.Any(cell => cell is null) == true)
        {
            problems.Add("障碍格列表包含 null 元素。");
        }

        if ((dto.Stations?.Count ?? 0) > MaxStations)
        {
            problems.Add($"站点数量超过 {MaxStations} 上限。");
        }

        if (dto.Stations?.Any(station => station is null) == true)
        {
            problems.Add("站点列表包含 null 元素。");
        }

        if ((dto.Zones?.Count ?? 0) > MaxZones)
        {
            problems.Add($"区域数量超过 {MaxZones} 上限。");
        }

        if (dto.Zones?.Any(zone => zone is null) == true)
        {
            problems.Add("区域列表包含 null 元素。");
        }
        if (dto.TrafficLayout is { } trafficLayoutDto)
        {
            if (trafficLayoutDto.Lanes is null
                || trafficLayoutDto.Lanes.Count == 0)
            {
                problems.Add(
                    "trafficLayout.lanes 缺失或为空。");
            }
            else if (trafficLayoutDto.Lanes.Count >
                     MaxTrafficLanes)
            {
                problems.Add(
                    $"固定车道数量超过 {MaxTrafficLanes} 上限。");
            }
            if (trafficLayoutDto.Lanes?.Any(
                    lane => lane is null) == true)
            {
                problems.Add(
                    "trafficLayout.lanes 包含 null 元素。");
            }
            if ((trafficLayoutDto.Crossings?.Count ?? 0) >
                MaxCrossingResources)
            {
                problems.Add(
                    $"交叉资源数量超过 {MaxCrossingResources} 上限。");
            }
            if (trafficLayoutDto.Crossings?.Any(
                    crossing => crossing is null) == true)
            {
                problems.Add(
                    "trafficLayout.crossings 包含 null 元素。");
            }
        }

        // 结构性字段有问题时不再往下走：继续解析只会在错误前提上产生更多噪声错误。
        if (problems.Count > 0)
        {
            return MapLoadResult.Fail(problems);
        }

        GridMap map;
        try
        {
            var obstacles = (dto.Obstacles ?? new List<CellDto>())
                .Select(o => o.ToGridPosition())
                .ToList();

            map = new GridMap(rows, columns, cellSize, obstacles);
        }
        catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException)
        {
            return MapLoadResult.Fail(new[] { $"障碍格无效：{ex.Message}" });
        }

        MapTrafficLayout? loadedTrafficLayout = null;
        if (dto.TrafficLayout is { } layoutDto)
        {
            try
            {
                loadedTrafficLayout = ParseTrafficLayout(
                    layoutDto,
                    map);
            }
            catch (ArgumentException ex)
            {
                return MapLoadResult.Fail(new[]
                {
                    $"固定交通布局无效：{ex.Message}",
                });
            }
        }

        var stationList = new List<Station>();
        var stationQueueCells =
            new Dictionary<string, IReadOnlyList<GridPosition>>(
                StringComparer.Ordinal);
        foreach (StationDto stationDto in dto.Stations ?? new List<StationDto>())
        {
            if (string.IsNullOrWhiteSpace(stationDto.Id) ||
                !string.Equals(
                    stationDto.Id,
                    stationDto.Id.Trim(),
                    StringComparison.Ordinal))
            {
                problems.Add("站点 id 不得为空或有首尾空白。");
                continue;
            }

            if (!Enum.TryParse(
                    stationDto.Kind,
                    ignoreCase: true,
                    out StationKind kind) ||
                !Enum.IsDefined(kind) ||
                !string.Equals(
                    stationDto.Kind,
                    kind.ToString(),
                    StringComparison.OrdinalIgnoreCase))
            {
                problems.Add(
                    $"无法识别站点 {stationDto.Id} 的类型 " +
                    $"{stationDto.Kind}；必须使用已知枚举名称。");
                continue;
            }

            if (stationDto.Row is not { } row || stationDto.Column is not { } column)
            {
                problems.Add($"站点 {stationDto.Id} 缺少 row/column。");
                continue;
            }

            if (row < 0 || column < 0)
            {
                problems.Add($"站点 {stationDto.Id} 的 row/column 不能为负。");
                continue;
            }

            if (stationDto.DwellSeconds is { } dwell && (!double.IsFinite(dwell) || dwell < 0.0))
            {
                problems.Add($"站点 {stationDto.Id} 的 dwellSeconds 必须是非负有限数值。");
                continue;
            }

            if (stationDto.ServiceCapacity is { } capacity &&
                (capacity < 1 || capacity > Station.MaxServiceCapacity))
            {
                problems.Add(
                    $"站点 {stationDto.Id} 的 serviceCapacity 必须在 " +
                    $"1..{Station.MaxServiceCapacity} 内。");
                continue;
            }

            var queueCells = new List<GridPosition>();
            bool invalidQueueCell = false;
            for (int index = 0;
                 index < (stationDto.QueueCells?.Count ?? 0);
                 index++)
            {
                StationQueueCellDto? queueDto = stationDto.QueueCells![index];
                if (queueDto?.Row is not { } queueRow ||
                    queueDto.Column is not { } queueColumn ||
                    queueRow < 0 ||
                    queueColumn < 0)
                {
                    problems.Add(
                        $"站点 {stationDto.Id} 的 queueCells[{index}] " +
                        "必须包含非负 row/column。");
                    invalidQueueCell = true;
                    break;
                }

                queueCells.Add(new GridPosition(queueRow, queueColumn));
            }

            if (invalidQueueCell)
            {
                continue;
            }

            try
            {
                stationList.Add(Station.Create(
                    stationDto.Id,
                    kind,
                    new GridPosition(row, column),
                    stationDto.DwellSeconds,
                    stationDto.ServiceCapacity ?? Station.DefaultServiceCapacity));
                if (queueCells.Count > 0)
                {
                    stationQueueCells[stationDto.Id] = queueCells.ToArray();
                }
            }
            catch (ArgumentException ex)
            {
                problems.Add(ex.Message);
            }
        }

        if (problems.Count > 0)
        {
            return MapLoadResult.Fail(problems);
        }

        StationMap stations;
        try
        {
            stations = new StationMap(stationList, stationQueueCells);
        }
        catch (ArgumentException ex)
        {
            return MapLoadResult.Fail(new[] { ex.Message });
        }

        var zoneList = new List<Zone>();
        foreach (ZoneDto zoneDto in dto.Zones ?? new List<ZoneDto>())
        {
            if (string.IsNullOrWhiteSpace(zoneDto.Id) ||
                !string.Equals(
                    zoneDto.Id,
                    zoneDto.Id.Trim(),
                    StringComparison.Ordinal))
            {
                problems.Add("缺少 id 的区域无效：id 不得为空或有首尾空白。");
                continue;
            }

            if (zoneDto.Cells is { Count: > 0 } && zoneDto.Range is not null)
            {
                problems.Add($"区域 {zoneDto.Id} 同时给了 cells 与 range，无法确定以哪个为准。");
                continue;
            }

            if (zoneDto.Cells?.Any(cell => cell is null) == true)
            {
                problems.Add($"区域 {zoneDto.Id} 的 cells 包含 null 元素。");
                continue;
            }

            IReadOnlyList<GridPosition>? cells = null;
            if (zoneDto.Cells is { Count: > 0 } cellsDto)
            {
                cells = cellsDto.Select(c => c.ToGridPosition()).ToList();
            }
            else if (zoneDto.Range is { } range)
            {
                cells = ExpandRange(zoneDto.Id, range, map, problems);
            }

            if (cells is null)
            {
                problems.Add($"区域 {zoneDto.Id} 缺少格子定义（cells 或 range 二选一）。");
                continue;
            }

            try
            {
                // Kind 不做取值校验：语义未定义，任何标签都只能原样保存。
                zoneList.Add(Zone.Create(zoneDto.Id, cells, zoneDto.Name, zoneDto.Kind));
            }
            catch (ArgumentException ex)
            {
                problems.Add(ex.Message);
            }
        }

        if (problems.Count > 0)
        {
            return MapLoadResult.Fail(problems);
        }

        ZoneMap zones;
        try
        {
            zones = new ZoneMap(zoneList);
        }
        catch (ArgumentException ex)
        {
            return MapLoadResult.Fail(new[] { ex.Message });
        }

        // 站点与区域对地图的相容性校验必须放在最后：它们落在障碍上属于语义错误，
        // 但不影响「地图本身可用」这个判断，所以要先把结构问题全部报完。
        // 区域不得压障碍格 —— 前提：区域用于框定「可用范围」，范围内不该含不可通行格。
        // 区域不得重叠 —— 前提：区域语义未定义时共享格没有唯一归属，按区域分支的规则会随遍历顺序变化。
        // 语义若改为禁入区／分层区域，这两条校验需重新评估，不得默认沿用。
        var compatibility = new List<string>();
        compatibility.AddRange(stations.Validate(
            map,
            allowStationCellOnObstacle));
        compatibility.AddRange(zones.Validate(map));
        if (compatibility.Count > 0)
        {
            return MapLoadResult.Fail(compatibility);
        }

        return MapLoadResult.Ok(
            map,
            stations,
            zones,
            dto.Name,
            version,
            loadedTrafficLayout);
    }

    /// <summary>
    /// 把矩形范围展开成格子列表。范围非法返回 null，并把原因写进 <paramref name="problems"/>。
    /// </summary>
    /// <remarks>
    /// 行数/列数必须是正整数：允许 0 或负数会得到「空区域」或「反向区域」，
    /// 前者迟早被误当成合法配置，后者展开后是空集，都属于静默失败。
    /// 越界不在这里判断——统一交给 <see cref="ZoneMap.Validate"/>，错误口径只保留一处。
    /// </remarks>
    private static IReadOnlyList<GridPosition>? ExpandRange(
        string zoneId,
        ZoneRangeDto range,
        GridMap map,
        List<string> problems)
    {
        if (range.Row is not { } startRow || range.Column is not { } startColumn)
        {
            problems.Add($"区域 {zoneId} 的 range 缺少 row/column。");
            return null;
        }

        if (range.RowCount is not { } rowCount || rowCount <= 0)
        {
            problems.Add($"区域 {zoneId} 的 range.rowCount 必须是正整数。");
            return null;
        }

        if (range.ColumnCount is not { } columnCount || columnCount <= 0)
        {
            problems.Add($"区域 {zoneId} 的 range.columnCount 必须是正整数。");
            return null;
        }

        long endRow = (long)startRow + rowCount;
        long endColumn = (long)startColumn + columnCount;
        long cellCount = (long)rowCount * columnCount;
        if (startRow < 0
            || startColumn < 0
            || endRow > map.Rows
            || endColumn > map.Columns
            || cellCount > (long)map.Rows * map.Columns)
        {
            problems.Add($"区域 {zoneId} 的 range 超出地图边界或格子总数。");
            return null;
        }

        var cells = new List<GridPosition>((int)cellCount);
        for (int row = startRow; row < startRow + rowCount; row++)
        {
            for (int column = startColumn; column < startColumn + columnCount; column++)
            {
                cells.Add(new GridPosition(row, column));
            }
        }

        return cells;
    }

    /// <summary>从文件读取。文件不存在或读取失败返回失败结果。</summary>
    public static MapLoadResult Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string json;
        try
        {
            json = BoundedTextFileReader.ReadAllText(
                path,
                MaxFileBytes,
                "地图文件");
        }
        catch (FileNotFoundException)
        {
            return MapLoadResult.Fail(new[] { $"文件不存在：{path}" });
        }
        catch (Exception ex) when (
            ex is IOException
            or UnauthorizedAccessException
            or InvalidDataException)
        {
            return MapLoadResult.Fail(new[] { $"读取文件失败：{ex.Message}" });
        }

        return Parse(json);
    }

    /// <summary>从文件异步读取；文件解析在异步读取完成后执行。</summary>
    public static async Task<MapLoadResult> LoadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string json;
        try
        {
            json = await BoundedTextFileReader.ReadAllTextAsync(
                path,
                MaxFileBytes,
                "地图文件",
                cancellationToken).ConfigureAwait(false);
        }
        catch (FileNotFoundException)
        {
            return MapLoadResult.Fail(new[] { $"文件不存在：{path}" });
        }
        catch (Exception ex) when (
            ex is IOException
            or UnauthorizedAccessException
            or InvalidDataException)
        {
            return MapLoadResult.Fail(new[] { $"读取文件失败：{ex.Message}" });
        }

        MapLoadResult result = await Task.Run(
            () => Parse(json),
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>
    /// 保存到文件。先写临时文件再原子替换，避免写到一半崩溃留下截断文件。
    /// </summary>
    /// <param name="zones">区域表。为 null 视为无区域。</param>
    /// <param name="name">场地名。</param>
    public static void Save(
        string path,
        GridMap map,
        StationMap stations,
        string? name = null,
        ZoneMap? zones = null,
        MapTrafficLayout? trafficLayout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(stations);

        string json = SerializeForSave(
            map,
            stations,
            name,
            zones,
            trafficLayout);

        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempDirectory = directory ?? Environment.CurrentDirectory;
        string tempPath = Path.Combine(
            tempDirectory,
            $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            AtomicTextFileWriter.WriteAndFlushTemporaryFile(
                tempPath,
                json,
                MaxFileBytes,
                "地图文件");
            MapLoadResult verification = Load(tempPath);
            if (!verification.Success)
            {
                throw new InvalidOperationException(
                    "地图临时文件回读校验失败：" +
                    string.Join("；", verification.Problems));
            }

            AtomicFilePublisher.Publish(tempPath, fullPath);
        }
        finally
        {
            TryDeleteTemporaryFile(tempPath);
        }
    }

    /// <summary>异步保存到文件；序列化、写入、回读校验和原子发布不占用调用线程同步等待。</summary>
    public static async Task SaveAsync(
        string path,
        GridMap map,
        StationMap stations,
        string? name = null,
        ZoneMap? zones = null,
        CancellationToken cancellationToken = default,
        MapTrafficLayout? trafficLayout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(stations);

        string json = await Task.Run(
            () => SerializeForSave(
                map,
                stations,
                name,
                zones,
                trafficLayout),
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempDirectory = directory ?? Environment.CurrentDirectory;
        string tempPath = Path.Combine(
            tempDirectory,
            $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await AtomicTextFileWriter.WriteAndFlushTemporaryFileAsync(
                tempPath,
                json,
                MaxFileBytes,
                "地图文件",
                cancellationToken).ConfigureAwait(false);
            MapLoadResult verification = await LoadAsync(
                tempPath,
                cancellationToken).ConfigureAwait(false);
            if (!verification.Success)
            {
                throw new InvalidOperationException(
                    "地图临时文件回读校验失败：" +
                    string.Join("；", verification.Problems));
            }

            cancellationToken.ThrowIfCancellationRequested();
            AtomicFilePublisher.Publish(tempPath, fullPath);
        }
        finally
        {
            TryDeleteTemporaryFile(tempPath);
        }
    }

    private static string SerializeForSave(
        GridMap map,
        StationMap stations,
        string? name,
        ZoneMap? zones,
        MapTrafficLayout? trafficLayout)
    {
        long totalCells = (long)map.Rows * map.Columns;
        if (totalCells > MaxCells)
        {
            throw new InvalidOperationException(
                $"地图总格数 {totalCells} 超过 {MaxCells} 上限，拒绝保存不可加载文件。");
        }

        string json = Serialize(
            map,
            stations,
            name,
            zones,
            trafficLayout);
        if (Utf8NoBom.GetByteCount(json) > MaxFileBytes)
        {
            throw new InvalidOperationException(
                $"地图序列化后超过 {MaxFileBytes} 字节上限，拒绝保存不可回读文件。");
        }

        return json;
    }

    private static string? DescribeSchemaVersionTypeProblem(
        string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(
                json,
                new JsonDocumentOptions
                {
                    CommentHandling =
                        JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                });
            if (document.RootElement.ValueKind !=
                    JsonValueKind.Object
                || !document.RootElement.TryGetProperty(
                    "schemaVersion",
                    out JsonElement version)
                || version.ValueKind is
                    JsonValueKind.Number)
            {
                return null;
            }
            string actual = version.ValueKind ==
                    JsonValueKind.String
                ? $"字符串“{version.GetString()}”"
                : version.ValueKind.ToString();
            return
                $"schemaVersion 必须是整数 {CurrentSchemaVersion}，当前是{actual}。" +
                "普通地图文件应直接以数字 schemaVersion 开头；若这是 rcs-map-variant-v1 版本文档，请使用地图版本恢复入口并保留工作区和版本身份。";
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void TryDeleteTemporaryFile(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // 保留原始写入、回读或发布异常。
        }
        catch (UnauthorizedAccessException)
        {
            // 保留原始写入、回读或发布异常。
        }
    }
}
