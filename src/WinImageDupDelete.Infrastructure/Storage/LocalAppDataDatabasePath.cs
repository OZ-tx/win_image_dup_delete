namespace WinImageDupDelete.Infrastructure.Storage;

public static class LocalAppDataDatabasePath
{
    public static string GetDatabasePath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            throw new InvalidOperationException("The LocalAppData folder could not be determined.");
        }

        return Path.Combine(localAppData, "WinImageDupDelete", "analysis.db");
    }
}
