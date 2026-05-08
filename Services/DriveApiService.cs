using Google.Apis.Drive.v3;
using Google.Apis.Upload;
using DriveFile = Google.Apis.Drive.v3.Data.File;

namespace Google_Drive_CLI_Manager.Services;

/// <summary>
/// Wraps all Google Drive API interactions.
/// Retry logic handles rate-limit (429) and transient network errors.
/// </summary>
public sealed class DriveApiService
{
    private const string FileFields = "nextPageToken, files(id, name, mimeType, size, parents, modifiedTime)";
    private const int MaxRetries = 4;
    private const int BaseDelayMs = 1000;

    private readonly DriveService _drive;

    public DriveApiService(DriveService drive) => _drive = drive;

    // -------------------------------------------------------------------------
    // File listing
    // -------------------------------------------------------------------------

    /// <summary>Returns all non-trashed files matching an optional API query string.</summary>
    public async Task<List<DriveFile>> GetAllFilesAsync(string? apiQuery = null)
    {
        var files = new List<DriveFile>();
        string? pageToken = null;

        do
        {
            var req = _drive.Files.List();
            req.Q = string.IsNullOrWhiteSpace(apiQuery)
                ? "trashed = false"
                : $"({apiQuery}) and trashed = false";
            req.Fields = FileFields;
            req.PageSize = 100;
            req.PageToken = pageToken;
            req.Spaces = "drive";

            var result = await ExecuteWithRetryAsync(() => req.ExecuteAsync());

            if (result.Files is not null)
                files.AddRange(result.Files);

            pageToken = result.NextPageToken;
        }
        while (pageToken is not null);

        return files;
    }

    // -------------------------------------------------------------------------
    // Download
    // -------------------------------------------------------------------------

    /// <summary>
    /// Downloads a binary file to <paramref name="destinationPath"/>.
    /// Google Workspace documents (Docs, Sheets, …) are exported to their
    /// Office equivalents automatically.
    /// </summary>
    public async Task DownloadFileAsync(DriveFile file, string destinationPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);

        await using var fs = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None,
            bufferSize: 81920, useAsync: true);

        if (IsGoogleWorkspaceDocument(file.MimeType))
        {
            var exportMime = GetExportMimeType(file.MimeType);
            var exportReq = _drive.Files.Export(file.Id, exportMime);
            await ExecuteWithRetryAsync(async () =>
            {
                fs.SetLength(0);
                await exportReq.DownloadAsync(fs);
                return true;
            });
        }
        else
        {
            var getReq = _drive.Files.Get(file.Id);
            getReq.Fields = "id";
            await ExecuteWithRetryAsync(async () =>
            {
                fs.SetLength(0);
                await getReq.DownloadAsync(fs);
                return true;
            });
        }
    }

    // -------------------------------------------------------------------------
    // Upload
    // -------------------------------------------------------------------------

    /// <summary>Uploads a local file into the Drive folder identified by <paramref name="folderId"/>.</summary>
    public async Task UploadFileAsync(string localPath, string folderId, string fileName)
    {
        var metadata = new DriveFile
        {
            Name = fileName,
            Parents = [folderId]
        };

        var mimeType = ResolveMimeType(localPath);
        await using var stream = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 81920, useAsync: true);

        var uploadReq = _drive.Files.Create(metadata, stream, mimeType);
        uploadReq.Fields = "id, name";
        uploadReq.ChunkSize = ResumableUpload.MinimumChunkSize * 4; // 1 MB chunks

        await ExecuteWithRetryAsync(async () =>
        {
            var progress = await uploadReq.UploadAsync();
            if (progress.Status != UploadStatus.Completed)
                throw new IOException($"Upload did not complete. Status: {progress.Status}. " +
                                      $"Error: {progress.Exception?.Message}");
            return true;
        });
    }

    // -------------------------------------------------------------------------
    // Folder helpers
    // -------------------------------------------------------------------------

    /// <summary>
    /// Resolves a slash-separated Drive folder path, creating missing segments.
    /// Returns the id of the deepest folder.
    /// </summary>
    public async Task<string> GetOrCreateFolderPathAsync(string drivePath)
    {
        var parts = drivePath.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var parentId = "root";

        foreach (var part in parts)
            parentId = await GetOrCreateFolderAsync(part, parentId);

        return parentId;
    }

    private async Task<string> GetOrCreateFolderAsync(string name, string parentId)
    {
        var q = $"name = '{EscapeQuery(name)}' " +
                $"and mimeType = 'application/vnd.google-apps.folder' " +
                $"and '{parentId}' in parents " +
                $"and trashed = false";

        var req = _drive.Files.List();
        req.Q = q;
        req.Fields = "files(id, name)";
        req.PageSize = 1;

        var result = await ExecuteWithRetryAsync(() => req.ExecuteAsync());
        if (result.Files?.Count > 0)
            return result.Files[0].Id;

        var folder = new DriveFile
        {
            Name = name,
            MimeType = "application/vnd.google-apps.folder",
            Parents = [parentId]
        };
        var createReq = _drive.Files.Create(folder);
        createReq.Fields = "id";
        var created = await ExecuteWithRetryAsync(() => createReq.ExecuteAsync());
        return created.Id;
    }

    // -------------------------------------------------------------------------
    // Retry helper
    // -------------------------------------------------------------------------

    private static async Task<T> ExecuteWithRetryAsync<T>(Func<Task<T>> action)
    {
        int delayMs = BaseDelayMs;
        Exception? lastEx = null;

        for (int attempt = 0; attempt < MaxRetries; attempt++)
        {
            try
            {
                return await action();
            }
            catch (Google.GoogleApiException ex)
                when ((int)ex.HttpStatusCode == 429 || ex.HttpStatusCode == System.Net.HttpStatusCode.ServiceUnavailable)
            {
                lastEx = ex;
            }
            catch (Exception ex) when (attempt < MaxRetries - 1 && IsTransient(ex))
            {
                lastEx = ex;
            }

            await Task.Delay(delayMs);
            delayMs = Math.Min(delayMs * 2, 30_000); // exponential back-off, cap at 30 s
        }

        throw new Exception($"Operation failed after {MaxRetries} attempts.", lastEx);
    }

    private static bool IsTransient(Exception ex) =>
        ex is IOException or TimeoutException or TaskCanceledException or
        System.Net.Http.HttpRequestException;

    // -------------------------------------------------------------------------
    // Mime-type utilities
    // -------------------------------------------------------------------------

    private static bool IsGoogleWorkspaceDocument(string? mimeType) =>
        mimeType is not null && mimeType.StartsWith("application/vnd.google-apps.", StringComparison.Ordinal)
        && mimeType != "application/vnd.google-apps.folder";

    private static string GetExportMimeType(string googleMime) => googleMime switch
    {
        "application/vnd.google-apps.document"     => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        "application/vnd.google-apps.spreadsheet"  => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "application/vnd.google-apps.presentation" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        "application/vnd.google-apps.drawing"      => "image/svg+xml",
        "application/vnd.google-apps.script"       => "application/vnd.google-apps.script+json",
        _                                           => "application/pdf"
    };

    /// <summary>Appends the appropriate extension when exporting a Workspace document.</summary>
    public static string AppendExportExtension(string fileName, string? mimeType) => mimeType switch
    {
        "application/vnd.google-apps.document"     => fileName + ".docx",
        "application/vnd.google-apps.spreadsheet"  => fileName + ".xlsx",
        "application/vnd.google-apps.presentation" => fileName + ".pptx",
        "application/vnd.google-apps.drawing"      => fileName + ".svg",
        "application/vnd.google-apps.script"       => fileName + ".json",
        _ when IsGoogleWorkspaceDocument(mimeType) => fileName + ".pdf",
        _                                           => fileName
    };

    private static string ResolveMimeType(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".pdf"  => "application/pdf",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png"  => "image/png",
            ".gif"  => "image/gif",
            ".txt"  => "text/plain",
            ".html" or ".htm" => "text/html",
            ".csv"  => "text/csv",
            ".json" => "application/json",
            ".xml"  => "application/xml",
            ".zip"  => "application/zip",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            ".mp4"  => "video/mp4",
            ".mp3"  => "audio/mpeg",
            _       => "application/octet-stream"
        };

    private static string EscapeQuery(string value) => value.Replace("\\", "\\\\").Replace("'", "\\'");
}
