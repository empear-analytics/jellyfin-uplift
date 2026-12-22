#nullable disable

#pragma warning disable CS1591

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Data.Events;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Extensions;
using Jellyfin.LiveTv.Configuration;
using Jellyfin.LiveTv.Timers;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.LiveTv;
using Microsoft.Extensions.Logging;

namespace Jellyfin.LiveTv
{
    public sealed partial class DefaultLiveTvService
    {
        private bool ShouldCancelTimerForSeriesTimer(SeriesTimerInfo seriesTimer, TimerInfo timer)
        {
            if (timer.IsManual)
            {
                return false;
            }

            return !MatchesSeriesTimerSchedule(seriesTimer, timer)
                || (seriesTimer.SkipEpisodesInLibrary && IsProgramAlreadyInLibrary(timer));
        }

        private static bool MatchesSeriesTimerSchedule(SeriesTimerInfo seriesTimer, TimerInfo timer)
        {
            if (!seriesTimer.RecordAnyTime
                && Math.Abs(seriesTimer.StartDate.TimeOfDay.Ticks - timer.StartDate.TimeOfDay.Ticks) >= TimeSpan.FromMinutes(10).Ticks)
            {
                return false;
            }

            if (seriesTimer.RecordNewOnly && timer.IsRepeat)
            {
                return false;
            }

            return seriesTimer.RecordAnyChannel
                || string.Equals(timer.ChannelId, seriesTimer.ChannelId, StringComparison.OrdinalIgnoreCase);
        }

        private void HandleDuplicateShowIds(List<TimerInfo> timers)
        {
            // sort showings by HD channels first, then by startDate, record earliest showing possible
            foreach (var timer in timers.OrderByDescending(t => GetLiveTvChannel(t).IsHD).ThenBy(t => t.StartDate).Skip(1))
            {
                timer.Status = RecordingStatus.Cancelled;
                _timerManager.Update(timer);
            }
        }

        private void SearchForDuplicateShowIds(IEnumerable<TimerInfo> timers)
        {
            var groups = timers.ToLookup(i => i.ShowId ?? string.Empty).ToList();

            foreach (var group in groups)
            {
                var groupTimers = group.ToList();

                if (IsDuplicateShowGroup(group.Key, groupTimers))
                {
                    HandleDuplicateShowIds(groupTimers);
                }
            }
        }

        private static bool IsDuplicateShowGroup(string showId, List<TimerInfo> groupTimers)
        {
            // Skip ShowId without SubKey from duplicate removal actions - https://github.com/jellyfin/jellyfin/issues/5856
            return !string.IsNullOrWhiteSpace(showId)
                && groupTimers.Count >= 2
                && !showId.EndsWith("0000", StringComparison.Ordinal);
        }

        private void UpdateTimersForSeriesTimer(SeriesTimerInfo seriesTimer, bool updateTimerSettings, bool deleteInvalidTimers)
        {
            var allTimers = GetTimersForSeries(seriesTimer).ToList();

            var enabledTimersForSeries = new List<TimerInfo>();
            foreach (var timer in allTimers)
            {
                ProcessTimerForSeries(seriesTimer, timer, updateTimerSettings, enabledTimersForSeries);
            }

            if (seriesTimer.SkipEpisodesInLibrary)
            {
                SearchForDuplicateShowIds(enabledTimersForSeries);
            }

            if (deleteInvalidTimers)
            {
                DeleteInvalidTimersForSeries(seriesTimer, allTimers);
            }
        }

        private void ProcessTimerForSeries(SeriesTimerInfo seriesTimer, TimerInfo timer, bool updateTimerSettings, List<TimerInfo> enabledTimersForSeries)
        {
            var existingTimer = FindExistingTimer(timer);

            if (existingTimer is null)
            {
                AddNewTimerForSeries(seriesTimer, timer, enabledTimersForSeries);
            }

            // Only update if not currently active - test both new timer and existing in case Id's are different
            // Id's could be different if the timer was created manually prior to series timer creation
            else if (_recordingsManager.GetActiveRecordingPath(timer.Id) is null
                     && _recordingsManager.GetActiveRecordingPath(existingTimer.Id) is null)
            {
                if (UpdateExistingTimerForSeries(seriesTimer, timer, existingTimer, updateTimerSettings))
                {
                    enabledTimersForSeries.Add(existingTimer);
                }
            }
        }

        private TimerInfo FindExistingTimer(TimerInfo timer)
        {
            return _timerManager.GetTimer(timer.Id)
                ?? (string.IsNullOrWhiteSpace(timer.ProgramId)
                    ? null
                    : _timerManager.GetTimerByProgramId(timer.ProgramId));
        }

        private void AddNewTimerForSeries(SeriesTimerInfo seriesTimer, TimerInfo timer, List<TimerInfo> enabledTimersForSeries)
        {
            if (ShouldCancelTimerForSeriesTimer(seriesTimer, timer))
            {
                timer.Status = RecordingStatus.Cancelled;
            }
            else
            {
                enabledTimersForSeries.Add(timer);
            }

            _timerManager.Add(timer);

            TimerCreated?.Invoke(this, new GenericEventArgs<TimerInfo>(timer));
        }

        private bool UpdateExistingTimerForSeries(SeriesTimerInfo seriesTimer, TimerInfo timer, TimerInfo existingTimer, bool updateTimerSettings)
        {
            UpdateExistingTimerWithNewMetadata(existingTimer, timer);

            // Needed by ShouldCancelTimerForSeriesTimer
            timer.IsManual = existingTimer.IsManual;

            if (ShouldCancelTimerForSeriesTimer(seriesTimer, timer))
            {
                existingTimer.Status = RecordingStatus.Cancelled;
            }
            else if (!existingTimer.IsManual)
            {
                existingTimer.Status = RecordingStatus.New;
            }

            if (updateTimerSettings)
            {
                existingTimer.KeepUntil = seriesTimer.KeepUntil;
                existingTimer.IsPostPaddingRequired = seriesTimer.IsPostPaddingRequired;
                existingTimer.IsPrePaddingRequired = seriesTimer.IsPrePaddingRequired;
                existingTimer.PostPaddingSeconds = seriesTimer.PostPaddingSeconds;
                existingTimer.PrePaddingSeconds = seriesTimer.PrePaddingSeconds;
                existingTimer.Priority = seriesTimer.Priority;
                existingTimer.SeriesTimerId = seriesTimer.Id;
            }

            existingTimer.SeriesTimerId = seriesTimer.Id;
            _timerManager.Update(existingTimer);

            return existingTimer.Status != RecordingStatus.Cancelled;
        }

        private void DeleteInvalidTimersForSeries(SeriesTimerInfo seriesTimer, List<TimerInfo> allTimers)
        {
            var allTimerIds = allTimers
                .Select(i => i.Id)
                .ToList();

            var deleteStatuses = new[]
            {
                RecordingStatus.New
            };

            var deletes = _timerManager.GetAll()
                .Where(i => string.Equals(i.SeriesTimerId, seriesTimer.Id, StringComparison.OrdinalIgnoreCase))
                .Where(i => !allTimerIds.Contains(i.Id, StringComparison.OrdinalIgnoreCase) && i.StartDate > DateTime.UtcNow)
                .Where(i => deleteStatuses.Contains(i.Status))
                .ToList();

            foreach (var timer in deletes)
            {
                CancelTimerInternal(timer.Id, false, false);
            }
        }

        private IEnumerable<TimerInfo> GetTimersForSeries(SeriesTimerInfo seriesTimer)
        {
            ArgumentNullException.ThrowIfNull(seriesTimer);

            var query = new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.LiveTvProgram },
                ExternalSeriesId = seriesTimer.SeriesId,
                DtoOptions = new DtoOptions(true)
                {
                    EnableImages = false
                },
                MinEndDate = DateTime.UtcNow
            };

            if (string.IsNullOrEmpty(seriesTimer.SeriesId))
            {
                query.Name = seriesTimer.Name;
            }

            if (!seriesTimer.RecordAnyChannel)
            {
                query.ChannelIds = [_tvDtoService.GetInternalChannelId(Name, seriesTimer.ChannelId)];
            }

            var tempChannelCache = new Dictionary<Guid, LiveTvChannel>();

            return _libraryManager.GetItemList(query).Cast<LiveTvProgram>().Select(i => CreateTimer(i, seriesTimer, tempChannelCache));
        }

        private TimerInfo CreateTimer(LiveTvProgram parent, SeriesTimerInfo seriesTimer, Dictionary<Guid, LiveTvChannel> tempChannelCache)
        {
            string channelId = seriesTimer.RecordAnyChannel ? null : seriesTimer.ChannelId;

            if (string.IsNullOrWhiteSpace(channelId) && !parent.ChannelId.IsEmpty())
            {
                if (TryGetChannel(parent.ChannelId, tempChannelCache, out var channel))
                {
                    channelId = channel.ExternalId;
                }
            }

            var timer = new TimerInfo
            {
                ChannelId = channelId,
                Id = (seriesTimer.Id + parent.ExternalId).GetMD5().ToString("N", CultureInfo.InvariantCulture),
                StartDate = parent.StartDate,
                EndDate = parent.EndDate.Value,
                ProgramId = parent.ExternalId,
                PrePaddingSeconds = seriesTimer.PrePaddingSeconds,
                PostPaddingSeconds = seriesTimer.PostPaddingSeconds,
                IsPostPaddingRequired = seriesTimer.IsPostPaddingRequired,
                IsPrePaddingRequired = seriesTimer.IsPrePaddingRequired,
                KeepUntil = seriesTimer.KeepUntil,
                Priority = seriesTimer.Priority,
                Name = parent.Name,
                Overview = parent.Overview,
                SeriesId = parent.ExternalSeriesId,
                SeriesTimerId = seriesTimer.Id,
                ShowId = parent.ShowId
            };

            CopyProgramInfoToTimerInfo(parent, timer, tempChannelCache);

            return timer;
        }

        private static bool HasEpisodeNumbers(TimerInfo program)
        {
            return program.EpisodeNumber.HasValue && program.SeasonNumber.HasValue;
        }

        private static bool HasEpisodeIdentity(TimerInfo program)
        {
            return HasEpisodeNumbers(program) || !string.IsNullOrWhiteSpace(program.EpisodeTitle);
        }

        private bool IsProgramAlreadyInLibrary(TimerInfo program)
        {
            if (!HasEpisodeIdentity(program))
            {
                return false;
            }

            var seriesIds = _libraryManager.GetItemIds(
                new InternalItemsQuery
                {
                    IncludeItemTypes = new[] { BaseItemKind.Series },
                    Name = program.Name
                }).ToArray();

            if (seriesIds.Length == 0 || !HasEpisodeNumbers(program))
            {
                return false;
            }

            var result = _libraryManager.GetItemIds(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Episode },
                ParentIndexNumber = program.SeasonNumber.Value,
                IndexNumber = program.EpisodeNumber.Value,
                AncestorIds = seriesIds,
                IsVirtualItem = false,
                Limit = 1
            });

            return result.Count > 0;
        }
    }
}
