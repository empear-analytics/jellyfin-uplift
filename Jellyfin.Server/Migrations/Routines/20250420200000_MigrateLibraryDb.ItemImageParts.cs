#pragma warning disable RS0030 // Do not use banned APIs

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Emby.Server.Implementations.Data;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using Jellyfin.Server.Implementations.Item;
using Jellyfin.Server.ServerSetupApp;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using BaseItemEntity = Jellyfin.Database.Implementations.Entities.BaseItemEntity;
using Chapter = Jellyfin.Database.Implementations.Entities.Chapter;

namespace Jellyfin.Server.Migrations.Routines;

internal partial class MigrateLibraryDb
{
    private static bool TryParseImageSize(ReadOnlySpan<char> widthSpan, ReadOnlySpan<char> heightSpan, out int width, out int height)
    {
        width = default;
        height = default;
        return int.TryParse(widthSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out width)
            && int.TryParse(heightSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out height);
    }

    private static string ReadBlurHash(ReadOnlySpan<char> value, char delimiter)
    {
        var length = value.Length;

        Span<char> blurHashSpan = stackalloc char[length];
        for (int i = 0; i < length; i++)
        {
            var c = value[i];
            blurHashSpan[i] = c switch
            {
                '/' => delimiter,
                '\\' => '|',
                _ => c
            };
        }

        return new string(blurHashSpan);
    }
}
