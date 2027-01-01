using WinImageDupDelete.Core.Analysis;

namespace WinImageDupDelete.Tests;

public sealed class AutomaticSelectionPlannerTests
{
    private static readonly DateTimeOffset Date = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(AutoSelectionCriterion.Resolution, "B")]
    [InlineData(AutoSelectionCriterion.FileSize, "A")]
    [InlineData(AutoSelectionCriterion.LastModified, "A")]
    [InlineData(AutoSelectionCriterion.FolderDepth, "A")]
    public void PrimaryCriterionDeterminesWhichFileIsKept(AutoSelectionCriterion criterion, string selected)
    {
        var metadata = Metadata(M("A", 200, 1, 0, 3), M("B", 100, 2, 1, 1));
        var plan = Plan([Exact("A", "B")], [], metadata, criterion);

        Assert.Equal(selected, Assert.Single(plan.SelectionState.GetSelectedFiles()).Path);
        Assert.Equal(1, plan.AddedCount);
        Assert.Equal(0, plan.SkippedGroupCount);
    }

    [Theory]
    [InlineData(AutoSelectionCriterion.Resolution, true, "B")]
    [InlineData(AutoSelectionCriterion.Resolution, false, "A")]
    [InlineData(AutoSelectionCriterion.FileSize, true, "B")]
    [InlineData(AutoSelectionCriterion.FileSize, false, "A")]
    [InlineData(AutoSelectionCriterion.LastModified, true, "B")]
    [InlineData(AutoSelectionCriterion.LastModified, false, "A")]
    [InlineData(AutoSelectionCriterion.FolderDepth, true, "B")]
    [InlineData(AutoSelectionCriterion.FolderDepth, false, "A")]
    public void OrderedPreferenceSupportsBothDirections(AutoSelectionCriterion criterion, bool preferHigher, string selected)
    {
        var metadata = Metadata(M("A", 200, 200, 2, 2), M("B", 100, 100, 1, 1));
        var plan = AutomaticSelectionPlanner.Create([Exact("A", "B")], [], [], metadata,
            [new AutoSelectionPreference(criterion, preferHigher)]);
        Assert.Equal(selected, Assert.Single(plan.SelectionState.GetSelectedFiles()).Path);
    }

    [Fact]
    public void NewestThenLowestResolutionUsesExactlyThosePriorities()
    {
        var preferences = new[]
        {
            new AutoSelectionPreference(AutoSelectionCriterion.LastModified, true),
            new AutoSelectionPreference(AutoSelectionCriterion.Resolution, false)
        };
        var plan = AutomaticSelectionPlanner.Create([Exact("A", "B", "C", "D")], [], [],
            Metadata(M("A", 50, 1, 2), M("B", 100, 500, 3), M("C", 10, 2, 3), M("D", 10, 999, 3)), preferences);

        Assert.Equal(new[] { "A", "B", "D" }, plan.SelectionState.GetSelectedFiles().Select(file => file.Path));
        Assert.False(plan.SelectionState.IsSelected("C"));
    }

    [Fact]
    public void ReorderingPreferencesChangesKeptFileAndOmittedCriteriaDoNotBreakTies()
    {
        var metadata = Metadata(M("A", 100, 500, 0), M("B", 50, 1, 1));
        var newestFirst = new[] { new AutoSelectionPreference(AutoSelectionCriterion.LastModified, true), new AutoSelectionPreference(AutoSelectionCriterion.Resolution, true) };
        var resolutionFirst = newestFirst.Reverse().ToArray();
        Assert.Equal("A", Assert.Single(AutomaticSelectionPlanner.Create([Exact("A", "B")], [], [], metadata, newestFirst).SelectionState.GetSelectedFiles()).Path);
        Assert.Equal("B", Assert.Single(AutomaticSelectionPlanner.Create([Exact("A", "B")], [], [], metadata, resolutionFirst).SelectionState.GetSelectedFiles()).Path);

        var sameDate = Metadata(M("A", 1, 1, 0), M("B", 100, 100, 0));
        Assert.Equal("B", Assert.Single(AutomaticSelectionPlanner.Create([Exact("A", "B")], [], [], sameDate,
            [new AutoSelectionPreference(AutoSelectionCriterion.LastModified, true)]).SelectionState.GetSelectedFiles()).Path);
    }

    [Fact]
    public void OrderedPreferencesPreserveExistingSelectionsAndOverlappingGroups()
    {
        var exact = new[] { Exact("A", "B", "C") };
        var similar = new[] { Similar("B", "D"), Similar("C", "D") };
        var plan = AutomaticSelectionPlanner.Create(exact, similar, [File("A")],
            Metadata(M("A", 10), M("B", 20), M("C", 30), M("D", 40)),
            [new AutoSelectionPreference(AutoSelectionCriterion.Resolution, false)]);
        Assert.True(plan.SelectionState.IsSelected("A"));
        Assert.All(exact, group => Assert.Contains(group.Files, file => !plan.SelectionState.IsSelected(file.Path)));
        Assert.All(similar, group => Assert.Contains(group.Files, match => !plan.SelectionState.IsSelected(match.File.Path)));
    }

    [Fact]
    public void RejectsEmptyDuplicateAndInvalidOrderedPreferences()
    {
        var data = Metadata();
        Assert.Throws<ArgumentNullException>(() => AutomaticSelectionPlanner.Create([], [], [], data, (IReadOnlyList<AutoSelectionPreference>)null!));
        Assert.Throws<ArgumentException>(() => AutomaticSelectionPlanner.Create([], [], [], data, Array.Empty<AutoSelectionPreference>()));
        Assert.Throws<ArgumentException>(() => AutomaticSelectionPlanner.Create([], [], [], data,
            [new(AutoSelectionCriterion.Resolution, true), new(AutoSelectionCriterion.Resolution, false)]));
        Assert.Throws<ArgumentException>(() => AutomaticSelectionPlanner.Create([], [], [], data, [new((AutoSelectionCriterion)999, true)]));
        Assert.Throws<ArgumentException>(() => AutomaticSelectionPlanner.Create([], [], [], data, [null!]));
    }

    [Fact]
    public void TiesUseResolutionThenSizeThenDateThenDepthThenPath()
    {
        var metadata = Metadata(
            M("A", 101, 1, 0, 9), M("B", 100, 100, 9, 0),
            M("C", 100, 101, 0, 9), M("D", 100, 100, 9, 9),
            M("E", 100, 100, 8, 0), M("F", 100, 100, 8, 1),
            M("g", 100, 100, 8, 1), M("H", 100, 100, 8, 1));
        var groups = new[] { Exact("A", "B"), Exact("C", "D"), Exact("D", "E"), Exact("E", "F"), Exact("F", "g"), Exact("g", "H") };
        var plan = Plan(groups, [], metadata, AutoSelectionCriterion.FolderDepth);
        // Separately check each fallback key without overlap constraints.
        AssertKept(M("A", 101, 1, 0, 2), M("B", 100, 100, 9, 2), AutoSelectionCriterion.FolderDepth, "A");
        AssertKept(M("A", 100, 101, 0, 2), M("B", 100, 100, 9, 2), AutoSelectionCriterion.FolderDepth, "A");
        AssertKept(M("A", 100, 100, 9, 2), M("B", 100, 100, 8, 2), AutoSelectionCriterion.FolderDepth, "A");
        AssertKept(M("A", 100, 100, 8, 1), M("B", 100, 100, 8, 2), AutoSelectionCriterion.Resolution, "A");
        AssertKept(M("a"), M("B"), AutoSelectionCriterion.Resolution, "a");
        Assert.All(groups, group => Assert.Contains(group.Files, file => !plan.SelectionState.IsSelected(file.Path)));
    }

    [Fact]
    public void PrimaryCriterionPrecedesHigherPriorityFallbackAndTiesSkipPrimary()
    {
        AssertKept(M("A", 100, 1, 0, 1), M("B", 1, 2, 0, 1), AutoSelectionCriterion.FileSize, "B");
        AssertKept(M("A", 2, 1, 0, 1), M("B", 1, 100, 0, 1), AutoSelectionCriterion.LastModified, "A");
    }

    [Fact]
    public void OverlappingExactAndSimilarGroupsStaySafeAndExistingSelectionsArePreserved()
    {
        var exact = new[] { Exact("A", "B", "C"), Exact("c", "E") };
        var similar = new[] { Similar("a", "D"), Similar("b", "d") };
        var plan = AutomaticSelectionPlanner.Create(exact, similar, [File("a")],
            Metadata(M("A", 20), M("B", 5), M("C", 10), M("D", 1), M("E", 30)), AutoSelectionCriterion.Resolution);

        Assert.True(plan.SelectionState.IsSelected("A"));
        Assert.Equal(2, plan.AddedCount);
        Assert.Equal(new[] { "A", "B", "E" }, plan.SelectionState.GetSelectedFiles().Select(file => file.Path));
        Assert.All(exact, group => Assert.Contains(group.Files, file => !plan.SelectionState.IsSelected(file.Path)));
        Assert.All(similar, group => Assert.Contains(group.Files, match => !plan.SelectionState.IsSelected(match.File.Path)));
    }

    [Fact]
    public void MissingMetadataProtectsEveryGroupMemberAcrossOverlapsButNotIndependentGroups()
    {
        var plan = AutomaticSelectionPlanner.Create(
            [Exact("A", "B"), Exact("b", "C"), Exact("X", "Y")],
            [Similar("C", "D")], [File("a")],
            Metadata(M("A"), M("B", 1), M("C", 2), M("X", 1), M("Y", 2)), AutoSelectionCriterion.Resolution);

        Assert.Equal(1, plan.SkippedGroupCount);
        Assert.Equal(1, plan.AddedCount);
        Assert.True(plan.SelectionState.IsSelected("A"));
        Assert.False(plan.SelectionState.IsSelected("B"));
        Assert.False(plan.SelectionState.IsSelected("C"));
        Assert.False(plan.SelectionState.IsSelected("D"));
        Assert.True(plan.SelectionState.IsSelected("X"));
        Assert.False(plan.SelectionState.IsSelected("Y"));
    }

    [Fact]
    public void MissingExactGroupProtectsSharedPathEvenIfOtherGroupIsComplete()
    {
        var plan = Plan([Exact("A", "B"), Exact("a", "C"), Exact("X", "Y")], [],
            Metadata(M("A", 1), M("C", 3), M("X", 1), M("Y", 2)));
        Assert.Equal(1, plan.SkippedGroupCount);
        Assert.False(plan.SelectionState.IsSelected("A"));
        Assert.False(plan.SelectionState.IsSelected("B"));
        Assert.True(plan.SelectionState.IsSelected("C"));
        Assert.True(plan.SelectionState.IsSelected("X"));
        Assert.Equal(2, plan.AddedCount);
    }

    [Fact]
    public void MissingGroupsAreCountedIndividuallyIncludingSimilarGroups()
    {
        var plan = Plan([Exact("A", "B")], [Similar("a", "C")], Metadata(M("A")));
        Assert.Equal(2, plan.SkippedGroupCount);
        Assert.Equal(0, plan.AddedCount);
        Assert.Empty(plan.SelectionState.GetSelectedFiles());
    }

    [Fact]
    public void ResultIsDeterministicAcrossInputOrdersAndPathCases()
    {
        var metadata = Metadata(M("a", 1), M("B", 1), M("C", 1), M("D", 1));
        var first = Plan([Exact("A", "B", "C")], [Similar("B", "D")], metadata);
        var second = Plan([Exact("c", "b", "a")], [Similar("d", "b")], metadata.Reverse().ToDictionary(pair => pair.Key, pair => pair.Value));
        var firstPaths = first.SelectionState.GetSelectedFiles().Select(file => file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var secondPaths = second.SelectionState.GetSelectedFiles().Select(file => file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.True(firstPaths.SetEquals(secondPaths));
        Assert.Equal(new[] { "A", "C", "D" }, firstPaths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase));
        Assert.Equal(first.AddedCount, second.AddedCount);
    }

    [Fact]
    public void EmptyInputsReturnAnEmptyPlan()
    {
        var plan = Plan([], [], Metadata());
        Assert.Equal(0, plan.AddedCount);
        Assert.Equal(0, plan.SkippedGroupCount);
        Assert.Empty(plan.SelectionState.GetSelectedFiles());
    }

    [Fact]
    public void RejectsNullInputsInvalidCriterionAndInvalidGroups()
    {
        var data = Metadata();
        Assert.Throws<ArgumentNullException>(() => AutomaticSelectionPlanner.Create(null!, [], [], data, AutoSelectionCriterion.Resolution));
        Assert.Throws<ArgumentNullException>(() => AutomaticSelectionPlanner.Create([], null!, [], data, AutoSelectionCriterion.Resolution));
        Assert.Throws<ArgumentNullException>(() => AutomaticSelectionPlanner.Create([], [], null!, data, AutoSelectionCriterion.Resolution));
        Assert.Throws<ArgumentNullException>(() => AutomaticSelectionPlanner.Create([], [], [], null!, AutoSelectionCriterion.Resolution));
        Assert.Throws<ArgumentOutOfRangeException>(() => Plan([], [], data, (AutoSelectionCriterion)999));
        Assert.Throws<ArgumentException>(() => Plan([Exact("A", "a")], [], data));
    }

    [Fact]
    public void RejectsInvalidExistingSelections()
    {
        var groups = new[] { Exact("A", "B") };
        var data = Metadata(M("A"), M("B"));
        Assert.Throws<ArgumentException>(() => AutomaticSelectionPlanner.Create(groups, [], [File("unknown")], data, AutoSelectionCriterion.Resolution));
        Assert.Throws<ArgumentException>(() => AutomaticSelectionPlanner.Create(groups, [], [File("A"), File("B")], data, AutoSelectionCriterion.Resolution));
        Assert.Throws<ArgumentException>(() => AutomaticSelectionPlanner.Create(groups, [], [File("A"), File("a")], data, AutoSelectionCriterion.Resolution));
        Assert.Throws<ArgumentException>(() => AutomaticSelectionPlanner.Create(groups, [], [null!], data, AutoSelectionCriterion.Resolution));
        Assert.Throws<ArgumentException>(() => AutomaticSelectionPlanner.Create(groups, [], [File(" ")], data, AutoSelectionCriterion.Resolution));
    }

    [Fact]
    public void RejectsInvalidOrAmbiguousMetadataEvenIfNotUsedByAGroup()
    {
        foreach (var item in new[] { M("A", 0), M("A", -1), M("A") with { SizeBytes = -1 },
                     M("A") with { RelativeFolderDepth = -1 }, M("A") with { LastModifiedUtc = default },
                     M("A") with { LastModifiedUtc = Date.ToOffset(TimeSpan.FromHours(1)) }, M(" ") })
        {
            var data = new Dictionary<string, AutoSelectionMetadata> { [item.Path] = item };
            Assert.Throws<ArgumentException>(() => Plan([], [], data));
        }
        Assert.Throws<ArgumentException>(() => Plan([], [], new Dictionary<string, AutoSelectionMetadata> { ["A"] = M("B") }));
        Assert.Throws<ArgumentException>(() => Plan([], [], new Dictionary<string, AutoSelectionMetadata> { ["A"] = null! }));
        Assert.Throws<ArgumentException>(() => Plan([], [], new Dictionary<string, AutoSelectionMetadata> { ["A"] = M("A"), ["a"] = M("a") }));
    }

    [Fact]
    public void MetadataLookupAndExistingSelectionsIgnoreCase()
    {
        var plan = AutomaticSelectionPlanner.Create([Exact("A", "B", "C")], [], [File("a")],
            new Dictionary<string, AutoSelectionMetadata> { ["a"] = M("A", 1), ["b"] = M("B", 2), ["c"] = M("C", 3) }, AutoSelectionCriterion.Resolution);
        Assert.Equal(1, plan.AddedCount);
        Assert.True(plan.SelectionState.IsSelected("a"));
        Assert.True(plan.SelectionState.IsSelected("b"));
        Assert.False(plan.SelectionState.IsSelected("c"));
    }

    [Fact]
    public void CancellationIsCheckedBeforeAndDuringProcessing()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => AutomaticSelectionPlanner.Create([], [], [], Metadata(), AutoSelectionCriterion.Resolution, cts.Token));
        using var during = new CancellationTokenSource();
        var existing = new CancelOnEnumerationCollection(during, File("A"));
        Assert.Throws<OperationCanceledException>(() => AutomaticSelectionPlanner.Create([Exact("A", "B")], [], existing,
            Metadata(M("A"), M("B")), AutoSelectionCriterion.Resolution, during.Token));
    }

    private static void AssertKept(AutoSelectionMetadata a, AutoSelectionMetadata b, AutoSelectionCriterion criterion, string kept)
    {
        var plan = Plan([Exact(a.Path, b.Path)], [], Metadata(a, b), criterion);
        Assert.False(plan.SelectionState.IsSelected(kept));
        Assert.Single(plan.SelectionState.GetSelectedFiles());
    }

    private static AutoSelectionPlan Plan(IReadOnlyList<DuplicateGroup> exact, IReadOnlyList<SimilarImageGroup> similar,
        IReadOnlyDictionary<string, AutoSelectionMetadata> metadata, AutoSelectionCriterion criterion = AutoSelectionCriterion.Resolution) =>
        AutomaticSelectionPlanner.Create(exact, similar, [], metadata, criterion);

    private static AutoSelectionMetadata M(string path, long pixels = 100, long size = 100, int days = 0, int depth = 1) =>
        new(path, pixels, size, Date.AddDays(days), depth);
    private static Dictionary<string, AutoSelectionMetadata> Metadata(params AutoSelectionMetadata[] items) =>
        items.ToDictionary(item => item.Path, StringComparer.OrdinalIgnoreCase);
    private static DuplicateFile File(string path) => new(path, 1, "hash");
    private static DuplicateGroup Exact(params string[] paths) => new("hash", 1, paths.Select(File).ToArray());
    private static SimilarImageGroup Similar(params string[] paths) => new(0, paths.Select(path => new SimilarImageMatch(File(path), 90)).ToArray());

    private sealed class CancelOnEnumerationCollection(CancellationTokenSource source, DuplicateFile file) : IReadOnlyCollection<DuplicateFile>
    {
        public int Count => 1;
        public IEnumerator<DuplicateFile> GetEnumerator()
        {
            source.Cancel();
            yield return file;
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
