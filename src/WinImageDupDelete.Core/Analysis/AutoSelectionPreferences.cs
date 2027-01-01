namespace WinImageDupDelete.Core.Analysis;

public sealed record AutoSelectionPreference(AutoSelectionCriterion Criterion, bool PreferHigher);

public static class AutoSelectionPreferences
{
    public static AutoSelectionPreference[] Default() =>
    [
        new(AutoSelectionCriterion.Resolution, true),
        new(AutoSelectionCriterion.FileSize, true),
        new(AutoSelectionCriterion.LastModified, true),
        new(AutoSelectionCriterion.FolderDepth, false)
    ];

    public static void Validate(IReadOnlyList<AutoSelectionPreference> preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        if (preferences.Count is < 1 or > 4)
        {
            throw new ArgumentException("Specify between one and four preferences.", nameof(preferences));
        }
        var criteria = new HashSet<AutoSelectionCriterion>();
        foreach (var preference in preferences)
        {
            if (preference is null || !Enum.IsDefined(preference.Criterion) || !criteria.Add(preference.Criterion))
            {
                throw new ArgumentException("Each preference must use a distinct, valid criterion.", nameof(preferences));
            }
        }
    }

    public static string Serialize(IReadOnlyList<AutoSelectionPreference> preferences)
    {
        Validate(preferences);
        return string.Join(';', preferences.Select(preference =>
            $"{preference.Criterion}:{(preference.PreferHigher ? "High" : "Low")}"));
    }

    public static AutoSelectionPreference[] Parse(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var parts = value.Split(';');
        if (parts.Length is < 1 or > 4)
        {
            throw new ArgumentException("Invalid preference count.", nameof(value));
        }
        var result = new List<AutoSelectionPreference>(parts.Length);
        foreach (var part in parts)
        {
            var fields = part.Split(':');
            if (fields.Length != 2 || !Enum.TryParse<AutoSelectionCriterion>(fields[0], out var criterion) ||
                !Enum.IsDefined(criterion) || !string.Equals(criterion.ToString(), fields[0], StringComparison.Ordinal) ||
                (fields[1] != "High" && fields[1] != "Low"))
            {
                throw new ArgumentException("Invalid preference encoding.", nameof(value));
            }
            result.Add(new AutoSelectionPreference(criterion, fields[1] == "High"));
        }
        var preferences = result.ToArray();
        Validate(preferences);
        return preferences;
    }
}
