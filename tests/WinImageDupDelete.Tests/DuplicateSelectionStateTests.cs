using WinImageDupDelete.Core.Analysis;

namespace WinImageDupDelete.Tests;

public sealed class DuplicateSelectionStateTests
{
    [Fact]
    public void ThreeSimilarFilesWithoutOverlappingGroups_AllowAnyTwo()
    {
        foreach (var first in new[] { "A", "B", "C" })
        {
            foreach (var second in new[] { "A", "B", "C" }.Where(path => path != first))
            {
                var state = CreateState([Exact("X", "Y")], [Similar("A", "B", "C")]);

                Assert.True(state.TryToggleSelection("X"));
                Assert.True(state.TryToggleSelection(first, out var firstBlocks));
                Assert.Empty(firstBlocks);
                Assert.True(state.TryToggleSelection(second, out var secondBlocks));
                Assert.Empty(secondBlocks);
                Assert.Equal(3, state.GetSelectedFiles().Count);
            }
        }
    }

    [Fact]
    public void TryToggleSelection_ReportsEveryBlockingGroupWithItsDisplayedNumber()
    {
        var state = CreateState(
            [Exact("X", "Y"), Exact("A", "B")],
            [Similar("A", "B"), Similar("A", "B", "C")]);
        Assert.True(state.TryToggleSelection("A"));

        Assert.False(state.TryToggleSelection("B", out var blocks));
        Assert.Equal(
            new[] { new BlockingSelectionGroup(SelectionGroupKind.Exact, 2), new BlockingSelectionGroup(SelectionGroupKind.Similar, 1) },
            blocks);
        Assert.False(state.IsSelected("B"));
        Assert.True(state.TryToggleSelection("A", out var deselectionBlocks));
        Assert.Empty(deselectionBlocks);
        Assert.True(state.TryToggleSelection("B", out var selectionBlocks));
        Assert.Empty(selectionBlocks);
        Assert.False(state.TryToggleSelection("unknown", out var unknownBlocks));
        Assert.Empty(unknownBlocks);
    }

    [Fact]
    public void StartsEmptyAndToggleSelectsAndDeselectsIgnoringPathCase()
    {
        var state = CreateState([Exact("A", "B")]);

        Assert.Empty(state.GetSelectedFiles());
        Assert.False(state.IsSelected("a"));
        Assert.True(state.TryToggleSelection("a"));
        Assert.True(state.IsSelected("A"));
        Assert.Equal("A", Assert.Single(state.GetSelectedFiles()).Path);
        Assert.True(state.TryToggleSelection("A"));
        Assert.False(state.IsSelected("a"));
        Assert.Empty(state.GetSelectedFiles());
    }

    [Fact]
    public void LargeGroupAndOverlapsRemainSafeAcrossSelectionAndDeselection()
    {
        var paths = Enumerable.Range(0, 10000).Select(index => $"file-{index}").ToArray();
        var state = CreateState([Exact(paths)], [Similar(paths[0], paths[1], "other")]);

        foreach (var path in paths.SkipLast(1))
        {
            Assert.True(state.TryToggleSelection(path));
        }
        Assert.False(state.TryToggleSelection(paths[^1]));
        Assert.False(state.TryToggleSelection("other"));
        Assert.True(state.TryToggleSelection(paths[0]));
        Assert.True(state.TryToggleSelection("other"));
        Assert.False(state.TryToggleSelection(paths[0]));
        Assert.True(state.TryToggleSelection(paths[^1]));
        Assert.Equal(10000, state.GetSelectedFiles().Count);
    }

    [Fact]
    public void SelectionAcrossGroups_ProtectsGroupsNotCurrentlyDisplayed()
    {
        var groups = Enumerable.Range(0, 6)
            .Select(index => Exact($"A{index}", $"B{index}"))
            .ToArray();
        var state = CreateState(groups, [Similar("A0", "A5")]);

        Assert.True(state.TryToggleSelection("A0"));
        Assert.True(state.IsSelected("A0"));
        Assert.False(state.TryToggleSelection("A5"));
        Assert.True(state.TryToggleSelection("B5"));
        Assert.False(state.TryToggleSelection("A5"));
        Assert.Equal(new[] { "A0", "B5" }, state.GetSelectedFiles().Select(file => file.Path));

        Assert.True(state.TryToggleSelection("A0"));
        Assert.True(state.IsSelected("B5"));
        Assert.False(state.TryToggleSelection("A5"));
    }

    [Fact]
    public void OverlappingExactAndSimilarGroupsShareStateAndProtectEveryGroup()
    {
        var state = CreateState(
            [Exact("A", "B", "C"), Exact("c", "E")],
            [Similar("a", "D"), Similar("b", "d")]);

        Assert.True(state.TryToggleSelection("A"));
        Assert.False(state.TryToggleSelection("d")); // Would empty the similar A-D group.
        Assert.True(state.TryToggleSelection("B"));
        Assert.False(state.TryToggleSelection("C")); // Would empty the exact A-B-C group.
        Assert.True(state.TryToggleSelection("E"));
        Assert.False(state.TryToggleSelection("c")); // Also belongs to the exact C-E group.
        Assert.Equal(new[] { "A", "B", "E" }, state.GetSelectedFiles().Select(file => file.Path));

        Assert.True(state.TryToggleSelection("a"));
        Assert.False(state.TryToggleSelection("D")); // B-D still protects D.
        Assert.True(state.TryToggleSelection("b"));
        Assert.True(state.TryToggleSelection("d"));
        Assert.True(state.IsSelected("D"));
    }

    [Fact]
    public void RepeatedPathsAndGroupsReturnEachSelectedFileOnceWithFirstMetadata()
    {
        var first = new DuplicateFile("A", 1, "first");
        var other = new DuplicateFile("a", 2, "other");
        var state = new DuplicateSelectionState(
            [new DuplicateGroup("hash", 1, [first, other, File("B")]), Exact("a", "C")],
            [new SimilarImageGroup(0, [new SimilarImageMatch(other, 90), new SimilarImageMatch(File("D"), 90)]), Similar("A", "D")]);

        Assert.True(state.TryToggleSelection("a"));
        Assert.Same(first, Assert.Single(state.GetSelectedFiles()));
        Assert.False(state.TryToggleSelection("b"));
        Assert.False(state.TryToggleSelection("C"));
        Assert.False(state.TryToggleSelection("d"));
    }

    [Fact]
    public void UnknownAndEmptyPathsAreNotSelectedAndCannotBeToggled()
    {
        var state = CreateState([Exact("A", "B")]);
        Assert.False(state.IsSelected("unknown"));
        Assert.False(state.IsSelected(""));
        Assert.False(state.TryToggleSelection("unknown"));
        Assert.False(state.TryToggleSelection(""));
        Assert.Throws<ArgumentNullException>(() => state.IsSelected(null!));
        Assert.Throws<ArgumentNullException>(() => state.TryToggleSelection(null!));
        Assert.Empty(state.GetSelectedFiles());
    }

    [Fact]
    public void EmptyCollectionsAreValidAndNullCollectionsAreRejected()
    {
        var state = CreateState([]);
        Assert.Empty(state.GetSelectedFiles());
        Assert.False(state.TryToggleSelection("A"));
        Assert.Throws<ArgumentNullException>(() => new DuplicateSelectionState(null!, []));
        Assert.Throws<ArgumentNullException>(() => new DuplicateSelectionState([], null!));
    }

    [Fact]
    public void InvalidGroupsAreRejectedIncludingGroupsWithOnlyOneDistinctPath()
    {
        Assert.Throws<ArgumentException>(() => CreateState([Exact()]));
        Assert.Throws<ArgumentException>(() => CreateState([Exact("A")]));
        Assert.Throws<ArgumentException>(() => CreateState([Exact("A", "a")]));
        Assert.Throws<ArgumentException>(() => CreateState([Exact("A", " ")]));
        Assert.Throws<ArgumentException>(() => CreateState([new DuplicateGroup("", 0, [null!, File("A")])]));
        Assert.Throws<ArgumentException>(() => CreateState([new DuplicateGroup("", 0, null!)]));
        Assert.Throws<ArgumentException>(() => CreateState([null!]));
        Assert.Throws<ArgumentException>(() => CreateState([], [Similar("A", "a")]));
        Assert.Throws<ArgumentException>(() => CreateState([], [new SimilarImageGroup(0, [null!, new SimilarImageMatch(File("A"), 90)])]));
        Assert.Throws<ArgumentException>(() => CreateState([], [new SimilarImageGroup(0, [new SimilarImageMatch(null!, 90), new SimilarImageMatch(File("A"), 90)])]));
        Assert.Throws<ArgumentException>(() => CreateState([], [new SimilarImageGroup(0, null!)]));
        Assert.Throws<ArgumentException>(() => CreateState([], [null!]));
    }

    [Fact]
    public void ConstructorAndSelectedResultsAreSnapshots()
    {
        var files = new List<DuplicateFile> { File("A"), File("B") };
        var groups = new List<DuplicateGroup> { new("", 0, files) };
        var state = CreateState(groups);
        files.Clear();
        groups.Clear();

        Assert.True(state.TryToggleSelection("A"));
        var snapshot = state.GetSelectedFiles();
        Assert.False(state.TryToggleSelection("B"));
        Assert.True(state.TryToggleSelection("a"));
        Assert.Equal("A", Assert.Single(snapshot).Path);
        Assert.Empty(state.GetSelectedFiles());
    }

    private static DuplicateSelectionState CreateState(
        IEnumerable<DuplicateGroup> exact,
        IEnumerable<SimilarImageGroup>? similar = null) => new(exact, similar ?? []);

    private static DuplicateGroup Exact(params string[] paths) => new("hash", 1, paths.Select(File).ToArray());

    private static SimilarImageGroup Similar(params string[] paths) =>
        new(0, paths.Select(path => new SimilarImageMatch(File(path), 90)).ToArray());

    private static DuplicateFile File(string path) => new(path, 1, "hash");
}
