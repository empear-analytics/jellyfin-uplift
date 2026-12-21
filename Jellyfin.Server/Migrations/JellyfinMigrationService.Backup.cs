using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.Serialization;
using Jellyfin.Database.Implementations;
using Jellyfin.Server.Implementations.SystemBackupService;
using Jellyfin.Server.Migrations.Stages;
using Jellyfin.Server.ServerSetupApp;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.SystemBackupService;
using MediaBrowser.Model.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Server.Migrations;

/// <summary>
/// Handles Migration of the Jellyfin data structure: the backup, rollback and cleanup around a migration run.
/// </summary>
internal partial class JellyfinMigrationService
{
    private async Task RollbackMigrationAsync(ILogger migrationLogger)
    {
        if (HasRollbackTargets())
        {
            if (_backupKey.LibraryDb is not null)
            {
                migrationLogger.LogInformation("Attempt to rollback librarydb.");
                try
                {
                    var libraryDbPath = Path.Combine(_applicationPaths.DataPath, DbFilename);
                    File.Move(_backupKey.LibraryDb, libraryDbPath, true);
                }
                catch (Exception inner)
                {
                    migrationLogger.LogCritical(inner, "Could not rollback {LibraryPath}. Manual intervention might be required to restore a operational state.", _backupKey.LibraryDb);
                }
            }

            if (_backupKey.JellyfinDb is not null)
            {
                migrationLogger.LogInformation("Attempt to rollback JellyfinDb.");
                try
                {
                    await _jellyfinDatabaseProvider.RestoreBackupFast(_backupKey.JellyfinDb, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception inner)
                {
                    migrationLogger.LogCritical(inner, "Could not rollback {LibraryPath}. Manual intervention might be required to restore a operational state.", _backupKey.JellyfinDb);
                }
            }

            if (_backupKey.FullBackup is not null)
            {
                migrationLogger.LogInformation("Attempt to rollback from backup.");
                try
                {
                    await _backupService.RestoreBackupAsync(_backupKey.FullBackup.Path).ConfigureAwait(false);
                }
                catch (Exception inner)
                {
                    migrationLogger.LogCritical(inner, "Could not rollback from backup {Backup}. Manual intervention might be required to restore a operational state.", _backupKey.FullBackup.Path);
                }
            }
        }
    }

    [MemberNotNullWhen(true, nameof(_backupService), nameof(_jellyfinDatabaseProvider))]
    private bool HasRollbackTargets()
    {
        return _backupKey != default && _backupService is not null && _jellyfinDatabaseProvider is not null;
    }

    public async Task CleanupSystemAfterMigration(ILogger logger)
    {
        if (_backupKey != default)
        {
            if (_backupKey.LibraryDb is not null)
            {
                logger.LogInformation("Attempt to cleanup librarydb backup.");
                try
                {
                    File.Delete(_backupKey.LibraryDb);
                }
                catch (Exception inner)
                {
                    logger.LogCritical(inner, "Could not cleanup {LibraryPath}.", _backupKey.LibraryDb);
                }
            }

            if (_backupKey.JellyfinDb is not null && _jellyfinDatabaseProvider is not null)
            {
                logger.LogInformation("Attempt to cleanup JellyfinDb backup.");
                try
                {
                    await _jellyfinDatabaseProvider.DeleteBackup(_backupKey.JellyfinDb).ConfigureAwait(false);
                }
                catch (Exception inner)
                {
                    logger.LogCritical(inner, "Could not cleanup {LibraryPath}.", _backupKey.JellyfinDb);
                }
            }

            CleanupFullBackup(logger);
        }
    }

    private void CleanupFullBackup(ILogger logger)
    {
        if (_backupKey.FullBackup is not null)
        {
            logger.LogInformation("Attempt to cleanup from migration backup.");
            try
            {
                File.Delete(_backupKey.FullBackup.Path);
            }
            catch (Exception inner)
            {
                logger.LogCritical(inner, "Could not cleanup backup {Backup}.", _backupKey.FullBackup.Path);
            }
        }
    }
}
