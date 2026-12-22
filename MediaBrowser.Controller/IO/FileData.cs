using System;
using System.Collections.Generic;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Controller.IO
{
    /// <summary>
    /// Provides low level File access that is much faster than the File/Directory api's.
    /// </summary>
    public static class FileData
    {
        /// <summary>
        /// Gets the filtered file system entries.
        /// </summary>
        /// <param name="directoryService">The directory service.</param>
        /// <param name="path">The path.</param>
        /// <param name="fileSystem">The file system.</param>
        /// <param name="appHost">The application host.</param>
        /// <param name="logger">The logger.</param>
        /// <param name="args">The args.</param>
        /// <param name="flattenFolderDepth">The flatten folder depth.</param>
        /// <param name="resolveShortcuts">if set to <c>true</c> [resolve shortcuts].</param>
        /// <returns>Dictionary{System.StringFileSystemInfo}.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="path" /> is <c>null</c> or empty.</exception>
        public static FileSystemMetadata[] GetFilteredFileSystemEntries(
            IDirectoryService directoryService,
            string path,
            IFileSystem fileSystem,
            IServerApplicationHost appHost,
            ILogger logger,
            ItemResolveArgs args,
            int flattenFolderDepth = 0,
            bool resolveShortcuts = true)
        {
            ArgumentException.ThrowIfNullOrEmpty(path);

            ArgumentNullException.ThrowIfNull(args);

            var entries = directoryService.GetFileSystemEntries(path);

            if (!resolveShortcuts && flattenFolderDepth == 0)
            {
                return entries;
            }

            var dict = new Dictionary<string, FileSystemMetadata>(StringComparer.OrdinalIgnoreCase);

            var shortcutContext = new ShortcutContext(fileSystem, appHost, logger, args, dict);

            var scan = new EntryScan(directoryService, flattenFolderDepth, resolveShortcuts);

            foreach (var entry in entries)
            {
                AddFilteredEntry(entry, shortcutContext, scan);
            }

            return ToEntryArray(dict);
        }

        private static void AddFilteredEntry(FileSystemMetadata entry, ShortcutContext context, EntryScan scan)
        {
            var isDirectory = entry.IsDirectory;

            var fullName = entry.FullName;

            if (scan.ResolveShortcuts && context.FileSystem.IsShortcut(fullName))
            {
                if (ResolveShortcut(context, fullName))
                {
                    return;
                }
            }
            else if (scan.FlattenFolderDepth > 0 && isDirectory)
            {
                AddFlattenedEntries(context, scan, fullName);
            }
            else
            {
                context.Dict[fullName] = entry;
            }
        }

        private static void AddFlattenedEntries(ShortcutContext context, EntryScan scan, string fullName)
        {
            foreach (var child in GetFilteredFileSystemEntries(scan.DirectoryService, fullName, context.FileSystem, context.AppHost, context.Logger, context.Args, flattenFolderDepth: scan.FlattenFolderDepth - 1, resolveShortcuts: scan.ResolveShortcuts))
            {
                context.Dict[child.FullName] = child;
            }
        }

        private static bool ResolveShortcut(ShortcutContext context, string fullName)
        {
            try
            {
                var newPath = context.AppHost.ExpandVirtualPath(context.FileSystem.ResolveShortcut(fullName));

                if (string.IsNullOrEmpty(newPath))
                {
                    // invalid shortcut - could be old or target could just be unavailable
                    context.Logger.LogWarning("Encountered invalid shortcut: {Path}", fullName);
                    return true;
                }

                // Don't check if it exists here because that could return false for network shares.
                var data = context.FileSystem.GetDirectoryInfo(newPath);

                // add to our physical locations
                context.Args.AddAdditionalLocation(newPath);

                context.Dict[newPath] = data;
            }
            catch (Exception ex)
            {
                context.Logger.LogError(ex, "Error resolving shortcut from {Path}", fullName);
            }

            return false;
        }

        private static FileSystemMetadata[] ToEntryArray(Dictionary<string, FileSystemMetadata> dict)
        {
            var returnResult = new FileSystemMetadata[dict.Count];
            var index = 0;
            var values = dict.Values;
            foreach (var value in values)
            {
                returnResult[index] = value;
                index++;
            }

            return returnResult;
        }

        private readonly record struct ShortcutContext(IFileSystem FileSystem, IServerApplicationHost AppHost, ILogger Logger, ItemResolveArgs Args, Dictionary<string, FileSystemMetadata> Dict);

        private readonly record struct EntryScan(IDirectoryService DirectoryService, int FlattenFolderDepth, bool ResolveShortcuts);
    }
}
