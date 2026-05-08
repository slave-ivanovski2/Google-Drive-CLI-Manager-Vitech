using System.CommandLine;
using System.Diagnostics;
using Google_Drive_CLI_Manager.Auth;
using Google_Drive_CLI_Manager.Models;
using Google_Drive_CLI_Manager.Services;
using Spectre.Console;
using DriveFile = Google.Apis.Drive.v3.Data.File;

namespace Google_Drive_CLI_Manager.Commands;

public static class SyncCommand
{
    // Maximum number of files downloaded at the same time.
    // A semaphore enforces this limit so we never saturate the network or
    // exhaust thread-pool threads while still keeping many transfers in-flight.
    private const int DefaultParallelism = 8;

    public static Command Create()
    {
        var parallelOption = new Option<int>(
            name: "--parallel",
            description: "Maximum concurrent downloads.",
            getDefaultValue: () => DefaultParallelism);

        var cmd = new Command("sync", "Download all Google Drive files to the local Downloads folder.")
        {
            parallelOption
        };

        cmd.SetHandler(async (int parallel) => await RunAsync(parallel), parallelOption);
        return cmd;
    }

    private static async Task RunAsync(int parallelism)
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

        AnsiConsole.MarkupLine("[bold cyan]Fetching file list from Google Drive…[/]");

        List<DriveFile> files;
        try
        {
            // Exclude folders – we only download actual files
            files = await driveApi.GetAllFilesAsync(
                "mimeType != 'application/vnd.google-apps.folder'");
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[red]Failed to retrieve file list:[/] {ex.Message}");
            return;
        }

        if (files.Count == 0)
        {
            AnsiConsole.MarkupLine("[yellow]No files found in Google Drive.[/]");
            return;
        }

        var stats = new SyncStatistics { TotalFiles = files.Count };

        AnsiConsole.MarkupLine($"[bold]Found [green]{files.Count}[/] file(s). Starting download with parallelism=[yellow]{parallelism}[/]…[/]");

        var stopwatch = Stopwatch.StartNew();

        // SemaphoreSlim limits the number of concurrent downloads without
        // blocking a thread while waiting – each await releases the thread back
        // to the pool until the semaphore slot becomes available.
        var semaphore = new SemaphoreSlim(parallelism, parallelism);

        await AnsiConsole.Progress()
            .AutoRefresh(true)
            .HideCompleted(false)
            .Columns(
                new TaskDescriptionColumn(),
                new ProgressBarColumn(),
                new PercentageColumn(),
                new RemainingTimeColumn(),
                new SpinnerColumn())
            .StartAsync(async ctx =>
            {
                var progressTask = ctx.AddTask("[green]Downloading files[/]", maxValue: files.Count);

                var downloadTasks = files.Select(async file =>
                {
                    await semaphore.WaitAsync();
                    try
                    {
                        var fileName = DriveApiService.AppendExportExtension(
                            LocalFileService.SanitizeFileName(file.Name ?? file.Id),
                            file.MimeType);
                        var localPath = LocalFileService.GetLocalPath(fileName);

                        await driveApi.DownloadFileAsync(file, localPath);

                        var bytes = 0L;
                        if (File.Exists(localPath))
                            bytes = new FileInfo(localPath).Length;

                        stats.RecordSuccess(bytes);
                    }
                    catch (Exception ex)
                    {
                        stats.RecordFailure();
                        AnsiConsole.MarkupLine(
                            $"[red]  ? Failed:[/] {Markup.Escape(file.Name ?? file.Id)} – {Markup.Escape(ex.Message)}");
                    }
                    finally
                    {
                        semaphore.Release();
                        // Increment is safe here because Spectre's progress task
                        // is itself thread-safe for Increment calls.
                        progressTask.Increment(1);
                    }
                });

                await Task.WhenAll(downloadTasks);
            });

        stopwatch.Stop();

        // ?? Summary ??????????????????????????????????????????????????????????
        var table = new Table()
            .Border(TableBorder.Rounded)
            .AddColumn("[bold]Statistic[/]")
            .AddColumn("[bold]Value[/]");

        table.AddRow("Total files", $"{stats.TotalFiles}");
        table.AddRow("[green]Successful[/]", $"[green]{stats.SuccessCount}[/]");
        table.AddRow("[red]Failed[/]", $"[red]{stats.FailureCount}[/]");
        table.AddRow("Data downloaded", stats.FormatBytes());
        table.AddRow("Time elapsed", $"{stopwatch.Elapsed:mm\\:ss\\.fff}");
        table.AddRow("Download location", LocalFileService.GetDownloadsDirectory());

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[bold underline]Sync Summary[/]");
        AnsiConsole.Write(table);
    }
}
