using Google.Apis.Auth.OAuth2;
using Google.Apis.Drive.v3;
using Google.Apis.Services;
using Google.Apis.Util.Store;

namespace Google_Drive_CLI_Manager.Auth;

public static class GoogleAuthService
{
    private static readonly string[] Scopes = [DriveService.Scope.Drive];
    private const string ApplicationName = "Google Drive CLI Manager";

    /// <summary>
    /// Authenticates the user via OAuth 2.0 and returns an authorised DriveService.
    /// The token is persisted so subsequent calls skip the browser flow.
    /// </summary>
    public static async Task<DriveService> AuthenticateAsync()
    {
        var credentialsPath = ResolveCredentialsPath();

        if (!File.Exists(credentialsPath))
        {
            throw new FileNotFoundException(
                $"client_secret.json not found.\n" +
                $"Expected location: {credentialsPath}\n" +
                $"Place your OAuth 2.0 client secrets file there and try again.");
        }

        await using var stream = new FileStream(credentialsPath, FileMode.Open, FileAccess.Read);

        // Tokens are stored per-user in %APPDATA%/GoogleDriveCLI/token (Windows)
        // or ~/.config/GoogleDriveCLI/token (Linux/macOS).
        var tokenStorePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "GoogleDriveCLI",
            "token");

        var credential = await GoogleWebAuthorizationBroker.AuthorizeAsync(
            GoogleClientSecrets.FromStream(stream).Secrets,
            Scopes,
            "user",
            CancellationToken.None,
            new FileDataStore(tokenStorePath, fullPath: true));

        return new DriveService(new BaseClientService.Initializer
        {
            HttpClientInitializer = credential,
            ApplicationName = ApplicationName
        });
    }

    /// <summary>
    /// Looks for client_secret.json next to the executable first, then in the
    /// platform application-data folder so either placement works.
    /// </summary>
    private static string ResolveCredentialsPath()
    {
        // 1. Current working directory (covers `dotnet run` from the project folder)
        var cwd = Path.Combine(Directory.GetCurrentDirectory(), "client_secret.json");
        if (File.Exists(cwd))
            return cwd;

        // 2. Next to the compiled executable (covers published / installed builds)
        var nextToExe = Path.Combine(AppContext.BaseDirectory, "client_secret.json");
        if (File.Exists(nextToExe))
            return nextToExe;

        // 3. User application-data folder (shared across projects on the same machine)
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "GoogleDriveCLI",
            "client_secret.json");
    }
}
