namespace WinImageDupDelete.Core.Analysis;

public static class SimilarImageGroupMerger
{
    public static IReadOnlyList<SimilarImageGroup> Merge(params IReadOnlyList<SimilarImageGroup>[] groupSets)
    {
        ArgumentNullException.ThrowIfNull(groupSets);
        var allGroups = groupSets.SelectMany(groups => groups).ToArray();
        if (allGroups.Length == 0)
        {
            return [];
        }

        var filesByPath = allGroups
            .SelectMany(group => group.Files)
            .GroupBy(match => match.File.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.OrderByDescending(match => match.BestSimilarityPercent).First(),
                StringComparer.OrdinalIgnoreCase);
        var paths = filesByPath.Keys.ToArray();
        var indices = paths.Select((path, index) => (path, index))
            .ToDictionary(item => item.path, item => item.index, StringComparer.OrdinalIgnoreCase);
        var disjointSet = new DisjointSet(paths.Length);
        foreach (var group in allGroups)
        {
            var groupIndices = group.Files
                .Select(match => indices[match.File.Path])
                .Distinct()
                .ToArray();
            for (var index = 1; index < groupIndices.Length; index++)
            {
                disjointSet.Union(groupIndices[0], groupIndices[index]);
            }
        }

        return Enumerable.Range(0, paths.Length)
            .GroupBy(disjointSet.Find)
            .Where(component => component.Count() > 1)
            .Select(component =>
            {
                var members = component
                    .Select(index => filesByPath[paths[index]])
                    .OrderByDescending(match => match.BestSimilarityPercent)
                    .ThenBy(match => match.File.Path, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                var groupHash = allGroups
                    .First(group => group.Files.Any(match =>
                        string.Equals(match.File.Path, members[0].File.Path, StringComparison.OrdinalIgnoreCase)))
                    .PerceptualHash;
                return new SimilarImageGroup(groupHash, members);
            })
            .OrderByDescending(group => group.Files.Count)
            .ThenBy(group => group.Files[0].File.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private sealed class DisjointSet(int count)
    {
        private readonly int[] _parents = Enumerable.Range(0, count).ToArray();
        private readonly byte[] _ranks = new byte[count];

        public int Find(int item)
        {
            if (_parents[item] != item)
            {
                _parents[item] = Find(_parents[item]);
            }

            return _parents[item];
        }

        public void Union(int left, int right)
        {
            var leftRoot = Find(left);
            var rightRoot = Find(right);
            if (leftRoot == rightRoot)
            {
                return;
            }

            if (_ranks[leftRoot] < _ranks[rightRoot])
            {
                _parents[leftRoot] = rightRoot;
            }
            else if (_ranks[leftRoot] > _ranks[rightRoot])
            {
                _parents[rightRoot] = leftRoot;
            }
            else
            {
                _parents[rightRoot] = leftRoot;
                _ranks[leftRoot]++;
            }
        }
    }
}
