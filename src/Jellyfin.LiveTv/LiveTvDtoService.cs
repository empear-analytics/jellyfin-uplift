#nullable disable

#pragma warning disable CS1591

using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Common;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.LiveTv;
using Microsoft.Extensions.Logging;

namespace Jellyfin.LiveTv
{
    public class LiveTvDtoService
    {
        private const string InternalVersionNumber = "4";

        private const string ServiceName = "Emby";

        private readonly ILogger<LiveTvDtoService> _logger;
        private readonly IImageProcessor _imageProcessor;
        private readonly IDtoService _dtoService;
        private readonly IApplicationHost _appHost;
        private readonly ILibraryManager _libraryManager;

        public LiveTvDtoService(
            IDtoService dtoService,
            IImageProcessor imageProcessor,
            ILogger<LiveTvDtoService> logger,
            IApplicationHost appHost,
            ILibraryManager libraryManager)
        {
            _dtoService = dtoService;
            _imageProcessor = imageProcessor;
            _logger = logger;
            _appHost = appHost;
            _libraryManager = libraryManager;
        }

        public TimerInfoDto GetTimerInfoDto(TimerInfo info, ILiveTvService service, LiveTvProgram program, BaseItem channel)
        {
            var dto = new TimerInfoDto
            {
                Id = GetInternalTimerId(info.Id),
                Overview = info.Overview,
                EndDate = info.EndDate,
                Name = info.Name,
                StartDate = info.StartDate,
                ExternalId = info.Id,
                ChannelId = GetInternalChannelId(service.Name, info.ChannelId),
                Status = info.Status,
                SeriesTimerId = string.IsNullOrEmpty(info.SeriesTimerId) ? null : GetInternalSeriesTimerId(info.SeriesTimerId).ToString("N", CultureInfo.InvariantCulture),
                PrePaddingSeconds = info.PrePaddingSeconds,
                PostPaddingSeconds = info.PostPaddingSeconds,
                IsPostPaddingRequired = info.IsPostPaddingRequired,
                IsPrePaddingRequired = info.IsPrePaddingRequired,
                KeepUntil = info.KeepUntil,
                ExternalChannelId = info.ChannelId,
                ExternalSeriesTimerId = info.SeriesTimerId,
                ServiceName = service.Name,
                ExternalProgramId = info.ProgramId,
                Priority = info.Priority,
                RunTimeTicks = (info.EndDate - info.StartDate).Ticks,
                ServerId = _appHost.SystemId
            };

            if (!string.IsNullOrEmpty(info.ProgramId))
            {
                dto.ProgramId = GetInternalProgramId(info.ProgramId).ToString("N", CultureInfo.InvariantCulture);
            }

            FillTimerProgramInfo(dto, info, program);

            if (channel is not null)
            {
                dto.ChannelName = channel.Name;

                if (channel.HasImage(ImageType.Primary))
                {
                    dto.ChannelPrimaryImageTag = GetImageTag(channel);
                }
            }

            return dto;
        }

        private void FillTimerProgramInfo(TimerInfoDto dto, TimerInfo info, LiveTvProgram program)
        {
            if (program is not null)
            {
                dto.ProgramInfo = _dtoService.GetBaseItemDto(program, new DtoOptions());

                if (info.Status != RecordingStatus.Cancelled && info.Status != RecordingStatus.Error)
                {
                    dto.ProgramInfo.TimerId = dto.Id;
                    dto.ProgramInfo.Status = info.Status.ToString();
                }

                dto.ProgramInfo.SeriesTimerId = dto.SeriesTimerId;

                if (!string.IsNullOrEmpty(info.SeriesTimerId))
                {
                    FillImages(dto.ProgramInfo, info.Name, info.SeriesId);
                }
            }
        }

        public SeriesTimerInfoDto GetSeriesTimerInfoDto(SeriesTimerInfo info, ILiveTvService service, string channelName)
        {
            var dto = new SeriesTimerInfoDto
            {
                Id = GetInternalSeriesTimerId(info.Id).ToString("N", CultureInfo.InvariantCulture),
                Overview = info.Overview,
                EndDate = info.EndDate,
                Name = info.Name,
                StartDate = info.StartDate,
                ExternalId = info.Id,
                PrePaddingSeconds = info.PrePaddingSeconds,
                PostPaddingSeconds = info.PostPaddingSeconds,
                IsPostPaddingRequired = info.IsPostPaddingRequired,
                IsPrePaddingRequired = info.IsPrePaddingRequired,
                Days = info.Days.ToArray(),
                Priority = info.Priority,
                RecordAnyChannel = info.RecordAnyChannel,
                RecordAnyTime = info.RecordAnyTime,
                SkipEpisodesInLibrary = info.SkipEpisodesInLibrary,
                KeepUpTo = info.KeepUpTo,
                KeepUntil = info.KeepUntil,
                RecordNewOnly = info.RecordNewOnly,
                ExternalChannelId = info.ChannelId,
                ExternalProgramId = info.ProgramId,
                ServiceName = service.Name,
                ChannelName = channelName,
                ServerId = _appHost.SystemId
            };

            if (!string.IsNullOrEmpty(info.ChannelId))
            {
                dto.ChannelId = GetInternalChannelId(service.Name, info.ChannelId);
            }

            if (!string.IsNullOrEmpty(info.ProgramId))
            {
                dto.ProgramId = GetInternalProgramId(info.ProgramId).ToString("N", CultureInfo.InvariantCulture);
            }

            dto.DayPattern = info.Days is null ? null : GetDayPattern(info.Days.ToArray());

            FillImages(dto, info.Name, info.SeriesId);

            return dto;
        }

        private void FillImages(BaseItemDto dto, string seriesName, string programSeriesId)
        {
            var librarySeries = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Series },
                Name = seriesName,
                Limit = 1,
                ImageTypes = new ImageType[] { ImageType.Thumb },
                DtoOptions = new DtoOptions(false)
            }).FirstOrDefault();

            FillSeriesImages(dto, librarySeries);

            var program = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.LiveTvProgram },
                ExternalSeriesId = programSeriesId,
                Limit = 1,
                ImageTypes = new ImageType[] { ImageType.Primary },
                DtoOptions = new DtoOptions(false),
                Name = string.IsNullOrEmpty(programSeriesId) ? seriesName : null
            }).FirstOrDefault();

            if (program is not null)
            {
                FillParentPrimaryImage(dto, program);

                FillParentBackdropImage(dto, program);
            }
        }

        private void FillParentPrimaryImage(BaseItemDto dto, BaseItem program)
        {
            var image = program.GetImageInfo(ImageType.Primary, 0);
            if (image is not null)
            {
                try
                {
                    dto.ParentPrimaryImageTag = _imageProcessor.GetImageCacheTag(program, image);
                    dto.ParentPrimaryImageItemId = program.Id;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error");
                }
            }
        }

        private void FillParentBackdropImage(BaseItemDto dto, BaseItem program)
        {
            if (dto.ParentBackdropImageTags is null || dto.ParentBackdropImageTags.Length == 0)
            {
                var image = program.GetImageInfo(ImageType.Backdrop, 0);
                if (image is not null)
                {
                    try
                    {
                        dto.ParentBackdropImageTags = new string[]
                        {
                            _imageProcessor.GetImageCacheTag(program, image)
                        };

                        dto.ParentBackdropItemId = program.Id;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error");
                    }
                }
            }
        }

        private void FillSeriesImages(BaseItemDto dto, BaseItem librarySeries)
        {
            if (librarySeries is not null)
            {
                var image = librarySeries.GetImageInfo(ImageType.Thumb, 0);
                if (image is not null)
                {
                    try
                    {
                        dto.ParentThumbImageTag = _imageProcessor.GetImageCacheTag(librarySeries, image);
                        dto.ParentThumbItemId = librarySeries.Id;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error");
                    }
                }

                image = librarySeries.GetImageInfo(ImageType.Backdrop, 0);
                if (image is not null)
                {
                    try
                    {
                        dto.ParentBackdropImageTags = new string[]
                            {
                                _imageProcessor.GetImageCacheTag(librarySeries, image)
                            };
                        dto.ParentBackdropItemId = librarySeries.Id;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error");
                    }
                }
            }
        }

        private void FillImages(SeriesTimerInfoDto dto, string seriesName, string programSeriesId)
        {
            var librarySeries = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Series },
                Name = seriesName,
                Limit = 1,
                ImageTypes = new ImageType[] { ImageType.Thumb },
                DtoOptions = new DtoOptions(false)
            }).FirstOrDefault();

            if (librarySeries is not null)
            {
                var image = librarySeries.GetImageInfo(ImageType.Thumb, 0);
                if (image is not null)
                {
                    try
                    {
                        dto.ParentThumbImageTag = _imageProcessor.GetImageCacheTag(librarySeries, image);
                        dto.ParentThumbItemId = librarySeries.Id.ToString("N", CultureInfo.InvariantCulture);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error");
                    }
                }

                image = librarySeries.GetImageInfo(ImageType.Backdrop, 0);
                if (image is not null)
                {
                    try
                    {
                        dto.ParentBackdropImageTags = new string[]
                            {
                                _imageProcessor.GetImageCacheTag(librarySeries, image)
                            };
                        dto.ParentBackdropItemId = librarySeries.Id.ToString("N", CultureInfo.InvariantCulture);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error");
                    }
                }
            }

            var program = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Series },
                Name = seriesName,
                Limit = 1,
                ImageTypes = new ImageType[] { ImageType.Primary },
                DtoOptions = new DtoOptions(false)
            }).FirstOrDefault();

            if (program is null)
            {
                program = _libraryManager.GetItemList(new InternalItemsQuery
                {
                    IncludeItemTypes = new[] { BaseItemKind.LiveTvProgram },
                    ExternalSeriesId = programSeriesId,
                    Limit = 1,
                    ImageTypes = new ImageType[] { ImageType.Primary },
                    DtoOptions = new DtoOptions(false),
                    Name = string.IsNullOrEmpty(programSeriesId) ? seriesName : null
                }).FirstOrDefault();
            }

            FillTimerProgramImages(dto, program);
        }

        private void FillTimerProgramImages(SeriesTimerInfoDto dto, BaseItem program)
        {
            if (program is not null)
            {
                var image = program.GetImageInfo(ImageType.Primary, 0);
                if (image is not null)
                {
                    try
                    {
                        dto.ParentPrimaryImageTag = _imageProcessor.GetImageCacheTag(program, image);
                        dto.ParentPrimaryImageItemId = program.Id;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "GetImageCacheTag raised an exception in LiveTvDtoService.FillImages.");
                    }
                }

                if (dto.ParentBackdropImageTags is null || dto.ParentBackdropImageTags.Length == 0)
                {
                    image = program.GetImageInfo(ImageType.Backdrop, 0);
                    if (image is not null)
                    {
                        try
                        {
                            dto.ParentBackdropImageTags = new[]
                            {
                                    _imageProcessor.GetImageCacheTag(program, image)
                            };
                            dto.ParentBackdropItemId = program.Id.ToString("N", CultureInfo.InvariantCulture);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "Error");
                        }
                    }
                }
            }
        }

        public DayPattern? GetDayPattern(DayOfWeek[] days)
        {
            DayPattern? pattern = null;

            if (days.Length <= 0)
            {
                return pattern;
            }

            if (days.Length == 7)
            {
                pattern = DayPattern.Daily;
            }
            else if (days.Length == 2)
            {
                if (ContainsBothWeekendDays(days))
                {
                    pattern = DayPattern.Weekends;
                }
            }
            else
            {
                pattern = GetWeekdaysPattern(days, pattern);
            }

            return pattern;
        }

        private static DayPattern? GetWeekdaysPattern(DayOfWeek[] days, DayPattern? pattern)
        {
            if (days.Length == 5)
            {
                if (ContainsAllWeekdays(days))
                {
                    pattern = DayPattern.Weekdays;
                }
            }

            return pattern;
        }

        private static bool ContainsAllWeekdays(DayOfWeek[] days)
        {
            return days.Contains(DayOfWeek.Monday) && days.Contains(DayOfWeek.Tuesday) && days.Contains(DayOfWeek.Wednesday) && days.Contains(DayOfWeek.Thursday) && days.Contains(DayOfWeek.Friday);
        }

        private static bool ContainsBothWeekendDays(DayOfWeek[] days)
        {
            return days.Contains(DayOfWeek.Saturday) && days.Contains(DayOfWeek.Sunday);
        }

        internal string GetImageTag(BaseItem info)
        {
            try
            {
                return _imageProcessor.GetImageCacheTag(info, ImageType.Primary);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting image info for {Name}", info.Name);
            }

            return null;
        }

        public Guid GetInternalChannelId(string serviceName, string externalId)
        {
            var name = serviceName + externalId + InternalVersionNumber;

            return _libraryManager.GetNewItemId(name.ToLowerInvariant(), typeof(LiveTvChannel));
        }

        public string GetInternalTimerId(string externalId)
        {
            var name = ServiceName + externalId + InternalVersionNumber;

            return name.ToLowerInvariant().GetMD5().ToString("N", CultureInfo.InvariantCulture);
        }

        public Guid GetInternalSeriesTimerId(string externalId)
        {
            var name = ServiceName + externalId + InternalVersionNumber;

            return name.ToLowerInvariant().GetMD5();
        }

        public Guid GetInternalProgramId(string externalId)
        {
            var name = ServiceName + externalId + InternalVersionNumber;

            return _libraryManager.GetNewItemId(name.ToLowerInvariant(), typeof(LiveTvProgram));
        }

        public async Task<TimerInfo> GetTimerInfo(TimerInfoDto dto, bool isNew, LiveTvManager liveTv, CancellationToken cancellationToken)
        {
            var info = new TimerInfo
            {
                Overview = dto.Overview,
                EndDate = dto.EndDate,
                Name = dto.Name,
                StartDate = dto.StartDate,
                Status = dto.Status,
                PrePaddingSeconds = dto.PrePaddingSeconds,
                PostPaddingSeconds = dto.PostPaddingSeconds,
                IsPostPaddingRequired = dto.IsPostPaddingRequired,
                IsPrePaddingRequired = dto.IsPrePaddingRequired,
                KeepUntil = dto.KeepUntil,
                Priority = dto.Priority,
                SeriesTimerId = dto.ExternalSeriesTimerId,
                ProgramId = dto.ExternalProgramId,
                ChannelId = dto.ExternalChannelId,
                Id = dto.ExternalId
            };

            // Convert internal server id's to external tv provider id's
            if (IsExternalTimerIdMissing(isNew, dto, info))
            {
                var timer = await liveTv.GetSeriesTimer(dto.Id, cancellationToken).ConfigureAwait(false);

                info.Id = timer.ExternalId;
            }

            FillExternalChannelId(dto, info);

            FillExternalProgramId(dto, info);

            if (IsExternalSeriesTimerIdMissing(dto, info))
            {
                var timer = await liveTv.GetSeriesTimer(dto.SeriesTimerId, cancellationToken).ConfigureAwait(false);

                if (timer is not null)
                {
                    info.SeriesTimerId = timer.ExternalId;
                }
            }

            return info;
        }

        public async Task<SeriesTimerInfo> GetSeriesTimerInfo(SeriesTimerInfoDto dto, bool isNew, LiveTvManager liveTv, CancellationToken cancellationToken)
        {
            var info = new SeriesTimerInfo
            {
                Overview = dto.Overview,
                EndDate = dto.EndDate,
                Name = dto.Name,
                StartDate = dto.StartDate,
                PrePaddingSeconds = dto.PrePaddingSeconds,
                PostPaddingSeconds = dto.PostPaddingSeconds,
                IsPostPaddingRequired = dto.IsPostPaddingRequired,
                IsPrePaddingRequired = dto.IsPrePaddingRequired,
                Days = dto.Days.ToList(),
                Priority = dto.Priority,
                RecordAnyChannel = dto.RecordAnyChannel,
                RecordAnyTime = dto.RecordAnyTime,
                SkipEpisodesInLibrary = dto.SkipEpisodesInLibrary,
                KeepUpTo = dto.KeepUpTo,
                KeepUntil = dto.KeepUntil,
                RecordNewOnly = dto.RecordNewOnly,
                ProgramId = dto.ExternalProgramId,
                ChannelId = dto.ExternalChannelId,
                Id = dto.ExternalId
            };

            // Convert internal server id's to external tv provider id's
            if (IsExternalSeriesIdMissing(isNew, dto, info))
            {
                var timer = await liveTv.GetSeriesTimer(dto.Id, cancellationToken).ConfigureAwait(false);

                info.Id = timer.ExternalId;
            }

            if (IsExternalSeriesChannelIdMissing(dto, info))
            {
                var channel = _libraryManager.GetItemById(dto.ChannelId);

                if (channel is not null)
                {
                    info.ChannelId = channel.ExternalId;
                }
            }

            if (IsExternalSeriesProgramIdMissing(dto, info))
            {
                var program = _libraryManager.GetItemById(dto.ProgramId);

                if (program is not null)
                {
                    info.ProgramId = program.ExternalId;
                }
            }

            return info;
        }

        private static bool IsExternalTimerIdMissing(bool isNew, TimerInfoDto dto, TimerInfo info)
        {
            return !isNew && !string.IsNullOrEmpty(dto.Id) && string.IsNullOrEmpty(info.Id);
        }

        private static bool IsExternalChannelIdMissing(TimerInfoDto dto, TimerInfo info)
        {
            return !dto.ChannelId.IsEmpty() && string.IsNullOrEmpty(info.ChannelId);
        }

        private static bool IsExternalProgramIdMissing(TimerInfoDto dto, TimerInfo info)
        {
            return !string.IsNullOrEmpty(dto.ProgramId) && string.IsNullOrEmpty(info.ProgramId);
        }

        private static bool IsExternalSeriesTimerIdMissing(TimerInfoDto dto, TimerInfo info)
        {
            return !string.IsNullOrEmpty(dto.SeriesTimerId) && string.IsNullOrEmpty(info.SeriesTimerId);
        }

        private static bool IsExternalSeriesIdMissing(bool isNew, SeriesTimerInfoDto dto, SeriesTimerInfo info)
        {
            return !isNew && !string.IsNullOrEmpty(dto.Id) && string.IsNullOrEmpty(info.Id);
        }

        private static bool IsExternalSeriesChannelIdMissing(SeriesTimerInfoDto dto, SeriesTimerInfo info)
        {
            return !dto.ChannelId.IsEmpty() && string.IsNullOrEmpty(info.ChannelId);
        }

        private static bool IsExternalSeriesProgramIdMissing(SeriesTimerInfoDto dto, SeriesTimerInfo info)
        {
            return !string.IsNullOrEmpty(dto.ProgramId) && string.IsNullOrEmpty(info.ProgramId);
        }

        private void FillExternalChannelId(TimerInfoDto dto, TimerInfo info)
        {
            if (IsExternalChannelIdMissing(dto, info))
            {
                var channel = _libraryManager.GetItemById(dto.ChannelId);

                if (channel is not null)
                {
                    info.ChannelId = channel.ExternalId;
                }
            }
        }

        private void FillExternalProgramId(TimerInfoDto dto, TimerInfo info)
        {
            if (IsExternalProgramIdMissing(dto, info))
            {
                var program = _libraryManager.GetItemById(dto.ProgramId);

                if (program is not null)
                {
                    info.ProgramId = program.ExternalId;
                }
            }
        }
    }
}
