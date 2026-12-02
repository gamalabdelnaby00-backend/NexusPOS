using System;
using Microsoft.Data.SqlClient;

namespace UniversalPOS.Desktop.Startup;

public enum DatabaseFailureKind { Other, Network, Timeout, Authentication, DatabaseMissing, SchemaOutdated, Configuration }

/// <summary>Tells real connectivity problems apart from everything else, so the user is never shown a misleading message.</summary>
public static class DatabaseErrorClassifier
{
    public static DatabaseFailureKind Classify(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql)
            {
                foreach (SqlError error in sql.Errors)
                {
                    var kind = error.Number switch
                    {
                        -2 or 258 => DatabaseFailureKind.Timeout,
                        -1 or 2 or 40 or 53 or 64 or 233 or 10053 or 10054 or 10060 or 10061 or 11001 => DatabaseFailureKind.Network,
                        18456 or 18452 => DatabaseFailureKind.Authentication,
                        4060 or 911 => DatabaseFailureKind.DatabaseMissing,
                        207 or 208 or 2812 => DatabaseFailureKind.SchemaOutdated,
                        _ => DatabaseFailureKind.Other
                    };
                    if (kind != DatabaseFailureKind.Other) return kind;
                }
            }
            else if (current is InvalidOperationException invalid &&
                     (invalid.Message.Contains("Initial admin settings", StringComparison.OrdinalIgnoreCase) ||
                      invalid.Message.Contains("Connection string", StringComparison.OrdinalIgnoreCase)))
            {
                return DatabaseFailureKind.Configuration;
            }
        }

        return DatabaseFailureKind.Other;
    }

    /// <summary>Network problems and timeouts are worth retrying; the other kinds are not.</summary>
    public static bool IsTransient(Exception exception)
    {
        var kind = Classify(exception);
        return kind is DatabaseFailureKind.Network or DatabaseFailureKind.Timeout;
    }

    public static string ToUserMessage(Exception exception, string? reference = null)
    {
        string suffix = reference is null ? "" : AppLanguage.T($" (رقم المرجع: {reference})", $" (reference: {reference})");
        return Classify(exception) switch
        {
            DatabaseFailureKind.Network => AppLanguage.R("DatabaseErrorClassifier_CouldNotReachTheDatabase"),
            DatabaseFailureKind.Timeout => AppLanguage.R("DatabaseErrorClassifier_TheDatabaseConnectionTimedOut"),
            DatabaseFailureKind.Authentication => AppLanguage.R("DatabaseErrorClassifier_SQLServerRejectedTheCredentials"),
            DatabaseFailureKind.DatabaseMissing => AppLanguage.R("DatabaseErrorClassifier_TheConfiguredDatabaseDoesNot"),
            DatabaseFailureKind.SchemaOutdated => AppLanguage.R("DatabaseErrorClassifier_TheDatabaseSchemaIsOlder"),
            DatabaseFailureKind.Configuration => AppLanguage.R("DatabaseErrorClassifier_TheApplicationSettingsAreIncomplete"),
            _ => AppLanguage.R("DatabaseErrorClassifier_AnUnexpectedErrorOccurredCheck")
        } + suffix;
    }
}
