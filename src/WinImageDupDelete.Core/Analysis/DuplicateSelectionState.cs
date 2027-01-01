namespace WinImageDupDelete.Core.Analysis;

public enum SelectionGroupKind
{
    Exact,
    Similar
}

public sealed record BlockingSelectionGroup(SelectionGroupKind Kind, int GroupNumber);

/// <summary>Tracks selected files across all exact and similar groups without depending on the UI.</summary>
/// <remarks>
/// Paths are compared using <see cref="StringComparer.OrdinalIgnoreCase"/>. The input is
/// snapshotted at construction; each group must contain at least two distinct, nonempty paths.
/// </remarks>
public sealed class DuplicateSelectionState
{
    private readonly HashSet<string> _knownPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<DuplicateFile> _filesInOrder = [];
    private readonly Dictionary<string, List<SelectionGroup>> _groupsByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _selectedPaths = new(StringComparer.OrdinalIgnoreCase);

    /// <exception cref="ArgumentNullException">A group collection is null.</exception>
    /// <exception cref="ArgumentException">A group or its files are invalid.</exception>
    public DuplicateSelectionState(
        IEnumerable<DuplicateGroup> duplicateGroups,
        IEnumerable<SimilarImageGroup> similarGroups)
    {
        ArgumentNullException.ThrowIfNull(duplicateGroups);
        ArgumentNullException.ThrowIfNull(similarGroups);

        var groupNumber = 0;
        foreach (var group in duplicateGroups)
        {
            groupNumber++;
            if (group?.Files is null)
            {
                throw new ArgumentException("Groups and their file collections must not be null.", nameof(duplicateGroups));
            }

            AddGroup(group.Files, nameof(duplicateGroups), new BlockingSelectionGroup(SelectionGroupKind.Exact, groupNumber));
        }

        groupNumber = 0;
        foreach (var group in similarGroups)
        {
            groupNumber++;
            if (group?.Files is null || group.Files.Any(match => match is null))
            {
                throw new ArgumentException("Groups and their matches must not be null.", nameof(similarGroups));
            }

            AddGroup(group.Files.Select(match => match.File), nameof(similarGroups), new BlockingSelectionGroup(SelectionGroupKind.Similar, groupNumber));
        }
    }

    /// <summary>Returns whether a known path is selected; unknown or empty paths return false.</summary>
    /// <exception cref="ArgumentNullException">The path is null.</exception>
    public bool IsSelected(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return _selectedPaths.Contains(path);
    }

    /// <summary>
    /// Toggles a known path. Returns false without changing the state for an unknown path or
    /// when selecting it would leave any group with no unselected file. Deselection always succeeds.
    /// </summary>
    /// <exception cref="ArgumentNullException">The path is null.</exception>
    public bool TryToggleSelection(string path) => TryToggleSelection(path, out _);

    public bool TryToggleSelection(string path, out IReadOnlyList<BlockingSelectionGroup> blockingGroups)
    {
        ArgumentNullException.ThrowIfNull(path);
        blockingGroups = [];
        if (!_groupsByPath.TryGetValue(path, out var groups))
        {
            return false;
        }

        if (_selectedPaths.Remove(path))
        {
            foreach (var group in groups)
            {
                group.SelectedCount--;
            }
            return true;
        }

        var blocked = groups.Where(group => !DuplicateSelectionPolicy.LeavesAtLeastOneFile(
                group.Paths.Length, group.SelectedCount + 1))
            .Select(group => group.Reference)
            .ToArray();
        if (blocked.Length > 0)
        {
            blockingGroups = blocked;
            return false;
        }

        _selectedPaths.Add(path);
        foreach (var group in groups)
        {
            group.SelectedCount++;
        }
        return true;
    }

    /// <summary>
    /// Returns a snapshot of selected files, once per path, in first-seen order. When metadata
    /// differs for the same path, the first occurrence supplied to the constructor is returned.
    /// </summary>
    public IReadOnlyList<DuplicateFile> GetSelectedFiles()
    {
        return _filesInOrder.Where(file => _selectedPaths.Contains(file.Path)).ToArray();
    }

    private void AddGroup(IEnumerable<DuplicateFile> files, string parameterName, BlockingSelectionGroup reference)
    {
        var uniquePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var uniqueFiles = new List<DuplicateFile>();
        foreach (var file in files)
        {
            if (file is null || string.IsNullOrWhiteSpace(file.Path))
            {
                throw new ArgumentException("Files must have nonempty paths.", parameterName);
            }

            if (uniquePaths.Add(file.Path))
            {
                uniqueFiles.Add(file);
            }
        }

        if (uniqueFiles.Count < 2)
        {
            throw new ArgumentException("Each group must contain at least two distinct paths.", parameterName);
        }

        var paths = uniqueFiles.Select(file => file.Path).ToArray();
        var selectionGroup = new SelectionGroup(paths, reference);
        foreach (var file in uniqueFiles)
        {
            if (_knownPaths.Add(file.Path))
            {
                _filesInOrder.Add(file);
            }
            if (!_groupsByPath.TryGetValue(file.Path, out var groups))
            {
                groups = [];
                _groupsByPath.Add(file.Path, groups);
            }

            groups.Add(selectionGroup);
        }
    }

    private sealed class SelectionGroup(string[] paths, BlockingSelectionGroup reference)
    {
        public string[] Paths { get; } = paths;
        public BlockingSelectionGroup Reference { get; } = reference;
        public int SelectedCount { get; set; }
    }
}
