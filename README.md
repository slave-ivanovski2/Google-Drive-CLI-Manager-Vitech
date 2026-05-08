# Google Drive CLI Manager

A .NET 8 command-line tool that lets you **authenticate**, **sync**, **search**, and **upload** files with your Google Drive straight from the terminal.

---

## Table of Contents

1. [Prerequisites](#prerequisites)
2. [Google Cloud Setup & `client_secret.json` placement](#google-cloud-setup)
3. [Build & Run](#build--run)
4. [Commands](#commands)
5. [Architecture & Design Decisions](#architecture--design-decisions)

---

## Prerequisites

| Requirement | Version |
|---|---|
| [.NET SDK](https://dotnet.microsoft.com/download) | 8.0 or later |
| A Google account with Google Drive | — |
| A Google Cloud project with the **Drive API** enabled | — |

---

## Google Cloud Setup

> You must supply your own `client_secret.json` (OAuth 2.0 Desktop credentials).

1. Go to the [Google Cloud Console](https://console.cloud.google.com/).
2. Create a new project (or select an existing one).
3. Navigate to **APIs & Services ? Library** and enable the **Google Drive API**.
4. Go to **APIs & Services ? Credentials ? Create Credentials ? OAuth client ID**.
5. Choose **Desktop app**, give it any name, and click **Create**.
6. Download the resulting JSON file and **rename it `client_secret.json`**.(wont work with other name)
7. Place the file in **one of two locations** (the tool checks both in order):

   | Option | Path |
   |---|---|
   | **Next to the executable** *(recommended for testing)* | `<publish-output>/client_secret.json` |
   | User application-data folder | `%APPDATA%\GoogleDriveCLI\client_secret.json` (Windows) / `~/.config/GoogleDriveCLI/client_secret.json` (Linux/macOS) |

The first time any command runs, a browser window will open asking you to grant Drive access. The resulting OAuth token is **persisted** to `%APPDATA%\GoogleDriveCLI\token\` so you will not be prompted again.

---

## Build & Run

### Run from source

```bash
# Clone / open the repository, then:
cd "Google Drive CLI Manager"
dotnet run -- --help
```

### Publish a self-contained executable

```bash
dotnet publish -c Release -r win-x64 --self-contained true -o ./publish
# Place client_secret.json in ./publish/ then:
./publish/gdrive --help
```

---

## Commands

### `sync`

Downloads **all files** from your Google Drive into a `Downloads/` folder placed next to the executable.

```bash
gdrive sync [--parallel <n>]
```

| Option | Default | Description |
|---|---|---|
| `--parallel` | `8` | Number of concurrent downloads |

After the sync completes a **summary table** is printed showing total files, successful downloads, failures, total data transferred, and elapsed time.

---

### `search <query>`

Searches Google Drive for files whose name contains `<query>`. Each result shows its **sync status** — whether it has already been downloaded.

```bash
gdrive search "budget"
gdrive search "Q4 report"
```

Output columns: **Name · Type · Size · Modified · Sync Status**

Files that have not been downloaded are clearly marked `? Not Downloaded`.

---

### `upload <local_path> <drive_path>`

Uploads a local file to the specified Google Drive folder path. **Missing folder segments are created automatically.**

```bash
gdrive upload ./report.pdf "Reports/2024/Q4"
gdrive upload ~/Photos/vacation.jpg "Photos/Summer"
```

---

## Architecture & Design Decisions

### Layer separation

| Layer | Namespace | Responsibility |
|---|---|---|
| Entry point | `Program.cs` | Registers commands; delegates to handlers |
| Authentication | `Auth.GoogleAuthService` | OAuth 2.0 flow + token persistence |
| Drive API | `Services.DriveApiService` | All Google Drive API calls; retry logic |
| Local I/O | `Services.LocalFileService` | Downloads directory; filename sanitization |
| Commands | `Commands.*` | CLI argument parsing; orchestration; console output |
| Models | `Models.SyncStatistics` | Thread-safe counters |

### Parallel downloads (`SyncCommand`)

`Task.WhenAll` is used to launch all downloads concurrently, but a `SemaphoreSlim` caps the number of **active** concurrent downloads:

```
SemaphoreSlim semaphore = new(parallelism, parallelism);

var tasks = files.Select(async file =>
{
    await semaphore.WaitAsync();     // blocks asynchronously until a slot is free
    try   { await DownloadAsync(file); }
    finally { semaphore.Release(); }
});

await Task.WhenAll(tasks);
```

This approach:
- **Never blocks a thread** — `WaitAsync` yields back to the thread pool.
- Prevents opening hundreds of simultaneous HTTP connections that would overwhelm the NIC or trigger Drive rate-limiting.
- Is trivially tunable via `--parallel`.

### Thread-safe statistics (`SyncStatistics`)

Each download task may run on a different thread-pool thread. The counters are updated with **`Interlocked.Increment` / `Interlocked.Add`**, which are lock-free atomic CPU instructions:

```csharp
public void RecordSuccess(long bytes = 0)
{
    Interlocked.Increment(ref _successCount);   // atomic ++
    if (bytes > 0)
        Interlocked.Add(ref _bytesDownloaded, bytes); // atomic +=
}
```

Reads use `Volatile.Read` to ensure the latest value is always observed without introducing a full memory barrier.

### Retry / error handling (`DriveApiService`)

All API calls go through a shared `ExecuteWithRetryAsync` helper that:
- Retries up to **4 times** on HTTP 429 (rate-limit) and 503 (service unavailable).
- Uses **exponential back-off** (1 s ? 2 s ? 4 s ? 8 s, capped at 30 s).
- Also retries on transient exceptions (`IOException`, `HttpRequestException`, `TaskCanceledException`).
- Re-throws after the final attempt so the caller can mark the file as failed without crashing the process.

### Sync-status detection (`SearchCommand`)

Sync status is determined entirely from the **local file system** — no manifest file is needed. `LocalFileService.IsDownloaded(name)` simply calls `File.Exists` on the expected path inside the `Downloads/` directory. For Google Workspace documents the tool also checks the exported filename (e.g. `report.docx` for a Google Doc) since `SyncCommand` appends the export extension.
