using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AetherFrame;

/// <summary>A portable sequence of named tests. Each range gets its own lead-in.</summary>
internal sealed record RegressionSuite(RegressionSuite.Case[] Cases, Dictionary<string, CameraPose>? Cameras = null)
{
    internal sealed record Case(string Name, string Motion, [property: JsonRequired] int First, [property: JsonRequired] int Last, string[] Views, string? Pose = null);
    internal static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static readonly string Example = """
        {
          "Cases": [
            { "Name": "Seated hem", "Motion": "On the ground", "First": 0, "Last": 2, "Views": ["270 chest", "320 chest"] },
            { "Name": "Running hem", "Motion": "Run", "First": 11, "Last": 15, "Views": ["front hips", "320 hips"] },
            { "Name": "Sprint hem", "Motion": "Sprint", "First": 17, "Last": 19, "Views": ["front hips", "320 hips"] },
            { "Name": "Right shoulder", "Motion": "Sprint", "First": 10, "Last": 15, "Views": ["front chest"] },
            { "Name": "Left shoulder", "Motion": "Sprint", "First": 0, "Last": 4, "Views": ["345 chest"] }
          ]
        }
        """;

    public static RegressionSuite Parse(string json)
    {
        var suite = JsonSerializer.Deserialize<RegressionSuite>(json, Options);
        if (suite?.Cases is not { Length: > 0 }) throw new InvalidDataException("A regression suite needs at least one case.");
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (var test in suite.Cases)
        {
            if (test == null || string.IsNullOrWhiteSpace(test.Name) || !names.Add(test.Name) || string.IsNullOrWhiteSpace(test.Motion))
                throw new InvalidDataException("Give each case a unique name and an animation.");
            if (test.First < 0 || test.Last < test.First || test.Last == int.MaxValue)
                throw new InvalidDataException($"Check the frame range for {test.Name}.");
            if (test.Views is not { Length: > 0 } || test.Views.Any(string.IsNullOrWhiteSpace) ||
                test.Views.Distinct(StringComparer.OrdinalIgnoreCase).Count() != test.Views.Length)
                throw new InvalidDataException($"Give {test.Name} one or more distinct views.");
            if (test.Views.Any(v => !v.StartsWith('@') && ViewWords.SeparateHeading(v).Heading != null))
                throw new InvalidDataException($"A regression case needs a fixed camera angle. Leave out with chest and with hips in {test.Name}.");
        }
        return suite;
    }

    public static int Repeats(string value) =>
        int.TryParse(value, out int n) && n is >= 1 and <= 10 ? n : throw new ArgumentException("Choose 1 to 10 repeats.");
}
