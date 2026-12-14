namespace MailMcp.Accounts;

internal static class UserFolder
{
    /// <summary>
    /// Asks Windows for the profile folder instead of reading an environment variable (SEC-03). The profile root is
    /// used because packaged desktop apps see a private copy of AppData.
    /// </summary>
    public static string Path { get; } =
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".mailmcp");

    /// <summary>Holds a lock shared by all our processes until the result is disposed.</summary>
    public static FileStream Lock(string path, Func<MailError> busy)
    {
        var giveUp = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < giveUp)
            {
                Thread.Sleep(50);
            }
            catch (IOException)
            {
                throw busy();
            }
        }
    }
}
