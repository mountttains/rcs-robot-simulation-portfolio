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
}

/// <summary>
/// 地图加载结果。失败时携带全部问题描述，成功时携带可用的地图与站点。
/// </summary>
/// <remarks>
/// 用结果对象而不是抛异常表达业务失败：加载坏文件是**预期内的输入**，
/// 上层需要给它一个提示文案，而不是让异常穿透到 UI 线程。
/// 真正的编程错误（null 参数等）仍然抛异常。
/// </remarks>
public sealed record MapLoadResult(
    bool Success,
    GridMap? Map,
    StationMap? Stations,
    string? Name,
    IReadOnlyList<string> Problems)
{
    public static MapLoadResult Ok(GridMap map, StationMap stations, string? name) =>
        new(true, map, stations, name, Array.Empty<string>());

    public static MapLoadResult Fail(IReadOnlyList<string> problems) =>
        new(false, null, null, null, problems);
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
    /// <summary>当前文件格式版本。</summary>
    public const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        // 允许读取注释与尾随逗号：手写地图文件时这两项极常见，
        // 拒绝它们只会让使用者困惑，而不会提高正确性。
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>把地图与站点序列化为 JSON 文本。</summary>
    public static string Serialize(GridMap map, StationMap stations, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(stations);

        var dto = new MapFileDto
        {
            SchemaVersion = CurrentSchemaVersion,
            Name = name,
            Rows = map.Rows,
            Columns = map.Columns,
            CellSizeMeters = map.CellSizeMeters,
            Obstacles = map.Obstacles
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
                })
                .ToList(),
        };

        return JsonSerializer.Serialize(dto, SerializerOptions);
    }

    /// <summary>
    /// 从 JSON 文本解析地图。任何格式或语义问题都返回失败结果，不抛异常。
    /// </summary>
    public static MapLoadResult Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return MapLoadResult.Fail(new[] { "文件内容为空。" });
        }

        MapFileDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<MapFileDto>(json, SerializerOptions);
        }
        catch (JsonException ex)
        {
            // 只透出位置信息，不回显全文：坏文件可能很大，整段塞进提示没有意义。
            return MapLoadResult.Fail(new[] { $"JSON 格式错误（第 {ex.LineNumber + 1} 行）：{ex.Message}" });
        }

        if (dto is null)
        {
            return MapLoadResult.Fail(new[] { "文件内容为 null，不是有效的地图对象。" });
        }

        var problems = new List<string>();

        if (dto.SchemaVersion is not { } version)
        {
            problems.Add("缺少 schemaVersion 字段。");
        }
        else if (version != CurrentSchemaVersion)
        {
            problems.Add($"schemaVersion={version} 与当前支持版本 {CurrentSchemaVersion} 不符。");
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

        double cellSize = dto.CellSizeMeters ?? 0.0;
        if (cellSize <= 0.0 || !double.IsFinite(cellSize))
        {
            problems.Add("cellSizeMeters 缺失或不是有限正数。");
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

        var stationList = new List<Station>();
        foreach (StationDto stationDto in dto.Stations ?? new List<StationDto>())
        {
            if (string.IsNullOrWhiteSpace(stationDto.Id))
            {
                problems.Add("存在缺少 id 的站点。");
                continue;
            }

            if (!Enum.TryParse(stationDto.Kind, ignoreCase: true, out StationKind kind))
            {
                problems.Add($"站点 {stationDto.Id} 的类型 {stationDto.Kind} 无法识别。");
                continue;
            }

            if (stationDto.Row is not { } row || stationDto.Column is not { } column)
            {
                problems.Add($"站点 {stationDto.Id} 缺少 row/column。");
                continue;
            }

            if (stationDto.DwellSeconds is { } dwell && (!double.IsFinite(dwell) || dwell < 0.0))
            {
                problems.Add($"站点 {stationDto.Id} 的 dwellSeconds 必须是非负有限数值。");
                continue;
            }

            stationList.Add(Station.Create(
                stationDto.Id,
                kind,
                new GridPosition(row, column),
                stationDto.DwellSeconds));
        }

        if (problems.Count > 0)
        {
            return MapLoadResult.Fail(problems);
        }

        StationMap stations;
        try
        {
            stations = new StationMap(stationList);
        }
        catch (ArgumentException ex)
        {
            return MapLoadResult.Fail(new[] { ex.Message });
        }

        // 站点与地图的相容性校验必须放在最后：站点落在障碍上属于语义错误，
        // 但它不影响「地图本身可用」这个判断，所以要先把结构问题全部报完。
        IReadOnlyList<string> compatibility = stations.Validate(map);
        if (compatibility.Count > 0)
        {
            return MapLoadResult.Fail(compatibility);
        }

        return MapLoadResult.Ok(map, stations, dto.Name);
    }

    /// <summary>从文件读取。文件不存在或读取失败返回失败结果。</summary>
    public static MapLoadResult Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (!File.Exists(path))
        {
            return MapLoadResult.Fail(new[] { $"文件不存在：{path}" });
        }

        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return MapLoadResult.Fail(new[] { $"读取文件失败：{ex.Message}" });
        }

        return Parse(json);
    }

    /// <summary>
    /// 保存到文件。先写临时文件再原子替换，避免写到一半崩溃留下截断文件。
    /// </summary>
    public static void Save(string path, GridMap map, StationMap stations, string? name = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(stations);

        string json = Serialize(map, stations, name);
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = $"{path}.tmp";
        File.WriteAllText(tempPath, json);

        // File.Move 的 overwrite 版本在同卷上是原子替换。
        // 不用「先删再写」：那会在两步之间留下无文件窗口，崩溃时数据直接丢失。
        File.Move(tempPath, path, overwrite: true);
    }
}
