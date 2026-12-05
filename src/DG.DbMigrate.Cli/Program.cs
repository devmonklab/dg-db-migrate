using DG.DbMigrate.Cli;

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true; // let the runner roll back the in-flight transaction and release the lock
    cts.Cancel();
};

return await CliHost.RunAsync(args, Console.Out, Console.Error, Environment.GetEnvironmentVariable, Directory.GetCurrentDirectory(), cts.Token);
