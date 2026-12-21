using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using MediaBrowser.Common.Api;
using MediaBrowser.Model.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Api.Controllers;

/// <summary>
/// Scheduled Tasks Controller.
/// </summary>
[Authorize(Policy = Policies.RequiresElevation)]
[Tags("ScheduledTask")]
public partial class ScheduledTasksController : BaseJellyfinApiController
{
    private readonly ITaskManager _taskManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScheduledTasksController"/> class.
    /// </summary>
    /// <param name="taskManager">Instance of the <see cref="ITaskManager"/> interface.</param>
    public ScheduledTasksController(ITaskManager taskManager)
    {
        _taskManager = taskManager;
    }

    /// <summary>
    /// Get tasks.
    /// </summary>
    /// <param name="isHidden">Optional filter tasks that are hidden, or not.</param>
    /// <param name="isEnabled">Optional filter tasks that are enabled, or not.</param>
    /// <response code="200">Scheduled tasks retrieved.</response>
    /// <returns>The list of scheduled tasks.</returns>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IEnumerable<TaskInfo> GetTasks(
        [FromQuery] bool? isHidden,
        [FromQuery] bool? isEnabled)
    {
        IEnumerable<IScheduledTaskWorker> tasks = _taskManager.ScheduledTasks.OrderBy(o => o.Name);

        foreach (var task in tasks)
        {
            if (IsFilteredOut(task, isHidden, isEnabled))
            {
                continue;
            }

            yield return ScheduledTaskHelpers.GetTaskInfo(task);
        }
    }

    private static bool IsFilteredOut(IScheduledTaskWorker task, bool? isHidden, bool? isEnabled)
    {
        if (task.ScheduledTask is IConfigurableScheduledTask scheduledTask)
        {
            if (isHidden.HasValue && isHidden.Value != scheduledTask.IsHidden)
            {
                return true;
            }

            if (isEnabled.HasValue && isEnabled.Value != scheduledTask.IsEnabled)
            {
                return true;
            }
        }

        return false;
    }
}
