using System.CommandLine;
using Google_Drive_CLI_Manager.Auth;
using Google_Drive_CLI_Manager.Services;
using Spectre.Console;
using DriveFile = Google.Apis.Drive.v3.Data.File;

namespace Google_Drive_CLI_Manager.Commands;

public static class SearchCommand
{
    public static Command Create()
    {
        var queryArg = new Argument<string>("query", "The name (or partial name) to search for.");

        var cmd = new Command("search", "Search for files or folders in Google Drive by name.")
        {
            queryArg
        };

        cmd.SetHandler(async (string query) => await RunAsync(query), queryArg);
        return cmd;
    }

    private static async Task RunAsync(string query)
    {
        AnsiConsole.MarkupLine("[bold cyan]Authenticating with Google Drive…[/]");

        DriveApiService driveApi;
        try
        {
            var driveService = await GoogleAuthService.AuthenticateAsync();
            driveApi = new DriveApiService(driveService);
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[red]Authentication failed:[/] {ex.Message}");
            return;
        }

        AnsiConsole.MarkupLine($"[bold cyan]Searching Google Drive for:[/] [yellow]{Markup.Escape(query)}[/]");

        List<DriveFile> results;
        try
        {
            // The Drive API supports full-text name matching with the 'contains' operator.
            var apiQuery = $"name contains '{EscapeQuery(query)}'";
            results = await driveApi.GetAllFilesAsync(apiQuery);
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[red]Search failed:[/] {ex.Message}");
            return;
        }

        if (results.Count == 0)
        {
            AnsiConsole.MarkupLine("[yellow]No results found.[/]");
            return;
        }

        AnsiConsole.MarkupLine($"Found [green]{results.Count}[/] result(s):\n");

        var table = new Table()
            .Border(TableBorder.Rounded)
            .AddColumn("[bold]Name[/]")
            .AddColumn("[bold]Type[/]")
            .AddColumn("[bold]Size[/]")
            .AddColumn("[bold]Modified[/]")
            .AddColumn("[bold]Sync Status[/]");

        foreach (var file in results)
        {
            var name = file.Name ?? "(unnamed)";
            var type = SimplifyMimeType(file.MimeType);
            var size = file.Size.HasValue ? FormatBytes(file.Size.Value) : "—";
            var modified = file.ModifiedTimeDateTimeOffset?.ToString("yyyy-MM-dd HH:mm") ?? "—";

            // Determine sync status by checking the local Downloads directory.
            // Workspace documents get an extension appended on export, so we
            // check both possibilities.
            bool downloaded = IsLocallyDownloaded(file);
            var status = downloaded
                ? "[green]? Downloaded[/]"
                : "[red]? Not Downloaded[/]";

            table.AddRow(
                Markup.Escape(name),
                Markup.Escape(type),
                size,
                modified,
                status);
        }

        AnsiConsole.Write(table);
    }

    private static bool IsLocallyDownloaded(DriveFile file)
    {
        if (file.Name is null) return false;

        // Check plain name first (binary files)
        if (LocalFileService.IsDownloaded(file.Name))
            return true;

        // Also check with the export extension that SyncCommand would have applied
        var exportedName = DriveApiService.AppendExportExtension(file.Name, file.MimeType);
        return LocalFileService.IsDownloaded(exportedName);
    }

    private static string SimplifyMimeType(string? mime) => mime switch
    {
        "application/vnd.google-apps.folder"       => "Folder",
        "application/vnd.google-apps.document"     => "Google Doc",
        "application/vnd.google-apps.spreadsheet"  => "Google Sheet",
        "application/vnd.google-apps.presentation" => "Google Slides",
        "application/vnd.google-apps.drawing"      => "Google Drawing",
        "application/pdf"                           => "PDF",
        "image/jpeg" or "image/png" or "image/gif" => "Image",
        "video/mp4"                                 => "Video",
        "audio/mpeg"                                => "Audio",
        "text/plain"                                => "Text",
        null                                        => "Unknown",
        _                                           => mime
    };

    private static string FormatBytes(long bytes)
    {
        double b = bytes;
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        int i = 0;
        while (b >= 1024 && i < units.Length - 1) { b /= 1024; i++; }
        return $"{b:F1} {units[i]}";
    }

    /// <summary>
    /// Sanitises user input before embedding it in a Drive API query string.
    /// Only alphanumerics, spaces, dots, hyphens and underscores are kept.
    /// Everything else is stripped to prevent query-injection attacks where
    /// characters like ' ) or * could manipulate the query operator logic.
    /// </summary>
    private static string EscapeQuery(string value)
    {
        var safe = new System.Text.StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (char.IsLetterOrDigit(c) || c is ' ' or '.' or '-' or '_')
                safe.Append(c);
        }
        return safe.ToString();
    }
}
