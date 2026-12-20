using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scm4108.BookingService.Configuration;

public sealed class AssignmentConfig
{
    [JsonPropertyName("studentIdLastFour")]
    public string StudentIdLastFour { get; init; } = string.Empty;

    [JsonPropertyName("assignmentNumber")]
    public int AssignmentNumber { get; init; }

    [JsonPropertyName("project")]
    public string Project { get; init; } = string.Empty;

    [JsonPropertyName("serviceA")]
    public string ServiceA { get; init; } = string.Empty;

    [JsonPropertyName("serviceB")]
    public string ServiceB { get; init; } = string.Empty;

    [JsonPropertyName("namespace")]
    public string Namespace { get; init; } = string.Empty;

    [JsonPropertyName("businessRule")]
    public BusinessRuleConfig BusinessRule { get; init; } = new();

    [JsonPropertyName("resources")]
    public List<ResourceConfig> Resources { get; init; } = new();

    public bool HasResource(string resourceId) =>
        Resources.Any(r => string.Equals(r.ResourceId, resourceId, StringComparison.Ordinal));

    public static AssignmentConfig Load(string? explicitPath = null)
    {
        var path = ResolvePath(explicitPath);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"assignment-config.json was not found at '{path}'.", path);
        }

        var json = File.ReadAllText(path);
        var config = JsonSerializer.Deserialize<AssignmentConfig>(json)
            ?? throw new InvalidOperationException($"Failed to deserialize assignment config from '{path}'.");

        config.Validate();
        return config;
    }

    public static string ResolvePath(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return explicitPath;
        }

        var envPath = Environment.GetEnvironmentVariable("ASSIGNMENT_CONFIG_PATH");
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            return envPath;
        }

        var baseDirPath = Path.Combine(AppContext.BaseDirectory, "assignment-config.json");
        if (File.Exists(baseDirPath))
        {
            return baseDirPath;
        }

        return Path.Combine(Directory.GetCurrentDirectory(), "assignment-config.json");
    }

    public void Validate()
    {
        if (AssignmentNumber <= 0)
        {
            throw new InvalidOperationException("assignmentNumber must be a positive integer.");
        }

        if (BusinessRule.MaxSeatsPerBooking <= 0)
        {
            throw new InvalidOperationException("businessRule.maxSeatsPerBooking must be at least 1.");
        }

        if (Resources.Count == 0)
        {
            throw new InvalidOperationException("At least one resource must be defined in assignment-config.json.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var resource in Resources)
        {
            if (string.IsNullOrWhiteSpace(resource.ResourceId))
            {
                throw new InvalidOperationException("Every resource must have a non-empty resourceId.");
            }

            if (!seen.Add(resource.ResourceId))
            {
                throw new InvalidOperationException($"Duplicate resourceId '{resource.ResourceId}' in assignment-config.json.");
            }

            if (resource.InitialCapacity <= 0)
            {
                throw new InvalidOperationException($"initialCapacity for '{resource.ResourceId}' must be positive.");
            }
        }
    }
}

public sealed class BusinessRuleConfig
{
    [JsonPropertyName("description")]
    public string Description { get; init; } = string.Empty;

    [JsonPropertyName("maxSeatsPerBooking")]
    public int MaxSeatsPerBooking { get; init; }
}

public sealed class ResourceConfig
{
    [JsonPropertyName("resourceId")]
    public string ResourceId { get; init; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("initialCapacity")]
    public int InitialCapacity { get; init; }
}
