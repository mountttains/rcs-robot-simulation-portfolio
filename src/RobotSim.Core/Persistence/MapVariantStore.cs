using System.Text.Json;
using System.Text.Json.Serialization;
using RobotSim.Core.Map;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Persistence;

/// <summary>地图变体目录加载结果。</summary>
public sealed record MapVariantCatalogResult(
    IReadOnlyList<ShowcaseVenue> Variants,
    IReadOnlyList<string> Problems);

public sealed record MapVariantDocumentReadResult(
    bool Success,
    ShowcaseVenue? Venue,
    string? Problem);

/// <summary>应用托管的不可变地图版本存储。</summary>
public interface IMapVariantStore
{
    Task<MapVariantCatalogResult> LoadAllAsync(
        CancellationToken cancellationToken = default);

    Task SaveAsync(
        ShowcaseVenue variant,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// 以单文件单版本的 JSON 目录保存站点布局变体。
/// </summary>
/// <remarks>
/// 外层文档保存地图族和版本身份，内层继续使用正式地图文件 DTO 与
/// <see cref="MapFileService"/> 校验，避免为地图编辑再维护第二套地图语法。
/// </remarks>
public sealed class JsonMapVariantStore : IMapVariantStore
{
    public const string FormatVersion = "rcs-map-variant-v1";
    public const int MaxVariantFiles = 10_000;
    public const long MaxDocumentBytes = MapFileService.MaxFileBytes + (1024 * 1024);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public JsonMapVariantStore(string? directory = null)
    {
        Directory = Path.GetFullPath(
            string.IsNullOrWhiteSpace(directory)
                ? DefaultDirectory
                : directory);
    }

    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RcsRobotSimulation",
        "map-variants");

    public string Directory { get; }

    /// <summary>
    /// 读取单个正式地图版本文档，保留版本标识、工作区和来源版本。
    /// 这用于用户显式选择已保存版本文档时的恢复，不等同于普通地图导入。
    /// </summary>
    public static async Task<MapVariantDocumentReadResult>
        ReadPortableDocumentAsync(
            string path,
            CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            string json = await BoundedTextFileReader
                .ReadAllTextAsync(
                    path,
                    MaxDocumentBytes,
                    "地图版本文件",
                    cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return new MapVariantDocumentReadResult(
                true,
                Read(json, expectedFilePath: path),
                null);
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or ArgumentException
            or InvalidOperationException)
        {
            return new MapVariantDocumentReadResult(
                false,
                null,
                exception.Message);
        }
    }

    public async Task<MapVariantCatalogResult> LoadAllAsync(
        CancellationToken cancellationToken = default)
    {
        if (!System.IO.Directory.Exists(Directory))
        {
            return new MapVariantCatalogResult(
                Array.Empty<ShowcaseVenue>(),
                Array.Empty<string>());
        }

        string[] files;
        try
        {
            files = System.IO.Directory
                .EnumerateFiles(
                    Directory,
                    "*.json",
                    SearchOption.TopDirectoryOnly)
                .Where(path => !IsHiddenOrTemporary(path))
                .OrderBy(path => path, StringComparer.Ordinal)
                .Take(MaxVariantFiles + 1)
                .ToArray();
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException)
        {
            return new MapVariantCatalogResult(
                Array.Empty<ShowcaseVenue>(),
                new[] { $"无法枚举地图版本目录：{exception.Message}" });
        }

        var problems = new List<string>();
        if (files.Length > MaxVariantFiles)
        {
            problems.Add(
                $"地图版本文件超过 {MaxVariantFiles} 个，只加载前 {MaxVariantFiles} 个。");
            files = files.Take(MaxVariantFiles).ToArray();
        }

        var variants = new List<ShowcaseVenue>();
        foreach (string path in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                string json = await BoundedTextFileReader.ReadAllTextAsync(
                    path,
                    MaxDocumentBytes,
                    "地图版本文件",
                    cancellationToken).ConfigureAwait(false);
                ShowcaseVenue variant = Read(json, path);
                if (variants.Any(candidate => string.Equals(
                        candidate.Id,
                        variant.Id,
                        StringComparison.Ordinal)))
                {
                    problems.Add(
                        $"{Path.GetFileName(path)} 的版本标识 {variant.Id} 与其他文件重复，已跳过。");
                    continue;
                }

                variants.Add(variant);
            }
            catch (Exception exception) when (
                exception is IOException
                or UnauthorizedAccessException
                or InvalidDataException
                or ArgumentException
                or InvalidOperationException)
            {
                problems.Add(
                    $"{Path.GetFileName(path)} 加载失败：{exception.Message}");
            }
        }

        return new MapVariantCatalogResult(
            Array.AsReadOnly(
                variants
                    .OrderBy(variant => variant.MapFamilyName, StringComparer.Ordinal)
                    .ThenBy(variant => variant.MapFamilyId, StringComparer.Ordinal)
                    .ThenBy(variant => variant.MapVariantNumber)
                    .ToArray()),
            Array.AsReadOnly(problems.ToArray()));
    }

    public async Task SaveAsync(
        ShowcaseVenue variant,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(variant);
        ValidateVariantIdentity(variant);

        MapVariantFileDto document = CreateDocument(variant);
        string json = JsonSerializer.Serialize(
            document,
            SerializerOptions);
        _ = Read(json, expectedFilePath: null);

        string path = Path.Combine(
            Directory,
            $"{variant.Id}.json");
        if (File.Exists(path))
        {
            throw new InvalidOperationException(
                $"地图版本 {variant.Id} 已存在，拒绝对不可变版本覆盖。");
        }

        await AtomicTextFileWriter.WriteAllTextAsync(
            path,
            json,
            MaxDocumentBytes,
            "地图版本文件",
            cancellationToken).ConfigureAwait(false);
    }

    private static MapVariantFileDto CreateDocument(
        ShowcaseVenue variant)
    {
        string mapJson = MapFileService.Serialize(
            variant.Map,
            variant.Stations,
            variant.Name,
            variant.Zones,
            variant.TrafficLayout);
        MapFileDto map = JsonSerializer.Deserialize<MapFileDto>(
                mapJson,
                SerializerOptions)
            ?? throw new InvalidOperationException(
                "地图版本内层地图序列化失败。");

        return new MapVariantFileDto
        {
            SchemaVersion = FormatVersion,
            VariantId = variant.Id,
            VariantName = variant.Name,
            Description = variant.Description,
            MapFamilyId = variant.MapFamilyId,
            MapFamilyName = variant.MapFamilyName,
            MapVariantLabel = variant.MapVariantLabel,
            MapVariantNumber = variant.MapVariantNumber,
            SourceVariantId = variant.SourceVariantId,
            Lanes = variant.Lanes
                .Select(lane => new MapVariantLaneDto
                {
                    StartRow = lane.StartRow,
                    StartColumn = lane.StartColumn,
                    RowCount = lane.RowCount,
                    ColumnCount = lane.ColumnCount,
                })
                .ToList(),
            Map = map,
        };
    }

    private static ShowcaseVenue Read(
        string json,
        string? expectedFilePath)
    {
        MapVariantFileDto? document;
        try
        {
            document = JsonSerializer.Deserialize<MapVariantFileDto>(
                json,
                SerializerOptions);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"地图版本 JSON 格式错误：{exception.Message}",
                exception);
        }

        if (document is null
            || !string.Equals(
                document.SchemaVersion,
                FormatVersion,
                StringComparison.Ordinal)
            || document.Map is null)
        {
            throw new InvalidDataException(
                $"地图版本文件必须使用 {FormatVersion} 且包含 map。");
        }

        string variantId = RequireIdentifier(
            document.VariantId,
            "variantId");
        string variantName = RequireText(
            document.VariantName,
            "variantName",
            4096);
        string description = RequireText(
            document.Description,
            "description",
            4096);
        string familyId = RequireIdentifier(
            document.MapFamilyId,
            "mapFamilyId");
        string familyName = RequireText(
            document.MapFamilyName,
            "mapFamilyName",
            4096);
        string variantLabel = RequireIdentifier(
            document.MapVariantLabel,
            "mapVariantLabel");
        int variantNumber = document.MapVariantNumber
            ?? throw new InvalidDataException(
                "地图版本文件缺少 mapVariantNumber。");
        if (variantNumber <= 0)
        {
            throw new InvalidDataException(
                "持久化地图版本的 mapVariantNumber 必须大于 0。");
        }

        string? sourceVariantId = string.IsNullOrWhiteSpace(
            document.SourceVariantId)
            ? null
            : RequireIdentifier(
                document.SourceVariantId,
                "sourceVariantId");
        if (expectedFilePath is { } path)
        {
            string expectedStem = Path.GetFileNameWithoutExtension(path);
            if (!string.Equals(
                    expectedStem,
                    variantId,
                    StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    "地图版本文件名与 variantId 不一致。");
            }
        }

        string nestedMapJson = JsonSerializer.Serialize(
            document.Map,
            SerializerOptions);
        MapLoadResult mapResult =
            MapFileService.ParseForMapVariant(nestedMapJson);
        if (!mapResult.Success)
        {
            throw new InvalidDataException(
                string.Join("；", mapResult.Problems));
        }

        var lanes = new List<ZoneRect>();
        foreach (MapVariantLaneDto? lane in
                 document.Lanes ?? new List<MapVariantLaneDto>())
        {
            if (lane is null
                || lane.StartRow < 0
                || lane.StartColumn < 0
                || lane.RowCount <= 0
                || lane.ColumnCount <= 0
                || (long)lane.StartRow + lane.RowCount >
                    mapResult.Map!.Rows
                || (long)lane.StartColumn + lane.ColumnCount >
                    mapResult.Map.Columns)
            {
                throw new InvalidDataException(
                    "地图版本包含越界或无效的工作区域。");
            }

            lanes.Add(new ZoneRect(
                lane.StartRow,
                lane.StartColumn,
                lane.RowCount,
                lane.ColumnCount));
        }

        try
        {
            return ShowcaseVenue.CreateVariant(
                variantId,
                variantName,
                description,
                familyId,
                familyName,
                variantNumber,
                sourceVariantId,
                mapResult.Map!,
                mapResult.Stations!,
                mapResult.Zones!,
                lanes,
                generationSeed: null,
                trafficLayout:
                    mapResult.TrafficLayout);
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or InvalidOperationException)
        {
            throw new InvalidDataException(
                $"地图版本不能装配为场景：{exception.Message}",
                exception);
        }
    }

    private static void ValidateVariantIdentity(
        ShowcaseVenue variant)
    {
        _ = RequireIdentifier(variant.Id, nameof(variant.Id));
        _ = RequireIdentifier(
            variant.MapFamilyId,
            nameof(variant.MapFamilyId));
        if (variant.MapVariantNumber <= 0)
        {
            throw new InvalidOperationException(
                "只有派生地图版本可以写入版本目录。");
        }

        if (variant.Id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new InvalidOperationException(
                "地图版本标识包含不能用于文件名的字符。");
        }
    }

    private static string RequireIdentifier(
        string? value,
        string field)
    {
        string normalized = RequireText(value, field, 128);
        if (!string.Equals(
                normalized,
                normalized.Trim(),
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"{field} 不得有首尾空白。");
        }

        return normalized;
    }

    private static string RequireText(
        string? value,
        string field,
        int maximumLength)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > maximumLength
            || value.Any(char.IsControl))
        {
            throw new InvalidDataException(
                $"{field} 必须非空、不超过 {maximumLength} 字符且不含控制字符。");
        }

        return value;
    }

    private static bool IsHiddenOrTemporary(string path)
    {
        string name = Path.GetFileName(path);
        return name.StartsWith(".", StringComparison.Ordinal)
            || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
            || (File.GetAttributes(path) &
                (FileAttributes.Hidden | FileAttributes.System)) != 0;
    }

    private sealed class MapVariantFileDto
    {
        [JsonPropertyName("schemaVersion")]
        public string? SchemaVersion { get; set; }

        [JsonPropertyName("variantId")]
        public string? VariantId { get; set; }

        [JsonPropertyName("variantName")]
        public string? VariantName { get; set; }

        [JsonPropertyName("description")]
        public string? Description { get; set; }

        [JsonPropertyName("mapFamilyId")]
        public string? MapFamilyId { get; set; }

        [JsonPropertyName("mapFamilyName")]
        public string? MapFamilyName { get; set; }

        [JsonPropertyName("mapVariantLabel")]
        public string? MapVariantLabel { get; set; }

        [JsonPropertyName("mapVariantNumber")]
        public int? MapVariantNumber { get; set; }

        [JsonPropertyName("sourceVariantId")]
        public string? SourceVariantId { get; set; }

        [JsonPropertyName("lanes")]
        public List<MapVariantLaneDto>? Lanes { get; set; }

        [JsonPropertyName("map")]
        public MapFileDto? Map { get; set; }
    }

    private sealed class MapVariantLaneDto
    {
        [JsonPropertyName("startRow")]
        public int StartRow { get; set; }

        [JsonPropertyName("startColumn")]
        public int StartColumn { get; set; }

        [JsonPropertyName("rowCount")]
        public int RowCount { get; set; }

        [JsonPropertyName("columnCount")]
        public int ColumnCount { get; set; }
    }
}
