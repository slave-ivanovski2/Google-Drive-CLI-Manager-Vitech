using System.CommandLine;
using Google_Drive_CLI_Manager.Auth;
using Google_Drive_CLI_Manager.Services;
using Spectre.Console;

namespace Google_Drive_CLI_Manager.Commands;

public static class UploadCommand
{
    public static Command Create()
    {
        var localPathArg = new Argument<FileInfo>(
            name: "local_path",
            description: "Path to the local file to upload.")
        {
            Arity = ArgumentArity.ExactlyOne
        };

        var drivePathArg = new Argument<string>(
            name: "drive_path",
            description: "Target folder path in Google Drive (e.g. 'Reports/2024'). " +
                         "Missing folders will be created automatically.")
        {
            Arity = ArgumentArity.ExactlyOne
        };

        var cmd = new Command("upload", "Upload a local file to a Google Drive folder path.")
        {
            localPathArg,
            drivePathArg
        };

        cmd.SetHandler(async (FileInfo localFile, string drivePath) =>
            await RunAsync(localFile, drivePath),
            localPathArg, drivePathArg);

        return cmd;
    }

    private static async Task RunAsync(FileInfo localFile, string drivePath)
    {
        // ?? Validate local file ????????????????????????????????????????????
        if (!localFile.Exists)
        {
            AnsiConsole.MarkupLine($"[red]Local file not found:[/] {Markup.Escape(localFile.FullName)}");
            return;
        }

        const long MaxUploadBytes = 2L * 1024 * 1024 * 1024; // 2 GB
        if (localFile.Length > MaxUploadBytes)
        {
            AnsiConsole.MarkupLine(
                $"[red]File too large:[/] {FormatBytes(localFile.Length)}. " +
                $"Maximum supported upload size is 2 GB.");
            return;
        }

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

        // ?? Resolve / create folder path ??????????????????????????????????
        string folderId;
        try
        {
            AnsiConsole.MarkupLine($"[cyan]Resolving Drive folder path:[/] [yellow]{Markup.Escape(drivePath)}[/]");
            folderId = await driveApi.GetOrCreateFolderPathAsync(drivePath);
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[red]Failed to resolve or create the target folder:[/] {ex.Message}");
            return;
        }

        // ?? Upload ????????????????????????????????????????????????????????
        AnsiConsole.MarkupLine(
            $"[cyan]Uploading[/] [bold]{Markup.Escape(localFile.Name)}[/] " +
            $"([yellow]{FormatBytes(localFile.Length)}[/]) to [bold]{Markup.Escape(drivePath)}[/]…");

        try
        {
            await AnsiConsole.Status()
                .Spinner(Spinner.Known.Dots)
                .StartAsync("Uploading…", async _ =>
                {
                    await driveApi.UploadFileAsync(localFile.FullName, folderId, localFile.Name);
                });

            AnsiConsole.MarkupLine(
                $"[green]? Upload complete![/] " +
                $"[bold]{Markup.Escape(localFile.Name)}[/] ? [bold]{Markup.Escape(drivePath)}[/]");
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[red]Upload failed:[/] {ex.Message}");
        }
    }

    private static string FormatBytes(long bytes)
    {
        double b = bytes;
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        int i = 0;
        while (b >= 1024 && i < units.Length - 1) { b /= 1024; i++; }
        return $"{b:F1} {units[i]}";
    }
}
