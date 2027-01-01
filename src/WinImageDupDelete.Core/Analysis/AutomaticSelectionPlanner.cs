namespace WinImageDupDelete.Core.Analysis;

public enum AutoSelectionCriterion
{
    Resolution,
    FileSize,
    LastModified,
    FolderDepth
}

public sealed record AutoSelectionMetadata(
    string Path, long PixelCount, long SizeBytes, DateTimeOffset LastModifiedUtc, int RelativeFolderDepth);

public sealed record AutoSelectionPlan(DuplicateSelectionState SelectionState, int AddedCount, int SkippedGroupCount);

/// <summary>Plans safe selections without deleting files or changing existing selections.</summary>
public static class AutomaticSelectionPlanner
{
    /// <remarks>
    /// Metadata paths and keys must match ignoring case and be unique ignoring case. Pixel counts
    /// must be positive, sizes and depths nonnegative, and timestamps non-default and in UTC.
    /// Existing selections must be unique known paths that leave a file in every group.
    /// Candidates are processed globally from lowest quality to highest; this greedy order does
    /// not guarantee a maximum selection or a globally optimal set of retained files.
    /// </remarks>
    public static AutoSelectionPlan Create(
        IReadOnlyList<DuplicateGroup> exactGroups,
        IReadOnlyList<SimilarImageGroup> similarGroups,
        IReadOnlyCollection<DuplicateFile> existingSelections,
        IReadOnlyDictionary<string, AutoSelectionMetadata> metadata,
        AutoSelectionCriterion primaryCriterion,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(primaryCriterion))
        {
            throw new ArgumentOutOfRangeException(nameof(primaryCriterion));
        }
        var defaults = AutoSelectionPreferences.Default();
        var preferences = defaults.Where(preference => preference.Criterion == primaryCriterion)
            .Concat(defaults.Where(preference => preference.Criterion != primaryCriterion)).ToArray();
        return Create(exactGroups, similarGroups, existingSelections, metadata, preferences, cancellationToken);
    }

    public static AutoSelectionPlan Create(
        IReadOnlyList<DuplicateGroup> exactGroups,
        IReadOnlyList<SimilarImageGroup> similarGroups,
        IReadOnlyCollection<DuplicateFile> existingSelections,
        IReadOnlyDictionary<string, AutoSelectionMetadata> metadata,
        IReadOnlyList<AutoSelectionPreference> preferences,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exactGroups);
        ArgumentNullException.ThrowIfNull(similarGroups);
        ArgumentNullException.ThrowIfNull(existingSelections);
        ArgumentNullException.ThrowIfNull(metadata);
        AutoSelectionPreferences.Validate(preferences);
        var orderedPreferences = preferences.ToArray();
        cancellationToken.ThrowIfCancellationRequested();

        var state = new DuplicateSelectionState(exactGroups, similarGroups);
        var metadataByPath = new Dictionary<string, AutoSelectionMetadata>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in metadata)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(key) || value is null || string.IsNullOrWhiteSpace(value.Path)
                || !StringComparer.OrdinalIgnoreCase.Equals(key, value.Path)
                || value.PixelCount <= 0 || value.SizeBytes < 0 || value.RelativeFolderDepth < 0
                || value.LastModifiedUtc == default || value.LastModifiedUtc.Offset != TimeSpan.Zero
                || !metadataByPath.TryAdd(key, value))
            {
                throw new ArgumentException("Metadata must have unique matching paths and valid values.", nameof(metadata));
            }
        }

        var selectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in existingSelections)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (file is null || string.IsNullOrWhiteSpace(file.Path) || !selectedPaths.Add(file.Path)
                || !state.TryToggleSelection(file.Path))
            {
                throw new ArgumentException("Existing selections must be unique, known and safe.", nameof(existingSelections));
            }
        }

        var protectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidatePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skippedGroups = 0;
        void CollectGroup(IEnumerable<string> paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var groupPaths = paths.ToArray();
            var missing = false;
            foreach (var path in groupPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                candidatePaths.Add(path);
                missing |= !metadataByPath.ContainsKey(path);
            }
            if (missing)
            {
                skippedGroups++;
                protectedPaths.UnionWith(groupPaths);
            }
        }

        foreach (var group in exactGroups)
        {
            CollectGroup(group.Files.Select(file => file.Path));
        }
        foreach (var group in similarGroups)
        {
            CollectGroup(group.Files.Select(match => match.File.Path));
        }

        var candidates = new List<AutoSelectionMetadata>();
        foreach (var path in candidatePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!protectedPaths.Contains(path) && !state.IsSelected(path))
            {
                candidates.Add(metadataByPath[path]);
            }
        }
        candidates.Sort((left, right) => CompareQuality(left, right, orderedPreferences));
        cancellationToken.ThrowIfCancellationRequested();

        var added = 0;
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (state.TryToggleSelection(candidate.Path))
            {
                added++;
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return new AutoSelectionPlan(state, added, skippedGroups);
    }

    private static int CompareQuality(AutoSelectionMetadata left, AutoSelectionMetadata right, IReadOnlyList<AutoSelectionPreference> preferences)
    {
        foreach (var preference in preferences)
        {
            var comparison = CompareCriterion(left, right, preference.Criterion);
            if (comparison != 0)
            {
                return preference.PreferHigher ? comparison : comparison < 0 ? 1 : -1;
            }
        }

        // A lexicographically smaller path is higher quality and must be processed later.
        var result = StringComparer.OrdinalIgnoreCase.Compare(right.Path, left.Path);
        return result != 0 ? result : StringComparer.Ordinal.Compare(right.Path, left.Path);
    }

    private static int CompareCriterion(AutoSelectionMetadata left, AutoSelectionMetadata right, AutoSelectionCriterion criterion) =>
        criterion switch
        {
            AutoSelectionCriterion.Resolution => left.PixelCount.CompareTo(right.PixelCount),
            AutoSelectionCriterion.FileSize => left.SizeBytes.CompareTo(right.SizeBytes),
            AutoSelectionCriterion.LastModified => left.LastModifiedUtc.CompareTo(right.LastModifiedUtc),
            AutoSelectionCriterion.FolderDepth => left.RelativeFolderDepth.CompareTo(right.RelativeFolderDepth),
            _ => throw new ArgumentOutOfRangeException(nameof(criterion))
        };
}
