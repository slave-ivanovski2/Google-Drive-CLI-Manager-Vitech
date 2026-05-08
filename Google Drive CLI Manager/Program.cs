using System.CommandLine;
using Google_Drive_CLI_Manager.Commands;

var rootCommand = new RootCommand("Google Drive CLI Manager – manage your Google Drive from the terminal.");

rootCommand.AddCommand(SyncCommand.Create());
rootCommand.AddCommand(SearchCommand.Create());
rootCommand.AddCommand(UploadCommand.Create());

return await rootCommand.InvokeAsync(args);
