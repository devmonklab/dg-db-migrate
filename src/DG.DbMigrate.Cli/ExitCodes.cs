using DG.DbMigrate.Core.Exceptions;

namespace DG.DbMigrate.Cli;

internal static class ExitCodes
{
    public const int Success = 0;
    public const int InvalidArguments = 1;
    public const int ValidationFailed = 2;
    public const int IntegrityViolation = 3;
    public const int ExecutionFailed = 4;
    public const int LockTimeout = 5;
    public const int ConnectionFailed = 6;
    public const int Cancelled = 7;
    public const int Unexpected = 10;

    /// <summary>The single place where exceptions become process exit codes.</summary>
    public static int For(Exception ex) => ex switch
    {
        InvalidConfigurationException => InvalidArguments,
        MigrationValidationException => ValidationFailed,
        MigrationIntegrityException => IntegrityViolation,
        MigrationExecutionException => ExecutionFailed,
        MigrationLockTimeoutException => LockTimeout,
        DatabaseConnectionException => ConnectionFailed,
        OperationCanceledException => Cancelled,
        _ => Unexpected,
    };
}
